$ErrorActionPreference = 'Stop'
$root = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..')).Path
Set-Location -LiteralPath $root
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_NOLOGO = '1'
$local = Join-Path $root '.tools\dotnet\dotnet.exe'
if (Test-Path -LiteralPath $local) {
    $dotnet = $local
    $env:DOTNET_ROOT = Split-Path $local
    $env:DOTNET_CLI_HOME = Join-Path $root '.tools'
    $env:NUGET_PACKAGES = Join-Path $root '.tools\nuget'
} else {
    $dotnet = (Get-Command 'dotnet.exe').Source
}
function Assert-LetterExit([string] $step) {
    if ($LASTEXITCODE -ne 0) { throw "Failed to run $step ($LASTEXITCODE)" }
}
if (-not (Test-Path -LiteralPath 'node_modules\.bin\vite.cmd')) {
    & npm.cmd ci --no-fund
    Assert-LetterExit 'npm ci'
}
$version = (Get-Content -LiteralPath 'package.json' -Raw | ConvertFrom-Json).version
& $dotnet publish pictures\Letter.Images.csproj -c Release -o artifacts\image-worker "-p:Version=$version" -v:q
Assert-LetterExit 'publish the standalone ExpressVPN image downloader'
