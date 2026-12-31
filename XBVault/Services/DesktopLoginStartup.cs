using System.Security;
using System.Xml.Linq;
using Microsoft.Win32;

namespace XBVault.Services;

internal static class DesktopLoginStartup
{
    public const string LoginArgument = "--start-at-login";
    private const string AppName = "XBVault";
    private const string AppId = "io.github.marcelofrau.xbvault";
    private const string WindowsRunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

    public static bool IsRegistered()
    {
        if (OperatingSystem.IsWindows())
        {
            using var key = Registry.CurrentUser.OpenSubKey(WindowsRunKey);
            return key?.GetValue(AppName) is string;
        }

        return File.Exists(GetRegistrationPath());
    }

    public static void SetRegistered(bool enabled)
    {
        if (OperatingSystem.IsWindows())
        {
            if (enabled)
            {
                using var key = Registry.CurrentUser.CreateSubKey(WindowsRunKey);
                key.SetValue(AppName, $"\"{GetExecutable()}\" {LoginArgument}", RegistryValueKind.String);
            }
            else
            {
                using var key = Registry.CurrentUser.OpenSubKey(WindowsRunKey, writable: true);
                key?.DeleteValue(AppName, throwOnMissingValue: false);
            }
            return;
        }

        var path = GetRegistrationPath();
        if (!enabled)
        {
            if (File.Exists(path))
                File.Delete(path);
            return;
        }

        var executable = GetExecutable();
        var contents = OperatingSystem.IsMacOS() ? CreateLaunchAgent(executable) : CreateDesktopEntry(executable);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporary = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllText(temporary, contents);
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    private static string GetExecutable()
    {
        var executable = Environment.ProcessPath;
        if (string.IsNullOrEmpty(executable) || Path.GetFileNameWithoutExtension(executable) == "dotnet")
            throw new InvalidOperationException("The XBVault desktop executable is required for login startup.");

        return executable;
    }

    private static string GetRegistrationPath()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (OperatingSystem.IsMacOS())
            return Path.Combine(home, "Library", "LaunchAgents", $"{AppId}.plist");
        if (OperatingSystem.IsLinux())
        {
            var config = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME");
            if (!Path.IsPathFullyQualified(config ?? string.Empty))
                config = Path.Combine(home, ".config");
            return Path.Combine(config!, "autostart", $"{AppId}.desktop");
        }

        throw new PlatformNotSupportedException();
    }

    internal static string CreateDesktopEntry(string executable)
    {
        // The Exec grammar is applied after desktop-entry string unescaping.
        var quotedPath = executable.Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("\"", "\\\"", StringComparison.Ordinal)
            .Replace("`", "\\`", StringComparison.Ordinal)
            .Replace("$", "\\$", StringComparison.Ordinal)
            .Replace("%", "%%", StringComparison.Ordinal);
        var value = quotedPath.Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("\n", "\\n", StringComparison.Ordinal)
            .Replace("\r", "\\r", StringComparison.Ordinal)
            .Replace("\t", "\\t", StringComparison.Ordinal);
        // GLib checks the first token before expanding field codes such as %%.
        // Using env keeps the absolute path out of that lookup without invoking a shell.
        return $"[Desktop Entry]\nType=Application\nName=XB Homebrew Vault\nExec=env -- \"{value}\" {LoginArgument}\nTerminal=false\n";
    }

    internal static string CreateLaunchAgent(string executable) =>
        new XDocument(
            new XDocumentType("plist", "-//Apple//DTD PLIST 1.0//EN", "http://www.apple.com/DTDs/PropertyList-1.0.dtd", null),
            new XElement("plist", new XAttribute("version", "1.0"),
                new XElement("dict",
                    new XElement("key", "Label"), new XElement("string", AppId),
                    new XElement("key", "ProgramArguments"),
                    new XElement("array", new XElement("string", executable), new XElement("string", LoginArgument)),
                    new XElement("key", "RunAtLoad"), new XElement("true"),
                    new XElement("key", "LimitLoadToSessionType"), new XElement("string", "Aqua")))).ToString();

    internal static bool IsRegistrationError(Exception ex) =>
        ex is IOException or UnauthorizedAccessException or SecurityException or InvalidOperationException or PlatformNotSupportedException;
}
