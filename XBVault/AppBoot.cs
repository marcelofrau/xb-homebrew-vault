#nullable enable
using XBVault.Services;

namespace XBVault;

public static class AppBoot
{
    private static bool _pendingDesktopActivation;

    public static PreFlightReport? PreFlightReport { get; set; }

    public static bool StartedAtLogin { get; set; }

    public static event Action? DesktopActivationRequested;

    public static void RequestDesktopActivation()
    {
        if (DesktopActivationRequested is { } activate)
            activate();
        else
            _pendingDesktopActivation = true;
    }

    internal static void ApplyPendingDesktopActivation()
    {
        if (!_pendingDesktopActivation)
            return;

        _pendingDesktopActivation = false;
        RequestDesktopActivation();
    }
}
