param(
    [string]$Address,
    [string]$Username,
    [string]$Password,
    [switch]$Reset,
    [switch]$NoBuild
)

& (Join-Path $PSScriptRoot "run-sandbox.ps1") `
    -Scenario upgrade `
    -Address $Address `
    -Username $Username `
    -Password $Password `
    -Reset:$Reset `
    -NoBuild:$NoBuild
exit $LASTEXITCODE
