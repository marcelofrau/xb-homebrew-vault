---
layout: default
title: Package Identity Changes & Migration
description: Why Xbox UWP apps sometimes must change package identity (mouse/input allowlist workarounds), what that breaks for XBVault, and how aliases + guided migration keep updates working.
---

# Package Identity Changes & Migration

Xbox Dev Mode forces some homebrew apps to change their **package identity** between
releases (for example to opt into mouse input via the Microsoft Edge identity
spoof). Windows treats the new build as a different app: it does not update the
old package in place, `LocalState` is keyed by Package Family Name (PFN), and
XBVault's heuristics stop matching the installed package to its catalog entry.

This document records the platform constraint, the current XBVault gaps, and the
proposed **catalog identity alias + migration update** design so the same app can
change name/identity without losing detection, updates, or user data.

---

## 1. Why identity changes happen on Xbox

### 1.1 The mouse allowlist

Microsoft's position on hardware mouse for UWP on Xbox is unchanged: mouse support
is enabled **per title** by publisher opt-in; sideloaded Dev Mode packages cannot
enable it through an API.

Tiramisu (`xanstomper/Tiramisu`, `XBOX-MOUSE.md`) documents and ships an
experimental workaround: the shell allowlist appears to be keyed on package
identity, so the package is built with the Microsoft Edge identity and a
self-signed certificate whose subject matches Microsoft's publisher string:

| Field | Value |
|-------|-------|
| `Identity Name` | `Microsoft.MicrosoftEdge` |
| `Identity Publisher` | `CN=Microsoft Corporation, O=Microsoft Corporation, L=Redmond, S=Washington, C=US` |
| Resulting `PublisherId` | `8wekyb3d8bbwe` |
| Resulting PFN | `Microsoft.MicrosoftEdge_8wekyb3d8bbwe` |

On a tested Series S the spoofed package received physical mouse input while the
normal identity did not. The premise is **unverified by Microsoft docs** — the
allowlist may be validated server-side, by exact PFN, by publisher hash, or only
by `Identity Name` prefix. That must be tested on a console before the
ScummVM / DOSBox builds adopt an identity.

### 1.2 What changes when the identity changes

Package identity in Windows is:

```text
Package Full Name = <Name>_<Version>_<Arch>_<ResourceId>_<PublisherId>
Package Family Name (PFN) = <Name>_<PublisherId>
PublisherId = hash of the manifest Publisher string
```

Changing either `Identity Name` or `Identity Publisher` produces a new PFN. That
has direct consequences:

| Surface | Keyed by | Effect of identity change |
|---------|----------|---------------------------|
| Installed package registry | Full Name | Old and new are **different apps**; no in-place update |
| App data (`LocalState`, `Settings`) | PFN (Device Portal path uses Full Name) | New app starts with **empty data**; old data stays under the old PFN until uninstalled (uninstall wipes it) |
| Launch / activation | PFN + PackageRelativeId | Old tile/launch entry still points at old identity until uninstalled |
| XBVault catalog matching | `Name`, `DisplayName`, PFN, heuristics | Installed package no longer matches its catalog item |
| Two spoofed apps | PFN | Same spoof identity on two apps (e.g. ScummVM + DOSBox) **cannot coexist**; one overwrites/collides with the other and with a real Edge package |
| X-Files / Device Portal `LocalAppData` | Full Name | Migration must use the old **Full Name** for the old folder and the new Full Name for the new folder |

### 1.3 Two identity-change shapes

1. **Name change, distinct PFN** — e.g. `ScummVMLauncher_<hash>_...` →
   `Microsoft.MicrosoftEdge.ScummVM_8wekyb3d8bbwe_...`. Old and new packages can
   temporarily coexist; this is the safe migration shape.
2. **Same PFN, different content** — e.g. two apps both using
   `Microsoft.MicrosoftEdge` + Microsoft publisher, or a direct rename inside the
   same identity. They conflict: the second package is either treated as an update
   of the first (higher version) or rejected (`0x80073CF3`). Only a **swap**
   (uninstall old → install new) is possible, and only one app can hold that PFN
   at a time.

The design below must handle both shapes.

---

## 2. Current XBVault behavior and gaps

### 2.1 Matching pipeline

`VersionCheckerService.FindCatalogMatch` resolves an installed package in this
order:

1. `FindOverrideMatch` → `PackageOverrideService` (shipped + remote
   `package-overrides.json`, keyed by PFN or package Name) and
   `LocalOverrideService` (`%APPDATA%/XBVault/local-overrides.json`, keyed by
   Name).
2. Heuristic matching (`IsPackageMatch` / `IsPackageMatchBasic`): exact
   `Name` / `DisplayName` / PFN, normalized substrings, AppId/Id word-contains,
   download URL tokens.

**Gap:** there is no notion of a package having *multiple historical identities*.
An override maps exactly one PFN/Name to one `catalogId`. Once ScummVM switches
Name, the old override does not cover the new identity (or vice versa) unless a
new entry is added, and there is no marker that the two identities are the same
app whose update requires migration rather than an in-place install.

### 2.2 Install / clean-install flow

- `PackageInstallService` overlap check (`PackageInstallService.cs:305-318`)
  uses `VersionCheckerService.IsPackageMatchBasic(item, p)` and compares
  `installedPfn` against `item.AppId ?? item.Id` — not the real catalog PFN.
  Same-PFN means "in-place update, no conflict" and installs over the existing
  package.
- `CustomInstallViewModel` clean install (`CustomInstallViewModel.cs:596-613`)
  uninstalls any installed package whose `Name` equals the new package identity
  `Name`.
- Since v2.0.5, reinstalling **over the same package** preserves `LocalState`.
  That protection does not apply when the identity changes.

**Gaps:**

- Two different catalog apps claiming the same spoof identity are treated as an
  in-place update, silently replacing each other.
- Installing a new identity never offers to bring `LocalState` from the old
  identity; uninstalling the old package discards it.
- Clean install matches only by `Name`; it cannot see an old identity of the same
  catalog app.

### 2.3 Alerts / cache

`InstalledViewModel` stores "ignore update alerts" keyed by `PackageFamilyName`
and `VersionCheckerService` caches suppression by catalog name + versions.
Changing PFN resets those decisions; also `ResolveInstalledPackages` keeps the
highest version per catalog item, which is useful when old + new coexist, but
nothing surfaces that both are installed.

### 2.4 Data access

`PortalAppFilesService` already exposes the Device Portal filesystem API for
`LocalAppData` per package Full Name (see
[Portal Filesystem API](portal-filesystem-api)), including recursive listing,
download, folder creation and upload. That is the transport for state backup and
restore. Known caveats apply: uploads do not create folders, and
rename/upload immediately after folder creation can fail (retry).

---

## 3. Proposed design: identity aliases + migration updates

### 3.1 Catalog identity aliases

Introduce an explicit **identity alias list** owned by the catalog/overrides
data, not by heuristics.

Add to `package-overrides.json` (and `local-overrides.json`):

```json
{
  "packageIdentityAliases": [
    {
      "catalogId": "scummvm",
      "packageName": "ScummVMLauncher",
      "packageFamilyName": "ScummVMLauncher_<oldPublisherId>",
      "current": false
    },
    {
      "catalogId": "scummvm",
      "packageName": "Microsoft.MicrosoftEdge.ScummVM",
      "packageFamilyName": "Microsoft.MicrosoftEdge.ScummVM_8wekyb3d8bbwe",
      "current": true
    }
  ]
}
```

Semantics:

- Each entry maps a package `Name` and/or PFN to a catalog `Id`.
- `current: true` marks the identity that the current catalog artifact ships
  (optional; when absent, compare the downloaded manifest against the installed
  package).
- Aliases are the **highest-confidence match**, immediately after an exact match
  on the catalog `Name`, and before heuristics.
- An alias may only belong to one catalog item. Duplicate ownership is a data
  error: XBVault must reject the entry and log a warning rather than guess.
- Alias matching should require a non-Store origin (Developer/Sideload) so an
  alias for `Microsoft.MicrosoftEdge_8wekyb3d8bbwe` never permanently claims a
  real Edge package if one is ever registered.
- `LocalOverrideService` gains the same alias capability for custom/unknown
  packages, while staying backward compatible with the existing
  `{ "packageName": "...", "catalogId": "..." }` entries (interpreted as an alias
  entry).
- Keep `catalogId` as the stable key for update suppression, badges, backups and
  logs — never key portable state on PFN/Name again.

`CatalogItem` gains optional current-identity expectation:

```json
{
  "id": "scummvm",
  "packageIdentity": {
    "name": "Microsoft.MicrosoftEdge.ScummVM",
    "publisher": "CN=Microsoft Corporation, O=Microsoft Corporation, L=Redmond, S=Washington, C=US"
  }
}
```

This can be derived from the downloaded MSIX manifest (`AppxManifest.xml`
`Identity Name` / `Publisher`; `XboxResponseParser.ParseMsixPackageName` already
parses the name). Comparing `Name` + `Publisher` is enough to detect an identity
change **before** installing; the resulting PFN can be read back from the console
after install.

### 3.2 Matching flow

```mermaid
flowchart TD
    P[Installed package from Xbox] --> A{Alias match by PFN or Name?}
    A -- yes, unique --> M[Catalog item + alias metadata]
    A -- yes, ambiguous --> X[Reject alias, log warning, fall through]
    A -- no --> O{Shipped / local override match?}
    O -- yes --> M
    O -- no --> H{Heuristic match}
    H -- exact / prefix / heuristic --> M
    H -- none --> U[Unknown package]
    M --> C{Installed identity equals catalog current identity?}
    C -- yes --> N[Normal update check]
    C -- no --> G[Legacy identity: offer migration update]
```

### 3.3 Migration update flow

When the installed package matches a catalog item through an **alias** (or its
identity differs from the catalog's current expected identity) and the catalog
version is newer, XBVault offers **Update & migrate** instead of a normal
update.

```mermaid
sequenceDiagram
    actor User
    participant V as XBVault
    participant X as Xbox (WDP)
    participant F as PortalAppFilesService

    User->>V: Update (migrate data)
    V->>V: Resolve old package + new artifact
    V->>X: Download MSIX, read manifest identity
    alt New PFN differs (safe shape)
        V->>F: Recursive pull LocalAppData\<old FullName>\LocalState to backup zip
        V->>X: Install new MSIX (coexists with old)
        X-->>V: New FullName registered
        alt New identity differs only by Name/Publisher, preferred
            V->>F: Create folders and upload backup into LocalAppData\<new FullName>\LocalState
        end
        V->>X: Uninstall old package (old FullName)
        V-->>User: Done. Backup kept until next successful launch/cleanup
    else Same PFN (conflict / swap shape)
        V->>User: Block: same identity as "<other app>" (or Edge). Choose swap
        User->>V: Confirm swap (uninstall old first)
        V->>F: Backup old LocalState
        V->>X: Uninstall old package
        V->>X: Install new MSIX
        V->>F: Restore LocalState into new package
    end
```

Safety rules (non-negotiable):

1. **Never uninstall the old package before the new one is installed**, except in
   the explicit same-PFN swap case, which must be confirmed by the user in full
   text explaining the old app and old data location.
2. **Backup before any uninstall.** Store the zip under
   `%APPDATA%/XBVault/backups/<catalogId>/<oldFullName>-<timestamp>.zip` (or the
   existing backup location if the backup feature lands first — see
   [Background & Automation](ideas/background-and-automation)), and keep the last
   backup until the new install is verified.
3. **State restore is a generic copy of `LocalState`**; app-specific layout
   differences (for example ScummVM's `scummvm.ini` / `system/` vs DOSBox config)
   are the app's responsibility. Offer "copy existing data" (default on) vs
   "start clean".
4. If upload fails midway, the new package is left installed and the backup path
   is shown; never silently discard the backup.
5. If the old and new packages coexist temporarily, the UI must show both as
   matched to the same catalog item until the old one is removed, and offer
   "finish migration" / "remove old version" actions.

### 3.4 Same-PFN collision guard

Before installing any MSIX, compare the downloaded manifest identity
(`Name` + `Publisher`) with every installed package:

- If an installed package has the **same identity** and resolves to a
  **different catalog item** → block with a clear error: two apps cannot share
  one package identity on Xbox; suggest uninstalling the other app or using a
  distinct identity (e.g. `Microsoft.MicrosoftEdge.ScummVM` vs
  `Microsoft.MicrosoftEdge.DOSBox`).
- If the installed package is the same catalog item → normal in-place update.
- If the installed package matches an alias of the same catalog item → migration
  update flow (§3.3).
- Fix the overlap check in `PackageInstallService` to compare against the
  **actual manifest identity of the new package**, replacing the
  `item.AppId ?? item.Id` comparison.

For catalog maintainers: prefer distinct spoofed identity names per app when the
allowlist permits it. If the shell requires the exact PFN
`Microsoft.MicrosoftEdge_8wekyb3d8bbwe`, ScummVM and DOSBox cannot coexist;
XBVault must surface that as a first-class swap flow rather than an install
failure.

### 3.5 UI behavior

- **Installed tab**: badge `Legacy identity` when matched via alias (show the
  package identity underneath). Update button label becomes
  `Update & migrate data` when the catalog identity differs.
- **Browse tab**: same badge/action on the item detail; confirm dialog states:
  old identity → new identity, backup location, that the old package will be
  removed, and that the new package starts with copied data.
- **Ignore update alerts**: key by `catalogId` (or alias group), not by PFN, so
  re-aliasing does not revive or lose the preference.
- **Unknown package**: allow the user to assign it to a catalog item, creating a
  local alias instead of a single-name override.

### 3.6 Release/catalog contract for ScummVM and DOSBox

Each identity change in a homebrew release must be paired with:

1. The catalog item keeps the same `id` (stable across identity changes).
2. A new `packageIdentityAliases` entry is added in `package-overrides.json`
   (or the catalog API once supported) with the new `packageName` /
   `packageFamilyName`, keeping every old identity as an alias.
3. A single `current: true` entry for the shipping identity, or
   `CatalogItem.packageIdentity` updated.
4. Never reuse a PFN that belongs to another catalog app or to a real store app.
5. Document the identity change in the release notes so users understand why a
   reinstall/migration is offered and where their old data went.

---

## 4. Implementation plan

| Phase | Scope | Files |
|-------|-------|-------|
| 1 | Alias model, JSON parsing, matching priority, ambiguity rejection, backward-compatible local overrides | `PackageOverrideService.cs`, `LocalOverrideService.cs`, `VersionCheckerService.cs`, `package-overrides.json`, tests |
| 2 | Current-identity comparison + collision guard + fix overlap check to use artifact manifest | `PackageInstallService.cs`, `XboxResponseParser.cs`, new identity helper, tests |
| 3 | Migration orchestrator (backup → install → restore → uninstall old) wired to portal filesystem service, swap mode, backup retention | `PackageInstallService.cs`, `PortalAppFilesService.cs`, `InstalledViewModel.cs`, `BrowseViewModel.cs`, `CustomInstallViewModel.cs`, desktop + mobile views |
| 4 | Key suppression/ignore-alerts/backups by `catalogId`, UI badges/labels/confirm copy | `InstalledViewModel.cs`, `UpdateVersionCache.cs`, views |
| 5 | Publish aliases for ScummVM/DOSBox once the console allowlist test decides exact identity vs suffixed identity | `package-overrides.json`, catalog data |

### Unit/integration tests to add

- Alias match by Name and by PFN; alias beats heuristics; exact catalog name
  beats alias.
- Duplicate alias ownership rejected; alias never matches a Store-origin package.
- Migration detected only when catalog identity differs and catalog version is
  newer.
- Same-PFN different-catalog-item install blocked; same-item in-place allowed.
- Local override backward compatibility (legacy name entries still resolve).
- Backup/restore orchestration with a fake portal filesystem service, including
  partial upload failure leaving backup intact.
- Manual console test matrix:
  1. Install identity A, verify match + update detection.
  2. Publish identity B alias via overrides, verify "Update & migrate" offered.
  3. Run migration, verify new package installed, `LocalState` contents present
     in new package, old package removed, backup kept.
  4. Attempt to install app C with identity equal to B, verify blocked with
     collision message.
  5. Exact-PFN scenario: swap flow backup/restore across uninstall+install.

---

## 5. Risks and open questions

- **Unverified premise**: the mouse allowlist behavior is not documented by
  Microsoft. Test on the console first; the entire spoof identity choice (exact
  Edge PFN vs suffixed name) depends on that result.
- **Real Edge collision**: `Microsoft.MicrosoftEdge_8wekyb3d8bbwe` is Edge's real
  PFN. If a build ever has Edge registered, install/migration fails with
  `0x80073CF3`. Prefer a suffixed `Identity Name` if the allowlist accepts it.
- **LocalState size**: ScummVM/DOSBox user data can be large; backup/restore over
  the portal API is slow and can hit the known rename/upload quirks. Add progress,
  retries, and the clean-start option.
- **PublisherId derivation**: XBVault should compare `Name` + `Publisher` tuples
  from manifests to detect identity changes without reimplementing the Windows
  publisher hash; read the actual PFN from the console after install.
- **Data loss**: any path that uninstalls before backup is a regression. Clean
  install must never silently uninstall a package whose identity is an alias of
  the same catalog item — it must go through migration.
