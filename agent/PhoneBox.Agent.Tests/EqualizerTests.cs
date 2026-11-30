using System.Text.Json;
using PhoneBox.Agent;
using Xunit;

/// <summary>The ten-band equalizer against a fake sound server (never the real PipeWire or the user's default output).</summary>
public sealed class EqualizerTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "phonebox-eq-" + Guid.NewGuid().ToString("N"));
    public EqualizerTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    /// <summary>Plays the part of pipewire, pw-dump, pw-cli and pactl; the sink exists once "pipewire" was started.</summary>
    private sealed class FakeSystem(params string[] missing) : IEqualizerSystem
    {
        public static readonly string Dump = """[{"id":7,"type":"PipeWire:Interface:Client","info":{}},{"id":42,"type":"PipeWire:Interface:Node","info":{"props":{"node.name":"phonebox_eq_sink"}}}]""";
        public readonly List<string> Calls = [];
        public bool SinkUp;
        public string DefaultSink = "alsa_output.speakers";
        public int? SpawnedPid;
        public bool Has(string tool) => !missing.Contains(tool);
        public string? Run(string tool, params string[] args)
        {
            Calls.Add(tool + " " + string.Join(' ', args));
            if (tool == "pw-dump") return SinkUp ? Dump : "[]";
            if (tool == "pactl" && args is ["get-default-sink"]) return DefaultSink + "\n";
            if (tool == "pactl" && args is ["set-default-sink", var name]) DefaultSink = name;
            return "";
        }
        public int? Spawn(string tool, params string[] args) { Calls.Add("spawn " + tool + " " + string.Join(' ', args)); SinkUp = true; return SpawnedPid = 4242; }
        public bool IsRunning(int pid, string part) => SinkUp && pid == SpawnedPid;
        public void Kill(int pid) { Calls.Add("kill " + pid); SinkUp = false; }
    }

    private AudioEqualizer Make(FakeSystem system) => new(system, _dir, () => 1_000_000);

    [Theory]
    [InlineData(0, 0)]
    [InlineData(3.2, 3)]
    [InlineData(3.3, 3.5)]
    [InlineData(20, 12)]
    [InlineData(-20, -12)]
    [InlineData(double.NaN, 0)]
    [InlineData(double.PositiveInfinity, 0)]
    public void GainsAreKeptInHalfDecibelStepsWithinTheLimit(double given, double expected) =>
        Assert.Equal(expected, AudioEqualizer.Clamp(given));

    [Fact]
    public void FindsTheEqualizersNodeInAPipewireDump()
    {
        Assert.Equal(AudioEqualizer.SinkName, "phonebox_eq_sink");
        Assert.Equal(42, AudioEqualizer.NodeIdIn(FakeSystem.Dump));
        Assert.Null(AudioEqualizer.NodeIdIn("""[{"id":5,"type":"PipeWire:Interface:Node","info":{"props":{"node.name":"other"}}}]"""));
        Assert.Null(AudioEqualizer.NodeIdIn("not json"));
    }

    [Fact]
    public void TheLiveParametersSetEveryBandOnBothChannels()
    {
        var text = AudioEqualizer.ParamsFor([0, 0, 4, 0, 0, 0, 0, 0, 0, -12.5 + 0.5]);
        Assert.StartsWith("{ params = [", text);
        Assert.Contains("\"eqL2:Gain\" 4.0", text);
        Assert.Contains("\"eqR2:Gain\" 4.0", text);
        Assert.Contains("\"eqR9:Gain\" -12.0", text);
        Assert.Equal(20, text.Split("\"eq").Length - 1);
    }

    [Fact]
    public void TheChainConfigurationHasTenBandsPerChannelAndThePlaybackTarget()
    {
        var conf = AudioEqualizer.BuildConfig([0, 0, 3, 0, 0, 0, 0, 0, 0, 0], "alsa_output.speakers");
        Assert.Equal(20, conf.Split("label = bq_peaking").Length - 1);
        Assert.Contains("\"Freq\" = 125 \"Q\" = 1.41 \"Gain\" = 3.0", conf);
        Assert.Contains($"node.name = \"{AudioEqualizer.SinkName}\" media.class = Audio/Sink", conf);
        Assert.Contains("target.object = \"alsa_output.speakers\"", conf);
        Assert.DoesNotContain("target.object", AudioEqualizer.BuildConfig(new double[10], null));
    }

    [Fact]
    public void WithoutPipewireToolsTheEqualizerSaysSo()
    {
        var eq = Make(new FakeSystem("pw-cli"));
        var state = eq.State();
        Assert.False(state.Available);
        Assert.False(state.Enabled);
        Assert.NotNull(state.Error);
        Assert.False(eq.Enable());
        Assert.False(eq.SetBand(0, 3));
    }

    [Fact]
    public void AnEqualizerAlreadyRunningIsReportedOnAtTheFirstLook()
    {
        if (!OperatingSystem.IsLinux()) return;
        var eq = Make(new FakeSystem { SinkUp = true });
        Assert.True(eq.State().Enabled);
        Assert.False(Make(new FakeSystem()).State().Enabled);
    }

    [Fact]
    public void TurningItOnStartsTheChainPlaysIntoThePreviousOutputAndMakesItTheDefault()
    {
        if (!OperatingSystem.IsLinux()) return;
        var system = new FakeSystem();
        var eq = Make(system);
        Assert.True(eq.Enable());
        Assert.Contains($"spawn pipewire -c {eq.ConfigPath}", system.Calls);
        Assert.Contains("target.object = \"alsa_output.speakers\"", File.ReadAllText(eq.ConfigPath));
        Assert.Equal(AudioEqualizer.SinkName, system.DefaultSink);
        Assert.True(eq.State().Enabled);
    }

    [Fact]
    public void TurningItOffGivesTheOutputBackAndStopsOnlyItsOwnProcess()
    {
        if (!OperatingSystem.IsLinux()) return;
        var system = new FakeSystem();
        var eq = Make(system);
        Assert.True(eq.Enable());
        Assert.True(eq.Disable());
        Assert.Equal("alsa_output.speakers", system.DefaultSink);
        Assert.Contains("kill 4242", system.Calls);
    }

    [Fact]
    public void AFaderMovesWhileTheSoundPlaysAndTheCurveSurvivesARestart()
    {
        if (!OperatingSystem.IsLinux()) return;
        var system = new FakeSystem();
        var eq = Make(system);
        Assert.True(eq.Enable());
        system.Calls.Clear();
        Assert.True(eq.SetBand(5, 6.2));
        Assert.Single(system.Calls, c => c.StartsWith("pw-cli s 42 Props") && c.Contains("\"eqL5:Gain\" 6.0"));
        Assert.Equal(6.0, eq.State().Gains[5]);
        Assert.Equal(6.0, Make(system).State().Gains[5]); // read back from the saved file
        Assert.True(eq.Reset());
        Assert.All(eq.State().Gains, g => Assert.Equal(0, g));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(10)]
    public void ABandThatDoesNotExistIsRefused(int band)
    {
        var eq = Make(new FakeSystem());
        Assert.False(eq.SetBand(band, 3));
    }

    [Fact]
    public void AFaderMovedBeforeTheEqualizerIsOnIsKeptForWhenItStarts()
    {
        if (!OperatingSystem.IsLinux()) return;
        var system = new FakeSystem();
        var eq = Make(system);
        Assert.True(eq.SetBand(2, 4));
        Assert.DoesNotContain(system.Calls, c => c.StartsWith("pw-cli"));
        Assert.True(eq.Enable());
        Assert.Contains("\"Gain\" = 4.0", File.ReadAllText(eq.ConfigPath));
    }

    [Fact]
    public void RestoringAfterARestartStartsTheChainOnlyIfItWasOn()
    {
        if (!OperatingSystem.IsLinux()) return;
        var first = new FakeSystem();
        Assert.True(Make(first).Enable());
        var later = new FakeSystem { DefaultSink = "alsa_output.speakers" }; // a new sound server: no sink yet
        Make(later).RestoreIfWanted();
        Assert.Contains(later.Calls, c => c.StartsWith("spawn pipewire"));

        var off = new FakeSystem();
        var eq = Make(off); Assert.True(eq.Disable()); // saved as off
        var after = new FakeSystem();
        Make(after).RestoreIfWanted();
        Assert.DoesNotContain(after.Calls, c => c.StartsWith("spawn"));
    }
}
