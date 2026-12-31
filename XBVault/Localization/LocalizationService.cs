#nullable enable
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using XBVault.Services;

namespace XBVault.Localization;

/// <summary>
/// Central localization service with automatic discovery of embedded JSON catalogs
/// (<c>XBVault/Localization/*.json</c>) and optional user-provided external catalogs
/// (<c>%APPDATA%/XBVault/languages/*.json</c>). Supports live language switching.
/// </summary>
public sealed class LocalizationService : INotifyPropertyChanged
{
    public const string AutoLanguageCode = "auto";
    public const string DefaultLanguageCode = "en";

    private const string EmbeddedPrefix = "XBVault.Localization.";

    private static readonly JsonDocumentOptions JsonOptions = new()
    {
        AllowTrailingCommas = true,
        CommentHandling = JsonCommentHandling.Skip
    };

    private static readonly string DefaultExternalLanguagesDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "XBVault",
        "languages");

    public static LocalizationService Instance { get; } = new();

    private readonly object _gate = new();
    private readonly Assembly _resourceAssembly;
    private readonly string? _externalLanguagesDir;

    private Dictionary<string, LanguageCatalog> _catalogs = new(StringComparer.OrdinalIgnoreCase);
    private List<LanguageInfo> _availableLanguages = [];
    private Dictionary<string, string> _activeStrings = new(StringComparer.Ordinal);
    private Dictionary<string, string> _fallbackStrings = new(StringComparer.Ordinal);

    private bool _initialized;

    public LocalizationService()
        : this(typeof(LocalizationService).Assembly, DefaultExternalLanguagesDir)
    {
    }

    internal LocalizationService(Assembly resourceAssembly, string? externalLanguagesDir)
    {
        _resourceAssembly = resourceAssembly;
        _externalLanguagesDir = externalLanguagesDir;
        LoadAllCatalogs();
        ApplyLanguageCore(DefaultLanguageCode, raiseEvents: false);
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public event EventHandler? LanguageChanged;

    /// <summary>
    /// The user's configured selection: <c>"auto"</c> or an explicit language code (e.g. <c>"pt-BR"</c>).
    /// </summary>
    public string SelectedLanguageCode { get; private set; } = AutoLanguageCode;

    /// <summary>
    /// The active concrete language code currently in use (e.g. <c>"en"</c>, <c>"pt-BR"</c>, <c>"es"</c>).
    /// </summary>
    public string CurrentLanguageCode { get; private set; } = DefaultLanguageCode;

    /// <summary>Culture corresponding to <see cref="CurrentLanguageCode"/>.</summary>
    public CultureInfo CurrentCulture { get; private set; } = CultureInfo.GetCultureInfo(DefaultLanguageCode);

    /// <summary>All discovered concrete languages (excluding the virtual "auto" entry).</summary>
    public IReadOnlyList<LanguageInfo> AvailableLanguages
    {
        get
        {
            lock (_gate)
                return _availableLanguages.ToList();
        }
    }

    /// <summary>Indexer for binding support.</summary>
    public string this[string key] => Get(key);

    /// <summary>Initializes the service from saved settings (safe to call multiple times).</summary>
    public void Initialize(string? savedLanguageCode)
    {
        lock (_gate)
        {
            if (!_initialized)
            {
                LoadAllCatalogs();
                _initialized = true;
            }
        }

        SetLanguage(string.IsNullOrWhiteSpace(savedLanguageCode) ? AutoLanguageCode : savedLanguageCode);
    }

    /// <summary>Rescans embedded and external language catalogs and re-applies the active selection.</summary>
    public void ReloadCatalogs()
    {
        string selected;
        lock (_gate)
        {
            LoadAllCatalogs();
            selected = SelectedLanguageCode;
        }

        SetLanguage(selected);
    }

    /// <summary>
    /// Switches the active language immediately and notifies all bound UI controls and listeners.
    /// </summary>
    public void SetLanguage(string? languageCode, CultureInfo? systemCultureOverride = null)
    {
        var requested = string.IsNullOrWhiteSpace(languageCode) ? AutoLanguageCode : languageCode.Trim();
        ApplyLanguageCore(requested, raiseEvents: true, systemCultureOverride);
    }

    /// <summary>
    /// Resolves a requested code (or <c>"auto"</c>) against discovered languages.
    /// </summary>
    public string ResolveLanguageCode(string? requestedCode, CultureInfo? systemCultureOverride = null)
    {
        lock (_gate)
            return ResolveLanguageCodeLocked(requestedCode, systemCultureOverride);
    }

    public string Get(string key)
    {
        if (string.IsNullOrEmpty(key))
            return string.Empty;

        lock (_gate)
        {
            if (_activeStrings.TryGetValue(key, out var val) && !string.IsNullOrEmpty(val))
                return val;
            if (_fallbackStrings.TryGetValue(key, out var fb) && !string.IsNullOrEmpty(fb))
                return fb;
            return key;
        }
    }

    public string Format(string key, params object?[] args)
        => FormatWithCulture(key, CurrentCulture, args);

    public string FormatInvariant(string key, params object?[] args)
        => FormatWithCulture(key, CultureInfo.InvariantCulture, args);

    private string FormatWithCulture(string key, IFormatProvider provider, params object?[] args)
    {
        var template = Get(key);
        if (args.Length == 0)
            return template;

        try
        {
            return string.Format(provider, template, args);
        }
        catch (FormatException ex)
        {
            Logger.Warn($"Localization format error for key '{key}' ({CurrentLanguageCode}): {ex.Message}");
            return template;
        }
    }

    /// <summary>
    /// Returns an <see cref="IObservable{T}"/> that emits the translated value for <paramref name="key"/>
    /// immediately and whenever the active language changes.
    /// </summary>
    public IObservable<string> GetObservable(string key)
        => new LocalizedStringObservable(this, key, stringFormat: null);

    /// <summary>
    /// Returns an <see cref="IObservable{T}"/> that formats the translated value for <paramref name="key"/>
    /// using <paramref name="stringFormat"/> (e.g. <c>"{0}:"</c>).
    /// </summary>
    public IObservable<string> GetFormattedObservable(string key, string stringFormat)
        => new LocalizedStringObservable(this, key, stringFormat);

    /// <summary>Returns all keys defined in a specific loaded language catalog (for diagnostics/tests).</summary>
    internal IReadOnlyDictionary<string, string>? GetCatalogEntries(string code)
    {
        lock (_gate)
            return _catalogs.TryGetValue(code, out var cat) ? cat.Strings : null;
    }

    private void ApplyLanguageCore(string requested, bool raiseEvents, CultureInfo? systemCultureOverride = null)
    {
        bool changed;
        lock (_gate)
        {
            var isAuto = string.Equals(requested, AutoLanguageCode, StringComparison.OrdinalIgnoreCase);
            var resolved = ResolveLanguageCodeLocked(requested, systemCultureOverride);
            var newSelected = isAuto ? AutoLanguageCode : resolved;

            changed = !string.Equals(SelectedLanguageCode, newSelected, StringComparison.OrdinalIgnoreCase)
                || !string.Equals(CurrentLanguageCode, resolved, StringComparison.OrdinalIgnoreCase)
                || _activeStrings.Count == 0;

            SelectedLanguageCode = newSelected;
            CurrentLanguageCode = resolved;

            _fallbackStrings = _catalogs.TryGetValue(DefaultLanguageCode, out var enCat)
                ? enCat.Strings
                : new Dictionary<string, string>(StringComparer.Ordinal);

            _activeStrings = _catalogs.TryGetValue(resolved, out var activeCat)
                ? activeCat.Strings
                : _fallbackStrings;

            try
            {
                CurrentCulture = CultureInfo.GetCultureInfo(resolved);
            }
            catch (CultureNotFoundException)
            {
                CurrentCulture = CultureInfo.InvariantCulture;
            }
        }

        if (raiseEvents && changed)
        {
            Logger.Info($"Language switched to {CurrentLanguageCode} (selected={SelectedLanguageCode})");
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("Item"));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("Item[]"));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(CurrentLanguageCode)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(SelectedLanguageCode)));
            LanguageChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private string ResolveLanguageCodeLocked(string? requestedCode, CultureInfo? systemCultureOverride)
    {
        if (_catalogs.Count == 0)
            return DefaultLanguageCode;

        if (string.IsNullOrWhiteSpace(requestedCode)
            || string.Equals(requestedCode, AutoLanguageCode, StringComparison.OrdinalIgnoreCase))
        {
            var culture = systemCultureOverride ?? CultureInfo.CurrentUICulture;
            var matched = FindBestMatchLocked(culture.Name)
                ?? FindBestMatchLocked(culture.TwoLetterISOLanguageName);
            return matched ?? (_catalogs.ContainsKey(DefaultLanguageCode) ? DefaultLanguageCode : _catalogs.Keys.First());
        }

        var direct = FindBestMatchLocked(requestedCode);
        return direct ?? (_catalogs.ContainsKey(DefaultLanguageCode) ? DefaultLanguageCode : _catalogs.Keys.First());
    }

    private string? FindBestMatchLocked(string? candidate)
    {
        if (string.IsNullOrWhiteSpace(candidate))
            return null;

        var normalized = candidate.Trim().Replace('_', '-');

        // 1. Exact match (case-insensitive)
        if (_catalogs.TryGetValue(normalized, out var exact))
            return exact.Info.Code;

        // 2. Match base language tag (e.g., "pt-PT" -> "pt-BR", "es-MX" -> "es", "pt" -> "pt-BR")
        var dashIdx = normalized.IndexOf('-');
        var baseTag = dashIdx > 0 ? normalized[..dashIdx] : normalized;

        if (_catalogs.TryGetValue(baseTag, out var baseExact))
            return baseExact.Info.Code;

        var prefixMatch = _catalogs.Values
            .Select(c => c.Info.Code)
            .FirstOrDefault(code => code.StartsWith(baseTag + "-", StringComparison.OrdinalIgnoreCase));

        return prefixMatch;
    }

    private void LoadAllCatalogs()
    {
        var catalogs = new Dictionary<string, LanguageCatalog>(StringComparer.OrdinalIgnoreCase);

        // 1. Built-in embedded JSON files under Localization/*.json
        foreach (var resourceName in _resourceAssembly.GetManifestResourceNames())
        {
            if (!resourceName.StartsWith(EmbeddedPrefix, StringComparison.Ordinal)
                || !resourceName.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                continue;

            var fileCode = resourceName[EmbeddedPrefix.Length..^".json".Length];
            try
            {
                using var stream = _resourceAssembly.GetManifestResourceStream(resourceName);
                if (stream is null) continue;
                var parsed = ParseCatalog(stream, fileCode, isBuiltIn: true, externalPath: null);
                if (parsed is not null)
                    catalogs[parsed.Info.Code] = parsed;
            }
            catch (Exception ex)
            {
                Logger.Error(ex, $"Localization: failed to load embedded catalog '{resourceName}'");
            }
        }

        // 2. Optional user/community external JSON files in %APPDATA%/XBVault/languages/*.json
        if (!string.IsNullOrEmpty(_externalLanguagesDir) && Directory.Exists(_externalLanguagesDir))
        {
            foreach (var filePath in Directory.EnumerateFiles(_externalLanguagesDir, "*.json"))
            {
                var fileCode = Path.GetFileNameWithoutExtension(filePath);
                try
                {
                    using var stream = File.OpenRead(filePath);
                    var parsed = ParseCatalog(stream, fileCode, isBuiltIn: false, externalPath: filePath);
                    if (parsed is null) continue;

                    if (catalogs.TryGetValue(parsed.Info.Code, out var existing))
                    {
                        // Merge external overrides on top of built-in catalog
                        var merged = new Dictionary<string, string>(existing.Strings, StringComparer.Ordinal);
                        foreach (var kv in parsed.Strings)
                            merged[kv.Key] = kv.Value;
                        catalogs[parsed.Info.Code] = new LanguageCatalog(parsed.Info, merged);
                    }
                    else
                    {
                        catalogs[parsed.Info.Code] = parsed;
                    }
                }
                catch (Exception ex)
                {
                    Logger.Warn($"Localization: failed to load external catalog '{filePath}': {ex.Message}");
                }
            }
        }

        _catalogs = catalogs;
        _availableLanguages = catalogs.Values
            .Select(c => c.Info)
            .OrderBy(i => string.Equals(i.Code, DefaultLanguageCode, StringComparison.OrdinalIgnoreCase) ? 0 : 1)
            .ThenBy(i => i.NativeName, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static LanguageCatalog? ParseCatalog(Stream stream, string fallbackCode, bool isBuiltIn, string? externalPath)
    {
        using var doc = JsonDocument.Parse(stream, JsonOptions);
        if (doc.RootElement.ValueKind != JsonValueKind.Object)
            return null;

        var code = fallbackCode;
        var name = fallbackCode;
        var nativeName = fallbackCode;
        var strings = new Dictionary<string, string>(StringComparer.Ordinal);

        foreach (var prop in doc.RootElement.EnumerateObject())
        {
            if (prop.Name == "_meta" && prop.Value.ValueKind == JsonValueKind.Object)
            {
                if (prop.Value.TryGetProperty("code", out var c) && c.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(c.GetString()))
                    code = c.GetString()!.Trim();
                if (prop.Value.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(n.GetString()))
                    name = n.GetString()!.Trim();
                if (prop.Value.TryGetProperty("nativeName", out var nn) && nn.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(nn.GetString()))
                    nativeName = nn.GetString()!.Trim();
            }
            else if (prop.Value.ValueKind == JsonValueKind.String)
            {
                strings[prop.Name] = prop.Value.GetString() ?? string.Empty;
            }
        }

        var info = new LanguageInfo(code, name, nativeName, isBuiltIn, externalPath);
        return new LanguageCatalog(info, strings);
    }

    private sealed record LanguageCatalog(LanguageInfo Info, Dictionary<string, string> Strings);

    private sealed class LocalizedStringObservable : IObservable<string>
    {
        private readonly LocalizationService _service;
        private readonly string _key;
        private readonly string? _stringFormat;

        public LocalizedStringObservable(LocalizationService service, string key, string? stringFormat)
        {
            _service = service;
            _key = key;
            _stringFormat = stringFormat;
        }

        public IDisposable Subscribe(IObserver<string> observer)
        {
            ArgumentNullException.ThrowIfNull(observer);
            observer.OnNext(Resolve());

            EventHandler handler = (_, _) => observer.OnNext(Resolve());
            _service.LanguageChanged += handler;
            return new Subscription(_service, handler);
        }

        private string Resolve()
        {
            var value = _service.Get(_key);
            if (string.IsNullOrEmpty(_stringFormat))
                return value;

            try
            {
                return string.Format(_service.CurrentCulture, _stringFormat, value);
            }
            catch (FormatException)
            {
                return value;
            }
        }

        private sealed class Subscription : IDisposable
        {
            private LocalizationService? _service;
            private EventHandler? _handler;

            public Subscription(LocalizationService service, EventHandler handler)
            {
                _service = service;
                _handler = handler;
            }

            public void Dispose()
            {
                if (_service is not null && _handler is not null)
                {
                    _service.LanguageChanged -= _handler;
                    _service = null;
                    _handler = null;
                }
            }
        }
    }
}
