using System.Runtime.CompilerServices;
using XBVault.Helpers;
using XBVault.Localization;
using XBVault.Services;

namespace XBVault.Tests;

internal static class TestInitializer
{
    [ModuleInitializer]
    public static void Init()
    {
        Logger.MinLevel = LogLevel.Fatal;
        UIHelpers.DispatchOverride = static action => action();
        LocalizationService.Instance.SetLanguage(LocalizationService.DefaultLanguageCode);
    }
}
