param(
    [Parameter(Mandatory = $true)]
    [ValidateSet("fresh", "upgrade", "tray")]
    [string]$Scenario,

    [switch]$Reset,
    [switch]$NoBuild,
    [switch]$PrepareOnly,
    [string]$Address,
    [string]$Username,
    [string]$Password
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$envFile = Join-Path $root ".env"
if (Test-Path $envFile) {
    foreach ($line in Get-Content $envFile) {
        $trimmed = $line.Trim()
        if (-not $trimmed -or $trimmed.StartsWith("#")) { continue }

        $separator = $trimmed.IndexOf("=")
        if ($separator -le 0) { continue }

        $name = $trimmed.Substring(0, $separator).Trim()
        if ($name -notmatch '^[A-Za-z_][A-Za-z0-9_]*$') { continue }
        if ([Environment]::GetEnvironmentVariable($name)) { continue }

        $value = $trimmed.Substring($separator + 1).Trim()
        if ($value.Length -ge 2 -and
            (($value.StartsWith('"') -and $value.EndsWith('"')) -or
             ($value.StartsWith("'") -and $value.EndsWith("'")))) {
            $value = $value.Substring(1, $value.Length - 2)
        }

        [Environment]::SetEnvironmentVariable($name, $value, "Process")
    }
}

$project = Join-Path $root "XBVault.Desktop"
if (-not $PrepareOnly) {
    $process = Get-Process -Name "XBVault.Desktop" -ErrorAction SilentlyContinue
    if ($process) {
        Write-Host "XB Homebrew Vault is already running (PID $($process.Id -join ', '))." -ForegroundColor Yellow
        Write-Host "Close the app from the window or tray, then run this scenario again." -ForegroundColor Yellow
        exit 1
    }
}

$dotnet = "C:\Program Files\dotnet\dotnet.exe"
if (-not (Test-Path $dotnet)) { $dotnet = (Get-Command dotnet).Source }

if (-not $NoBuild) {
    & $dotnet build (Join-Path $project "XBVault.Desktop.csproj") -c Debug -nr:false
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
}

$output = Join-Path $project "bin\Debug\net10.0\XBVault.Desktop.dll"
if (-not (Test-Path $output)) {
    throw "Desktop build not found: $output. Run again without -NoBuild."
}

$sandbox = Join-Path $root ".sandbox\v3-$Scenario"
$appData = Join-Path $sandbox "AppData\Roaming"
$localAppData = Join-Path $sandbox "AppData\Local"
$profile = Join-Path $sandbox "profile"

if ($Reset -and (Test-Path $sandbox)) {
    Remove-Item $sandbox -Recurse -Force
}
New-Item $appData -ItemType Directory -Force | Out-Null
New-Item $localAppData -ItemType Directory -Force | Out-Null
New-Item $profile -ItemType Directory -Force | Out-Null

$resolvedUsername = if ($Username) { $Username } elseif ($env:XBVAULT_SANDBOX_XBOX_USERNAME) { $env:XBVAULT_SANDBOX_XBOX_USERNAME } else { "xbox" }

$settingsDir = Join-Path $appData "XBVault"
$settingsPath = Join-Path $settingsDir "settings.json"
New-Item $settingsDir -ItemType Directory -Force | Out-Null

if (-not (Test-Path $settingsPath)) {
    switch ($Scenario) {
        "fresh" {
            # No settings file: exercises the complete first-run setup and relay onboarding flow.
            Write-Host "Fresh sandbox: the first-run Setup Wizard will open with a clean profile." -ForegroundColor Cyan
        }
        "upgrade" {
            $resolvedAddress = if ($Address) { $Address } else { $env:XBVAULT_SANDBOX_XBOX_IP }
            if (-not $resolvedAddress) {
                throw "Upgrade scenario needs an Xbox address. Pass -Address 192.168.1.x or set XBVAULT_SANDBOX_XBOX_IP."
            }

            $resolvedPassword = if ($Password) { $Password } else { $env:XBVAULT_SANDBOX_XBOX_PASSWORD }
            if (-not $resolvedPassword) {
                throw "Upgrade scenario needs a password. Pass -Password <value> or set XBVAULT_SANDBOX_XBOX_PASSWORD. Credentials stay only in the ignored .sandbox profile."
            }

            # Legacy XOR keeps the fixture representative of a 2.x migration while remaining
            # decryptable by the current app without copying the user's real settings file.
            $salt = [byte[]](0x58, 0x42, 0x56, 0x61, 0x75, 0x6C, 0x74, 0x21)
            $bytes = [System.Text.Encoding]::UTF8.GetBytes($resolvedPassword)
            $salted = [byte[]]::new($bytes.Length + $salt.Length)
            [Array]::Copy($salt, $salted, $salt.Length)
            [Array]::Copy($bytes, 0, $salted, $salt.Length, $bytes.Length)
            for ($i = 0; $i -lt $salted.Length; $i++) { $salted[$i] = $salted[$i] -bxor $salt[$i % $salt.Length] }

            $settings = [ordered]@{
                XboxConnection = [ordered]@{
                    Address = $resolvedAddress
                    Username = $resolvedUsername
                    EncryptedPassword = [Convert]::ToBase64String($salted)
                    UseHttps = $true
                    Port = 11443
                }
                LastSelectedTab = "Browse"
                CacheExpiryHours = 24
                CheckForUpdatesOnStartup = $true
                MinLogLevel = "Info"
                UiScale = 1.0
                AutoConnect = $false
                StartDesktopInTray = $false
                UpdateCheckIntervalMinutes = 30
                IgnoredUpdatePackageFamilies = @()
                IgnoredUpdateCatalogIds = @()
                WizardCompleted = $true
                RelayOnboardingCompleted = $false
                Language = "auto"
            }
            $settings | ConvertTo-Json -Depth 8 | Set-Content $settingsPath -Encoding utf8
            Write-Host "Upgrade sandbox: simulates a configured v2.x install with v3.0 Relay onboarding pending." -ForegroundColor Cyan
        }
        "tray" {
            $resolvedAddress = if ($Address) { $Address } else { $env:XBVAULT_SANDBOX_XBOX_IP }
            $resolvedPassword = if ($Password) { $Password } else { $env:XBVAULT_SANDBOX_XBOX_PASSWORD }
            if (-not $resolvedAddress -or -not $resolvedPassword) {
                throw "Tray scenario needs -Address and -Password (or XBVAULT_SANDBOX_XBOX_IP/XBVAULT_SANDBOX_XBOX_PASSWORD) for background reconnect."
            }

            $salt = [byte[]](0x58, 0x42, 0x56, 0x61, 0x75, 0x6C, 0x74, 0x21)
            $bytes = [System.Text.Encoding]::UTF8.GetBytes($resolvedPassword)
            $salted = [byte[]]::new($bytes.Length + $salt.Length)
            [Array]::Copy($salt, $salted, $salt.Length)
            [Array]::Copy($bytes, 0, $salted, $salt.Length, $bytes.Length)
            for ($i = 0; $i -lt $salted.Length; $i++) { $salted[$i] = $salted[$i] -bxor $salt[$i % $salt.Length] }

            $settings = [ordered]@{
                XboxConnection = [ordered]@{
                    Address = $resolvedAddress
                    Username = $resolvedUsername
                    EncryptedPassword = [Convert]::ToBase64String($salted)
                    UseHttps = $true
                    Port = 11443
                }
                CheckForUpdatesOnStartup = $true
                MinLogLevel = "Info"
                UiScale = 1.0
                AutoConnect = $true
                StartDesktopInTray = $true
                UpdateCheckIntervalMinutes = 30
                IgnoredUpdatePackageFamilies = @()
                IgnoredUpdateCatalogIds = @()
                WizardCompleted = $true
                RelayOnboardingCompleted = $true
                Language = "auto"
            }
            $settings | ConvertTo-Json -Depth 8 | Set-Content $settingsPath -Encoding utf8
            Write-Host "Tray sandbox: the app will start hidden and attempt background reconnect like an OS startup." -ForegroundColor Cyan
        }
    }
}
elseif ($Scenario -eq "fresh" -and -not $Reset) {
    Write-Host "Reusing existing fresh sandbox. Pass -Reset to start from the beginning." -ForegroundColor Yellow
}

Write-Host "Sandbox: $sandbox" -ForegroundColor DarkGray
if ($PrepareOnly) {
    Write-Host "Sandbox prepared; application launch skipped." -ForegroundColor DarkGray
    exit 0
}

$env:APPDATA = $appData
$env:LOCALAPPDATA = $localAppData
$env:USERPROFILE = $profile
$env:XDG_CONFIG_HOME = Join-Path $profile ".config"
$env:XDG_DATA_HOME = Join-Path $profile ".local\share"

$args = @($output)
if ($Scenario -eq "tray") { $args += "--start-at-login" }
$args += "--console"
& $dotnet $args
exit $LASTEXITCODE
