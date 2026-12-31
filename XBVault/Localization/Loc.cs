#nullable enable
namespace XBVault.Localization;

/// <summary>
/// Short static facade over <see cref="LocalizationService.Instance"/> for C# code-behind and ViewModels.
/// </summary>
public static class Loc
{
    public static string T(string key) => LocalizationService.Instance.Get(key);

    public static string F(string key, params object?[] args) => LocalizationService.Instance.Format(key, args);

    public static string FI(string key, params object?[] args) => LocalizationService.Instance.FormatInvariant(key, args);
}
