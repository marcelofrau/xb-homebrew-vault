using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text;
using Avalonia.Threading;
using XBVault;
using XBVault.Services;

internal static class DesktopInstance
{
    private static readonly string UserKey = Convert.ToHexString(
        SHA256.HashData(Encoding.UTF8.GetBytes(Environment.UserName)).AsSpan(0, 12));
    public static string MutexName => $"XBVault.Desktop.{UserKey}";
    private static string PipeName => $"xbvault-open-{UserKey}";

    public static void Activate()
    {
        try
        {
            using var pipe = new NamedPipeClientStream(".", PipeName, PipeDirection.Out,
                PipeOptions.CurrentUserOnly);
            pipe.Connect(2000);
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or UnauthorizedAccessException)
        {
            Logger.Warn($"Could not open the running XBVault instance: {ex.Message}");
        }
    }

    public static async Task ListenAsync(CancellationToken ct)
    {
        try
        {
            using var pipe = new NamedPipeServerStream(PipeName, PipeDirection.In, 1,
                PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            while (!ct.IsCancellationRequested)
            {
                await pipe.WaitForConnectionAsync(ct).ConfigureAwait(false);
                pipe.Disconnect();
                Dispatcher.UIThread.Post(AppBoot.RequestDesktopActivation);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Logger.Warn($"Could not listen for XBVault activation: {ex.Message}");
        }
    }
}
