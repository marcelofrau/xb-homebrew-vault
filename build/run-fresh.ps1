param(
    [switch]$Reset,
    [switch]$NoBuild
)

& (Join-Path $PSScriptRoot "run-sandbox.ps1") -Scenario fresh -Reset:$Reset -NoBuild:$NoBuild
exit $LASTEXITCODE
