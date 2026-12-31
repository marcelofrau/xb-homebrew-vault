using System.Xml.Linq;
using XBVault.Services;

namespace XBVault.Tests;

public class DesktopLoginStartupTests
{
    [Fact]
    public void LinuxEntry_QuotesExecutableAndAlwaysPassesSilentLoginArgument()
    {
        const string executable = "/home/user/My apps/XBVault $100%/XBVault.Desktop";

        var entry = DesktopLoginStartup.CreateDesktopEntry(executable);

        Assert.Contains(
            """Exec=env -- "/home/user/My apps/XBVault \\$100%%/XBVault.Desktop" --start-at-login""",
            entry);
        Assert.Contains("Terminal=false", entry);
    }

    [Fact]
    public void MacLaunchAgent_PreservesArgumentsAndRunsInTheGraphicalLoginSession()
    {
        const string executable = "/Users/user/Apps & Tools/XBVault.Desktop";

        var plist = XDocument.Parse(DesktopLoginStartup.CreateLaunchAgent(executable));
        var entries = plist.Root!.Element("dict")!.Elements().Chunk(2)
            .ToDictionary(pair => pair[0].Value, pair => pair[1]);

        Assert.Equal([executable, "--start-at-login"], entries["ProgramArguments"].Elements().Select(entry => entry.Value));
        Assert.Equal("true", entries["RunAtLoad"].Name.LocalName);
        Assert.Equal("Aqua", entries["LimitLoadToSessionType"].Value);
    }
}
