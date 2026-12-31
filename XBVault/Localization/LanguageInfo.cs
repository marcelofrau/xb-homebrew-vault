#nullable enable
using System;
using System.ComponentModel;

namespace XBVault.Localization;

/// <summary>
/// Metadata describing an available application language.
/// </summary>
public sealed class LanguageInfo : INotifyPropertyChanged
{
    private string _nativeName;

    public LanguageInfo(
        string code,
        string name,
        string nativeName,
        bool isBuiltIn = true,
        string? externalFilePath = null)
    {
        Code = code;
        Name = name;
        _nativeName = nativeName;
        IsBuiltIn = isBuiltIn;
        ExternalFilePath = externalFilePath;
    }

    public string Code { get; }

    public string Name { get; }

    public string NativeName
    {
        get => _nativeName;
        internal set
        {
            if (_nativeName == value) return;
            _nativeName = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(NativeName)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(DisplayName)));
        }
    }

    public bool IsBuiltIn { get; }

    public string? ExternalFilePath { get; }

    public bool IsAuto => string.Equals(Code, LocalizationService.AutoLanguageCode, StringComparison.OrdinalIgnoreCase);

    /// <summary>Label displayed in the Settings language selector.</summary>
    public string DisplayName => NativeName;

    public event PropertyChangedEventHandler? PropertyChanged;

    public override string ToString() => DisplayName;
}
