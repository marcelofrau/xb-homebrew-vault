# Localization Guide

XB Homebrew Vault uses flat JSON catalogs with automatic discovery, so adding a new language requires **no C# code changes**.

## Built-in Languages

All `*.json` files placed in `XBVault/Localization/` are embedded automatically via `<EmbeddedResource Include="Localization\*.json" />` in `XBVault.csproj` and appear in **Settings → Language**.

Currently included:
- `en.json` — English (base / fallback language)
- `pt-BR.json` — Português (Brasil)
- `es.json` — Español

## How to Add a New Language (Contributing)

1. Copy `en.json` to `<bcp47-code>.json` inside `XBVault/Localization/` (for example, `fr.json`, `de.json`, `ja.json`, or `it.json`).
2. Update the `_meta` header at the top of the file:
   ```json
   {
     "_meta": {
       "code": "fr",
       "name": "French",
       "nativeName": "Français"
     },
     ...
   }
   ```
3. Translate the string values while keeping all keys and format placeholders (`{0}`, `{1}`, etc.) unchanged.
   - Any missing or empty key automatically falls back to `en.json`.
   - Keep brand/technical terms intact (`XB Homebrew Vault`, `Xbox`, `Dev Mode`, `SFTP`, `HTTPS`, `UWP`, etc.).
4. Run the test suite to verify JSON validity, key completeness, and placeholder parity:
   ```bash
   dotnet test tests/XBVault.Tests/XBVault.Tests.csproj -c Release
   ```

## Testing or Adding a Custom Language Without Rebuilding

You can drop any `<code >.json` catalog directly into:
- **Windows:** `%APPDATA%\XBVault\languages\`
- **Linux/macOS:** `~/.config/XBVault/languages/`

Restart the app (or reload catalogs) and the language will appear in **Settings → Language**. If the `code` matches an existing built-in language, entries in the external file override the built-in ones.

## Using Translations in Code & XAML

- **AXAML:** Add `xmlns:loc="using:XBVault.Localization"` and bind with `{loc:Tr Some.Key}`. All bindings update live when the user changes language in Settings.
- **C#:** Use `Loc.T("Some.Key")` or `Loc.F("Some.FormatKey", arg0, arg1)`. For cached/computed strings in ViewModels, subscribe to `LocalizationService.Instance.LanguageChanged`.
