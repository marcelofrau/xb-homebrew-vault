#nullable enable
using Avalonia;
using Avalonia.Markup.Xaml;
using System;

namespace XBVault.Localization;

/// <summary>
/// XAML markup extension that binds a property to a live-updating localized string.
/// Usage: <c>Text="{loc:Tr Settings.Title}"</c>
/// </summary>
public sealed class TrExtension : MarkupExtension
{
    public TrExtension()
    {
    }

    public TrExtension(string key)
    {
        Key = key;
    }

    public string Key { get; set; } = string.Empty;

    public string? StringFormat { get; set; }

    public override object ProvideValue(IServiceProvider serviceProvider)
    {
        var observable = string.IsNullOrEmpty(StringFormat)
            ? LocalizationService.Instance.GetObservable(Key)
            : LocalizationService.Instance.GetFormattedObservable(Key, StringFormat);

        return observable.ToBinding();
    }
}
