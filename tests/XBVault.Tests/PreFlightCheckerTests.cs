using System.Text.Json;
using XBVault.Models;
using XBVault.Services;

namespace XBVault.Tests;

public class PreFlightCheckerTests : IDisposable
{
    private readonly string _dir;
    private readonly string _settingsPath;
    private readonly string _cacheDir;
    private readonly string _logDir;

    public PreFlightCheckerTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "xbvault-preflight-tests", Guid.NewGuid().ToString("N"));
        _settingsPath = Path.Combine(_dir, "settings.json");
        _cacheDir = Path.Combine(_dir, "cache");
        _logDir = Path.Combine(_dir, "logs");
        Directory.CreateDirectory(_dir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_dir))
            Directory.Delete(_dir, true);
    }

    [Fact]
    public void Run_FreshInstall_ReturnsCleanReportAndCreatesLogDir()
    {
        var report = PreFlightChecker.Run(_settingsPath, _cacheDir, _logDir);

        Assert.False(report.SettingsReset);
        Assert.False(report.CacheCleared);
        Assert.False(report.LogDirUnavailable);
        Assert.Empty(report.Warnings);
        Assert.Empty(report.Errors);
        Assert.True(Directory.Exists(_logDir));
    }

    [Fact]
    public void Run_ValidSettingsAndValidCache_PreservesBoth()
    {
        File.WriteAllText(_settingsPath, JsonSerializer.Serialize(new AppSettings()));
        Directory.CreateDirectory(_cacheDir);
        var cache = new CatalogCache
        {
            FetchedAt = DateTime.UtcNow,
            Source = "json_api",
            Data = new CatalogApiResponse { SchemaVersion = CatalogApiService.ExpectedSchemaVersion }
        };
        var cacheFile = Path.Combine(_cacheDir, "catalog-api.json");
        File.WriteAllText(cacheFile, JsonSerializer.Serialize(cache));

        var report = PreFlightChecker.Run(_settingsPath, _cacheDir, _logDir);

        Assert.False(report.SettingsReset);
        Assert.False(report.CacheCleared);
        Assert.Empty(report.Warnings);
        Assert.True(File.Exists(_settingsPath));
        Assert.True(File.Exists(cacheFile));
    }

    [Fact]
    public void Run_CorruptedSettings_BacksUpFileAndFlagsReset()
    {
        File.WriteAllText(_settingsPath, "{ broken json !!!");

        var report = PreFlightChecker.Run(_settingsPath, _cacheDir, _logDir);

        Assert.True(report.SettingsReset);
        Assert.False(File.Exists(_settingsPath));
        Assert.True(File.Exists(_settingsPath + ".corrupted"));
        Assert.Contains(report.Warnings, w => w.Contains("Settings corrupted", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Run_CacheWithNullData_ClearsCache()
    {
        Directory.CreateDirectory(_cacheDir);
        var cacheFile = Path.Combine(_cacheDir, "catalog-api.json");
        File.WriteAllText(cacheFile, """{"FetchedAt":"2026-12-25T00:00:00Z","Source":"json_api","Data":null}""");

        var report = PreFlightChecker.Run(_settingsPath, _cacheDir, _logDir);

        Assert.True(report.CacheCleared);
        Assert.False(File.Exists(cacheFile));
        Assert.Contains(report.Warnings, w => w.Contains("null data", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Run_CacheWithSchemaMismatch_ClearsCache()
    {
        Directory.CreateDirectory(_cacheDir);
        var cacheFile = Path.Combine(_cacheDir, "catalog-api.json");
        var cache = new CatalogCache
        {
            FetchedAt = DateTime.UtcNow,
            Source = "json_api",
            Data = new CatalogApiResponse { SchemaVersion = CatalogApiService.ExpectedSchemaVersion + 99 }
        };
        File.WriteAllText(cacheFile, JsonSerializer.Serialize(cache));

        var report = PreFlightChecker.Run(_settingsPath, _cacheDir, _logDir);

        Assert.True(report.CacheCleared);
        Assert.False(File.Exists(cacheFile));
        Assert.Contains(report.Warnings, w => w.Contains("schema", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Run_UnreadableCacheJson_ClearsCache()
    {
        Directory.CreateDirectory(_cacheDir);
        var cacheFile = Path.Combine(_cacheDir, "catalog-api.json");
        File.WriteAllText(cacheFile, "not-json");

        var report = PreFlightChecker.Run(_settingsPath, _cacheDir, _logDir);

        Assert.True(report.CacheCleared);
        Assert.False(File.Exists(cacheFile));
    }
}
