using PhoneBox.Agent;
using Xunit;

/// <summary>The swap figure comes from /proc/meminfo on Linux and from sysctl vm.swapusage on macOS; a machine without
/// swap gives (0, 0), and the panel then shows no swap rather than 0 of 0.</summary>
public sealed class UnixSwapTests
{
    [Fact]
    public void LinuxSwapIsTotalMinusFree()
    {
        var (used, total) = UnixSystem.ParseLinuxSwap("MemTotal:       16000000 kB\nSwapCached:            0 kB\nSwapTotal:       4194304 kB\nSwapFree:        3145728 kB\n");
        Assert.Equal(4194304d * 1024, total);
        Assert.Equal(1048576d * 1024, used);
    }

    [Theory]
    [InlineData("MemTotal: 1 kB\nSwapTotal:       0 kB\nSwapFree:        0 kB\n")]
    [InlineData("MemTotal: 1 kB\n")]
    [InlineData("")]
    [InlineData(null)]
    public void NoLinuxSwapGivesZero(string? meminfo) => Assert.Equal((0d, 0d), UnixSystem.ParseLinuxSwap(meminfo));

    [Fact]
    public void MacSwapReadsTheSysctlLine()
    {
        var (used, total) = UnixSystem.ParseMacSwap("total = 2048.00M  used = 1024.50M  free = 1023.50M  (encrypted)");
        Assert.Equal(2048d * 1024 * 1024, total);
        Assert.Equal(1024.5 * 1024 * 1024, used);
    }

    [Fact]
    public void MacWithoutSwapGivesZero() => Assert.Equal((0d, 0d), UnixSystem.ParseMacSwap("total = 0.00M  used = 0.00M  free = 0.00M  (encrypted)"));
}
