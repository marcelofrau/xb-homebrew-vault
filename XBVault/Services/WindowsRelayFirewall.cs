using System.Collections;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.CSharp.RuntimeBinder;
using Microsoft.Win32.SafeHandles;

namespace XBVault.Services;

internal static class WindowsRelayFirewall
{
    private const int Inbound = 1;
    private const int Block = 0;
    private const int Tcp = 6;
    private const int Udp = 17;
    private const int AnyProtocol = 256;

    public static bool HasExplicitBlock(int tcpPort, bool udpDiscovery)
    {
        if (!OperatingSystem.IsWindows() || Environment.ProcessPath is not { } executable)
            return false;

        try
        {
            var policyType = Type.GetTypeFromProgID("HNetCfg.FwPolicy2");
            if (policyType is null || Activator.CreateInstance(policyType) is not { } instance)
                return false;

            dynamic policy = instance;
            int current = policy.CurrentProfileTypes;
            var enabledProfiles = 0;
            foreach (var profile in new[] { 1, 2, 4 }) // Domain, Private, Public
            {
                if ((current & profile) != 0 && policy.FirewallEnabled[profile])
                    enabledProfiles |= profile;
            }
            if (enabledProfiles == 0)
                return false;

            var canonicalExecutable = CanonicalPath(executable);
            foreach (dynamic rule in (IEnumerable)policy.Rules)
            {
                if (!rule.Enabled || rule.Action != Block || rule.Direction != Inbound ||
                    ((int)rule.Profiles & enabledProfiles) == 0)
                    continue;

                string? application = rule.ApplicationName;
                if (string.IsNullOrWhiteSpace(application))
                    continue;

                var path = Environment.ExpandEnvironmentVariables(application.Trim('"'));
                if (!Path.IsPathFullyQualified(path) || path.StartsWith(@"\\", StringComparison.Ordinal) ||
                    !Path.GetFileName(path).Equals(Path.GetFileName(executable), StringComparison.OrdinalIgnoreCase) ||
                    !CanonicalPath(path).Equals(canonicalExecutable, StringComparison.OrdinalIgnoreCase))
                    continue;

                int protocol = rule.Protocol;
                if (protocol == AnyProtocol ||
                    (protocol == Tcp && MatchesPort((string?)rule.LocalPorts, tcpPort)) ||
                    (protocol == Udp && udpDiscovery &&
                        MatchesPort((string?)rule.LocalPorts, CompanionRelayService.DefaultUdpDiscoveryPort)))
                    return true;
            }
        }
        catch (Exception ex) when (ex is COMException or RuntimeBinderException or UnauthorizedAccessException)
        {
            Logger.Debug($"Could not read Windows Firewall rules for the Relay: {ex.Message}");
        }

        return false;
    }

    internal static bool MatchesPort(string? ports, int port)
    {
        if (string.IsNullOrWhiteSpace(ports) || ports == "*")
            return true;

        foreach (var entry in ports.Split(',', StringSplitOptions.TrimEntries))
        {
            var range = entry.Split('-', 2, StringSplitOptions.TrimEntries);
            if (!int.TryParse(range[0], NumberStyles.None, CultureInfo.InvariantCulture, out var first))
                continue;
            if (range.Length == 1 && first == port)
                return true;
            if (range.Length == 2 && first <= port &&
                int.TryParse(range[1], NumberStyles.None, CultureInfo.InvariantCulture, out var last) && port <= last)
                return true;
        }
        return false;
    }

    private static string CanonicalPath(string path)
    {
        try
        {
            using var handle = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var buffer = new char[1024];
            var length = GetFinalPathNameByHandleW(handle, buffer, (uint)buffer.Length, 0);
            if (length > 0 && length < buffer.Length)
                return new string(buffer, 0, (int)length);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            // The firewall can also keep rules for executables that no longer exist.
        }
        return path;
    }

    [SupportedOSPlatform("windows")]
    public static void OpenSettings()
        => PlatformHelper.OpenUrl(Path.Combine(Environment.SystemDirectory, "wf.msc"));

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint GetFinalPathNameByHandleW(SafeFileHandle file, [Out] char[] path, uint pathLength, uint flags);
}
