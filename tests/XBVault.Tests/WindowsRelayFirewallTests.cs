using XBVault.Services;

namespace XBVault.Tests;

public class WindowsRelayFirewallTests
{
    [Theory]
    [InlineData("*", 8766, true)]
    [InlineData(null, 8767, true)]
    [InlineData("8766, 8768", 8767, false)]
    [InlineData("8766, 8768", 8768, true)]
    [InlineData("8765-8770", 8767, true)]
    [InlineData("RPC, 80-443", 8766, false)]
    public void MatchesPort_RecognizesOnlyRulesCoveringTheListener(string? ports, int listener, bool expected)
    {
        Assert.Equal(expected, WindowsRelayFirewall.MatchesPort(ports, listener));
    }
}
