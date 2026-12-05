using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;

namespace PhoneBox.Agent;

/// <summary>What the phone's Equalizer widget shows.</summary>
public sealed record EqualizerState(bool Available, bool Enabled, string? Error, IReadOnlyList<int> Freqs, IReadOnlyList<double> Gains, double Limit);

/// <summary>The tools the equalizer drives, so a test can run it without touching the real sound server.</summary>
internal interface IEqualizerSystem
{
    bool Has(string tool);
    /// <summary>Standard output of a finished tool, or null when it is missing, fails or takes too long.</summary>
    string? Run(string tool, params string[] args);
    /// <summary>Starts a long-running tool and returns its process id, or null when it did not start.</summary>
    int? Spawn(string tool, params string[] args);
    bool IsRunning(int pid, string commandLinePart);
    void Kill(int pid);
}

internal sealed class RealEqualizerSystem : IEqualizerSystem
{
#if WINDOWS
    // Linux only: Sh lives in Unix/, which the Windows build leaves out, and State() says "unavailable" before any tool is used
    public bool Has(string tool) => false;
    public string? Run(string tool, params string[] args) => null;
    public int? Spawn(string tool, params string[] args) => null;
#else
    public bool Has(string tool) => Sh.Which(tool) is not null;
    public string? Run(string tool, params string[] args) => Sh.RunWithTimeout(3000, tool, args);

    public int? Spawn(string tool, params string[] args)
    {
        if (Sh.Which(tool) is not { } path) return null;
        try
        {
            var psi = new ProcessStartInfo(path) { UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true,
                RedirectStandardError = true, WorkingDirectory = AppPaths.NeutralCwd };
            foreach (var a in args) psi.ArgumentList.Add(a);
            using var process = Process.Start(psi);
            if (process is null) return null;
            // nobody reads these pipes: the sound server's chatter must not fill them and stall it
            process.OutputDataReceived += static (_, _) => { };
            process.ErrorDataReceived += static (_, _) => { };
            process.BeginOutputReadLine(); process.BeginErrorReadLine();
            return process.Id;
        }
        catch { return null; }
    }
#endif

    public bool IsRunning(int pid, string commandLinePart)
    {
        try { return File.ReadAllText($"/proc/{pid}/cmdline").Replace('\0', ' ').Contains(commandLinePart, StringComparison.Ordinal); }
        catch { return false; }
    }

    public void Kill(int pid) { try { Process.GetProcessById(pid).Kill(); } catch { } }
}

/// <summary>
/// A ten-band graphic equalizer for everything the computer plays (Linux with PipeWire). It runs a PipeWire filter chain
/// of peaking filters as a sound output named "PhoneBox EQ", plays that into the output that was the default before,
/// and makes it the default; a band's gain is changed while the sound plays (pw-cli), so nothing restarts when a fader
/// moves. Windows and macOS have no such sound server: the widget says so instead of drawing faders that do nothing.
/// </summary>
public sealed class AudioEqualizer
{
    public static readonly int[] Freqs = [31, 62, 125, 250, 500, 1000, 2000, 4000, 8000, 16000];
    /// <summary>Gain limit of a band in dB, either way.</summary>
    public const double Limit = 12;
    public const double Step = 0.5;
    internal const string SinkName = "phonebox_eq_sink";
    internal const string OutputName = "phonebox_eq_out";
    private const double Q = 1.41; // about one octave wide: neighbouring bands overlap into a smooth curve
    private const int CheckEveryMs = 4000;

    private readonly IEqualizerSystem _system;
    private readonly string _dir;
    private readonly Func<long> _now;
    private readonly Lock _gate = new();
    private Saved _saved;
    private int? _nodeId;
    private bool _enabled;
    private long? _checkedAt;

    private sealed class Saved
    {
        public bool Enabled { get; set; }
        public double[] Gains { get; set; } = new double[10];
        public string? PreviousOutput { get; set; }
        public int? Pid { get; set; }
    }

    public AudioEqualizer() : this(new RealEqualizerSystem(), AppPaths.LocalDir, () => Environment.TickCount64) { }

    internal AudioEqualizer(IEqualizerSystem system, string dir, Func<long> now)
    {
        _system = system; _dir = dir; _now = now;
        _saved = Load();
    }

    private string StatePath => Path.Combine(_dir, "equalizer.json");
    internal string ConfigPath => Path.Combine(_dir, "equalizer.conf");

    internal bool Supported => OperatingSystem.IsLinux() && _system.Has("pipewire") && _system.Has("pw-cli") && _system.Has("pw-dump") && _system.Has("pactl");

    private Saved Load()
    {
        try
        {
            var s = JsonSerializer.Deserialize<Saved>(File.ReadAllText(StatePath));
            if (s?.Gains is { Length: 10 }) { s.Gains = [.. s.Gains.Select(Clamp)]; return s; }
        }
        catch { }
        return new Saved();
    }

    private void Persist()
    {
        try { Directory.CreateDirectory(_dir); AppPaths.WriteAllTextPrivate(StatePath, JsonSerializer.Serialize(_saved)); }
        catch { }
    }

    internal static double Clamp(double gain) =>
        double.IsFinite(gain) ? Math.Round(Math.Clamp(gain, -Limit, Limit) / Step) * Step : 0;

    /// <summary>The state for the phone. Whether the sink exists is looked up at most every few seconds: the phone asks
    /// for the controls state several times a second.</summary>
    public EqualizerState State()
    {
        lock (_gate)
        {
            if (!Supported) return new(false, false, OperatingSystem.IsLinux() ? "The equalizer needs PipeWire (pipewire, pw-cli, pw-dump and pactl)" : "The equalizer is available on Linux only", Freqs, _saved.Gains, Limit);
            var now = _now();
            if (_checkedAt is not { } last || now - last >= CheckEveryMs || now < last) { _enabled = FindNode() is not null; _checkedAt = now; }
            return new(true, _enabled, null, Freqs, _saved.Gains, Limit);
        }
    }

    /// <summary>Turns the equalizer on at agent start when it was on before (the sound server forgets it at a restart).</summary>
    public void RestoreIfWanted()
    {
        bool wanted;
        lock (_gate) wanted = _saved.Enabled && Supported && FindNode() is null;
        if (wanted) Enable();
    }

    public bool Enable()
    {
        lock (_gate)
        {
            if (!Supported) return false;
            if (FindNode() is null)
            {
                var output = CurrentDefaultOutput();
                if (output is not null && output != SinkName) _saved.PreviousOutput = output;
                if (!StartChain()) return false;
            }
            _saved.Enabled = true; Persist();
            _system.Run("pactl", "set-default-sink", SinkName);
            _enabled = true; _checkedAt = _now();
            return ApplyGains();
        }
    }

    public bool Disable()
    {
        lock (_gate)
        {
            if (!Supported) return false;
            if (_saved.PreviousOutput is { } previous) _system.Run("pactl", "set-default-sink", previous);
            if (_saved.Pid is { } pid && _system.IsRunning(pid, ConfigPath)) _system.Kill(pid);
            _saved.Enabled = false; _saved.Pid = null; _nodeId = null; Persist();
            _enabled = false; _checkedAt = _now();
            return true;
        }
    }

    /// <summary>Sets one band; the gain is kept in 0.5 dB steps within the limit.</summary>
    public bool SetBand(int band, double gain)
    {
        if (band < 0 || band >= Freqs.Length || !double.IsFinite(gain)) return false;
        lock (_gate)
        {
            if (!Supported) return false;
            _saved.Gains[band] = Clamp(gain); Persist();
            return FindNode() is null || ApplyGains();
        }
    }

    public bool Reset()
    {
        lock (_gate)
        {
            if (!Supported) return false;
            _saved.Gains = new double[Freqs.Length]; Persist();
            return FindNode() is null || ApplyGains();
        }
    }

    private string? CurrentDefaultOutput()
    {
        var info = _system.Run("pactl", "get-default-sink")?.Trim();
        return string.IsNullOrEmpty(info) ? null : info;
    }

    private bool StartChain()
    {
        try { Directory.CreateDirectory(_dir); AppPaths.WriteAllTextPrivate(ConfigPath, BuildConfig(_saved.Gains, _saved.PreviousOutput)); }
        catch { return false; }
        // an old process of ours that is still alive but has no sink (a crashed chain) is replaced
        if (_saved.Pid is { } old && _system.IsRunning(old, ConfigPath)) _system.Kill(old);
        _saved.Pid = _system.Spawn("pipewire", "-c", ConfigPath);
        if (_saved.Pid is null) return false;
        for (var i = 0; i < 30; i++)
        {
            if (FindNode() is not null) return true;
            Thread.Sleep(100);
        }
        return false;
    }

    private int? FindNode()
    {
        var dump = _system.Run("pw-dump");
        _nodeId = dump is null ? null : NodeIdIn(dump);
        return _nodeId;
    }

    internal static int? NodeIdIn(string pwDump)
    {
        try
        {
            using var doc = JsonDocument.Parse(pwDump);
            foreach (var item in doc.RootElement.EnumerateArray())
            {
                if (item.TryGetProperty("type", out var type) && type.GetString() == "PipeWire:Interface:Node"
                    && item.TryGetProperty("info", out var info) && info.TryGetProperty("props", out var props)
                    && props.TryGetProperty("node.name", out var name) && name.GetString() == SinkName)
                    return item.GetProperty("id").GetInt32();
            }
        }
        catch { }
        return null;
    }

    private bool ApplyGains()
    {
        if (_nodeId is not { } id) return false;
        return _system.Run("pw-cli", "s", id.ToString(CultureInfo.InvariantCulture), "Props", ParamsFor(_saved.Gains)) is not null;
    }

    /// <summary>The Props argument that sets every band on both channels.</summary>
    internal static string ParamsFor(IReadOnlyList<double> gains)
    {
        var text = new StringBuilder("{ params = [");
        foreach (var side in "LR")
            for (var i = 0; i < gains.Count; i++)
                text.Append(CultureInfo.InvariantCulture, $" \"eq{side}{i}:Gain\" {gains[i]:0.0}");
        return text.Append(" ] }").ToString();
    }

    /// <summary>The filter chain's own PipeWire configuration (what pipewire's filter-chain service loads), with the gains
    /// the bands start at and the output it plays into (null: whatever PipeWire picks).</summary>
    internal static string BuildConfig(IReadOnlyList<double> gains, string? target)
    {
        var nodes = new List<string>();
        var links = new List<string>();
        foreach (var side in "LR")
            for (var i = 0; i < Freqs.Length; i++)
            {
                nodes.Add(string.Create(CultureInfo.InvariantCulture,
                    $"{{ type = builtin name = eq{side}{i} label = bq_peaking control = {{ \"Freq\" = {Freqs[i]} \"Q\" = {Q:0.00} \"Gain\" = {gains[i]:0.0} }} }}"));
                if (i > 0) links.Add($"{{ output = \"eq{side}{i - 1}:Out\" input = \"eq{side}{i}:In\" }}");
            }
        var tgt = target is null ? "" : $" target.object = \"{target.Replace("\\", "\\\\").Replace("\"", "\\\"")}\"";
        return $$"""
            # Written by PhoneBox for its Equalizer widget; it is rewritten whenever the equalizer starts.
            context.properties = { log.level = 0 }
            context.spa-libs = {
                audio.convert.* = audioconvert/libspa-audioconvert
                support.*       = support/libspa-support
            }
            context.modules = [
                { name = libpipewire-module-rt args = { } flags = [ ifexists nofail ] }
                { name = libpipewire-module-protocol-native }
                { name = libpipewire-module-client-node }
                { name = libpipewire-module-adapter }
                { name = libpipewire-module-filter-chain
                  args = {
                    node.description = "PhoneBox EQ"
                    media.name = "PhoneBox EQ"
                    filter.graph = {
                        nodes = [
                            {{string.Join("\n                ", nodes)}}
                        ]
                        links = [
                            {{string.Join("\n                ", links)}}
                        ]
                        inputs  = [ "eqL0:In" "eqR0:In" ]
                        outputs = [ "eqL{{Freqs.Length - 1}}:Out" "eqR{{Freqs.Length - 1}}:Out" ]
                    }
                    audio.channels = 2
                    audio.position = [ FL FR ]
                    capture.props  = { node.name = "{{SinkName}}" media.class = Audio/Sink }
                    playback.props = { node.name = "{{OutputName}}" node.passive = true{{tgt}} }
                  }
                }
            ]
            """;
    }
}
