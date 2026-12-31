using System.Globalization;
using System.Text.RegularExpressions;
using Avalonia.Data;
using XBVault.Localization;
using XBVault.Models;
using XBVault.Services;
using XBVault.ViewModels;

namespace XBVault.Tests;

[Collection("GlobalSettings")]
public class LocalizationTests : IDisposable
{
    private static readonly Regex PlaceholderRegex = new(@"\{(\d+)(?:[:][^}]*)?\}", RegexOptions.Compiled);

    private readonly string _tempDir;
    private readonly string _origLanguageSetting;

    public LocalizationTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "xbvault-i18n-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
        _origLanguageSetting = SettingsService.Current.Language;
    }

    public void Dispose()
    {
        SettingsService.Current.Language = _origLanguageSetting;
        if (Directory.Exists(_tempDir))
            Directory.Delete(_tempDir, recursive: true);
    }

    private static LocalizationService CreateIsolatedService(string? externalDir = null)
        => new(typeof(LocalizationService).Assembly, externalDir);

    [Fact]
    public void BuiltInCatalogs_AutoDiscoverEnglishPortugueseAndSpanish()
    {
        var svc = CreateIsolatedService();
        var codes = svc.AvailableLanguages.Select(l => l.Code).ToList();

        Assert.Contains("en", codes);
        Assert.Contains("pt-BR", codes);
        Assert.Contains("es", codes);
        Assert.Equal("en", codes[0]); // English listed first
    }

    [Fact]
    public void BuiltInCatalogs_HaveCompleteKeyParityAndNonEmptyValues()
    {
        var svc = CreateIsolatedService();
        var en = svc.GetCatalogEntries("en");
        Assert.NotNull(en);
        Assert.NotEmpty(en);

        foreach (var lang in svc.AvailableLanguages)
        {
            var entries = svc.GetCatalogEntries(lang.Code);
            Assert.NotNull(entries);

            var missing = en.Keys.Where(k => !entries.ContainsKey(k)).ToList();
            var extra = entries.Keys.Where(k => !en.ContainsKey(k)).ToList();
            var empty = entries.Where(kv => string.IsNullOrWhiteSpace(kv.Value)).Select(kv => kv.Key).ToList();

            Assert.True(missing.Count == 0, $"Language '{lang.Code}' is missing keys: {string.Join(", ", missing.Take(10))}");
            Assert.True(extra.Count == 0, $"Language '{lang.Code}' has extra keys not in en.json: {string.Join(", ", extra.Take(10))}");
            Assert.True(empty.Count == 0, $"Language '{lang.Code}' has empty values for: {string.Join(", ", empty.Take(10))}");
        }
    }

    [Fact]
    public void BuiltInCatalogs_HaveMatchingFormatPlaceholders()
    {
        var svc = CreateIsolatedService();
        var en = svc.GetCatalogEntries("en")!;

        foreach (var lang in svc.AvailableLanguages.Where(l => l.Code != "en"))
        {
            var entries = svc.GetCatalogEntries(lang.Code)!;
            var mismatches = new List<string>();

            foreach (var (key, enValue) in en)
            {
                var enPlaceholders = PlaceholderRegex.Matches(enValue).Select(m => m.Value).Distinct().OrderBy(x => x).ToList();
                var locPlaceholders = PlaceholderRegex.Matches(entries[key]).Select(m => m.Value).Distinct().OrderBy(x => x).ToList();
                if (!enPlaceholders.SequenceEqual(locPlaceholders))
                    mismatches.Add($"{key}: en=[{string.Join(",", enPlaceholders)}] vs {lang.Code}=[{string.Join(",", locPlaceholders)}]");
            }

            Assert.True(mismatches.Count == 0, $"Placeholder mismatch in '{lang.Code}':\n{string.Join("\n", mismatches.Take(10))}");
        }
    }

    [Theory]
    [InlineData("pt-BR", "pt-BR")]
    [InlineData("pt-PT", "pt-BR")]
    [InlineData("pt", "pt-BR")]
    [InlineData("es-ES", "es")]
    [InlineData("es-MX", "es")]
    [InlineData("en-US", "en")]
    [InlineData("ja-JP", "en")]
    public void AutoLanguageResolution_MapsSystemCultureWithFallback(string cultureName, string expectedCode)
    {
        var svc = CreateIsolatedService();
        var resolved = svc.ResolveLanguageCode(LocalizationService.AutoLanguageCode, CultureInfo.GetCultureInfo(cultureName));
        Assert.Equal(expectedCode, resolved);
    }

    [Fact]
    public void SetLanguage_UpdatesValuesRaisesEventsAndNotifiesObservables()
    {
        var svc = CreateIsolatedService();
        var received = new List<string>();
        var languageChangedCount = 0;
        var propertyChangedNames = new List<string?>();

        svc.LanguageChanged += (_, _) => languageChangedCount++;
        svc.PropertyChanged += (_, e) => propertyChangedNames.Add(e.PropertyName);

        using (svc.GetObservable("Settings.Title").Subscribe(new TestObserver<string>(received.Add)))
        {
            Assert.Equal(["SETTINGS"], received);

            svc.SetLanguage("pt-BR");
            Assert.Equal("CONFIGURAÇÕES", svc.Get("Settings.Title"));
            Assert.Equal("CONFIGURAÇÕES", svc["Settings.Title"]);
            Assert.Equal("pt-BR", svc.CurrentLanguageCode);

            svc.SetLanguage("es");
            Assert.Equal("CONFIGURACIÓN", svc.Get("Settings.Title"));
            Assert.Equal("es", svc.CurrentLanguageCode);
        }

        // After dispose, observable no longer receives updates
        svc.SetLanguage("en");
        Assert.Equal(["SETTINGS", "CONFIGURAÇÕES", "CONFIGURACIÓN"], received);
        Assert.Equal(3, languageChangedCount);
        Assert.Contains("Item[]", propertyChangedNames);
    }

    [Fact]
    public void ExternalLanguageFolder_AddsNewLanguageAndFallsBackToEnglishForMissingKeys()
    {
        var frJson = """
        {
          "_meta": {
            "code": "fr",
            "name": "French",
            "nativeName": "Français"
          },
          "Settings.Title": "PARAMÈTRES"
        }
        """;
        File.WriteAllText(Path.Combine(_tempDir, "fr.json"), frJson);

        var svc = CreateIsolatedService(_tempDir);
        Assert.Contains(svc.AvailableLanguages, l => l.Code == "fr" && l.NativeName == "Français" && !l.IsBuiltIn);

        svc.SetLanguage("fr");
        Assert.Equal("PARAMÈTRES", svc.Get("Settings.Title"));
        // Missing key falls back cleanly to English
        Assert.Equal("Save", svc.Get("Common.Save"));
        // Completely unknown key returns the key itself
        Assert.Equal("Unknown.Key.Example", svc.Get("Unknown.Key.Example"));
    }

    [Fact]
    public void ExternalLanguageFolder_OverridesBuiltInLanguageEntries()
    {
        var overrideJson = """
        {
          "_meta": {
            "code": "pt-BR",
            "name": "Portuguese (Brazil)",
            "nativeName": "Português (Brasil)"
          },
          "Settings.Title": "AJUSTES CUSTOM"
        }
        """;
        File.WriteAllText(Path.Combine(_tempDir, "pt-BR.json"), overrideJson);

        var svc = CreateIsolatedService(_tempDir);
        svc.SetLanguage("pt-BR");
        Assert.Equal("AJUSTES CUSTOM", svc.Get("Settings.Title"));
        // Non-overridden keys still come from built-in pt-BR.json
        Assert.Equal("Salvar", svc.Get("Common.Save"));
    }

    [Fact]
    public void AppSettings_PersistsLanguageCode()
    {
        var path = Path.Combine(_tempDir, "settings.json");
        var original = new AppSettings { Language = "es" };
        SettingsService.SaveTo(path, original);

        var loaded = SettingsService.LoadFrom(path);
        Assert.Equal("es", loaded.Language);
    }

    [Fact]
    public void TrExtension_ReturnsLiveBindingBase()
    {
        var ext = new TrExtension("Settings.Title");
        var provided = ext.ProvideValue(null!);
        Assert.IsAssignableFrom<BindingBase>(provided);
    }

    [Fact]
    public void SettingsViewModel_SwitchingLanguageUpdatesServiceAndTracksDirtyState()
    {
        SettingsService.Current.Language = "en";
        var loc = CreateIsolatedService();
        loc.SetLanguage("en");

        var cache = new CacheService(Path.Combine(_tempDir, "cache"));
        var vm = new SettingsViewModel(new DummyAuthService(), cache, loc);

        Assert.False(vm.HasUnsavedChanges);
        Assert.Contains(vm.AvailableLanguages, l => l.Code == "auto");
        Assert.Contains(vm.AvailableLanguages, l => l.Code == "en");
        Assert.Contains(vm.AvailableLanguages, l => l.Code == "pt-BR");
        Assert.Contains(vm.AvailableLanguages, l => l.Code == "es");

        var ptOption = vm.AvailableLanguages.Single(l => l.Code == "pt-BR");
        vm.SelectedLanguage = ptOption;

        Assert.True(vm.HasUnsavedChanges);
        Assert.Equal("pt-BR", loc.CurrentLanguageCode);
        Assert.Equal("pt-BR", SettingsService.Current.Language);

        var esOption = vm.AvailableLanguages.Single(l => l.Code == "es");
        vm.SelectedLanguage = esOption;
        Assert.Equal("es", loc.CurrentLanguageCode);
    }

    private sealed class TestObserver<T>(Action<T> onNext) : IObserver<T>
    {
        public void OnCompleted() { }
        public void OnError(Exception error) { }
        public void OnNext(T value) => onNext(value);
    }

    private sealed class DummyAuthService : IXboxAuthService
    {
        public bool IsConfigured => false;
        public bool IsConnected => false;
        public string? SmbPassword => null;
        public string? Host => null;
#pragma warning disable CS0067
        public event Action<bool>? ConnectionChanged;
#pragma warning restore CS0067
        public void Configure(string baseUrl, string username, string password) { }
        public SshConnectionInfo GetSshCredentials() => new("localhost", 22, "u", "p");
        public Task<string?> FetchSmbPasswordAsync() => Task.FromResult<string?>(null);
        public string? GetDevPortalUrl() => null;
        public void MarkConnected() { }
        public void Disconnect() { }
        public Task<bool> EnsureConnectedAsync(CancellationToken ct = default) => Task.FromResult(false);
        public Task<ConnectionTestResult> TestConnectionAsync(CancellationToken ct = default) => Task.FromResult(new ConnectionTestResult(false, 0, null));
        public void Dispose() { }
    }
}
