using XBVault.ViewModels;

namespace XBVault.Services;

internal static class DesktopXboxConnectionMonitor
{
    private static readonly TimeSpan ConnectedInterval = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan ConfirmLossInterval = TimeSpan.FromSeconds(3);
    private const int InitialRetrySeconds = 5;
    private const int MaxRetrySeconds = 60;

    public static async Task RunAsync(XboxAuthService auth, MainViewModel main, SettingsViewModel settings, CancellationToken ct)
    {
        using var changed = new SemaphoreSlim(0, 1);
        var listening = true;
        void Wake()
        {
            lock (changed)
            {
                if (listening && changed.CurrentCount == 0)
                    changed.Release();
            }
        }

        auth.ConnectionConfigurationChanged += Wake;
        settings.DesktopAutoConnectPolicyChanged += Wake;
        try
        {
            var retrySeconds = InitialRetrySeconds;
            var missedProbe = false;
            while (!ct.IsCancellationRequested)
            {
                main.IsSearchingXbox = auth.CanMonitorConnection && !auth.IsConnected;
                if (!auth.CanMonitorConnection)
                {
                    await changed.WaitAsync(ct);
                    missedProbe = false;
                    retrySeconds = InitialRetrySeconds;
                    continue;
                }

                var reachable = await auth.CheckDesktopConnectionAsync(missedProbe, ct);
                main.IsSearchingXbox = auth.CanMonitorConnection && !auth.IsConnected;
                missedProbe = reachable == false && auth.IsConnected;
                var delay = missedProbe ? ConfirmLossInterval
                    : reachable == true ? ConnectedInterval
                    : TimeSpan.FromSeconds(retrySeconds);
                retrySeconds = auth.IsConnected || reachable is null
                    ? InitialRetrySeconds
                    : Math.Min(MaxRetrySeconds, retrySeconds * 2);

                if (await changed.WaitAsync(delay, ct))
                {
                    missedProbe = false;
                    retrySeconds = InitialRetrySeconds;
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
        finally
        {
            settings.DesktopAutoConnectPolicyChanged -= Wake;
            auth.ConnectionConfigurationChanged -= Wake;
            lock (changed)
                listening = false;
        }
    }
}
