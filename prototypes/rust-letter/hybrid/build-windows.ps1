[CmdletBinding()]
param([string]$OutputDirectory,[switch]$SkipBuild)
$ErrorActionPreference = 'Stop'
$here = $PSScriptRoot
$shared = Split-Path -Parent $here
$repo = [IO.Path]::GetFullPath((Join-Path $shared '..\..'))
if (-not $OutputDirectory) { $OutputDirectory = Join-Path $repo 'artifacts\rust-hybrid' }
$tools = Join-Path $repo '.tools\rust-letter'
if (Test-Path -LiteralPath "$tools\rust\bin\cargo.exe") {
    $env:PATH = "$tools\rust\bin;$env:PATH"
    $env:CARGO_HOME = Join-Path $tools 'cargo-cache'
    $env:CARGO_TARGET_DIR = Join-Path $tools 'target'
}
if (Test-Path -LiteralPath "$tools\Qt\bin\qmake.exe") {
    $env:PATH = "$tools\Qt\bin;$env:PATH"
    $env:QMAKE = "$tools\Qt\bin\qmake.exe"
}
$target = if ($env:CARGO_TARGET_DIR) { $env:CARGO_TARGET_DIR } else { Join-Path $here 'target' }
# The Slint compiler bakes the override into the executable when it is
# present during a build. Allow runtime DPI changes on every desktop.
$scaleOverride = $env:SLINT_SCALE_FACTOR
Push-Location $here
try {
    if (-not $SkipBuild) {
        $env:SLINT_SCALE_FACTOR = $null
        & cargo.exe test --locked --release
        if ($LASTEXITCODE) { throw 'Tests failed' }
        & cargo.exe build --locked --release
        if ($LASTEXITCODE) { throw 'Build failed' }
    }
    $directory = Join-Path $OutputDirectory 'Hybrid'
    $binary = Join-Path $directory 'Letter-Hybrid.exe'
    foreach ($subfolder in 'assets','notices') {
        [void](New-Item -ItemType Directory -Force -Path (Join-Path $directory $subfolder))
    }
    Copy-Item -LiteralPath "$target\release\letter-hybrid.exe" -Destination $binary -Force
    Get-ChildItem -LiteralPath "$shared\assets" | Where-Object Extension -NotIn '.rc','.ico' | ForEach-Object {
        Copy-Item -LiteralPath $_.FullName -Destination "$directory\assets" -Recurse -Force
    }
    foreach ($toolkit in 'Slint','Qt') {
        Get-ChildItem -LiteralPath "$shared\notices\$toolkit" -File | Where-Object Name -NE 'Readme.txt' | ForEach-Object {
            Copy-Item -LiteralPath $_.FullName -Destination "$directory\notices" -Force
        }
    }
    Set-Content -LiteralPath "$directory\notices\Readme.txt" -Encoding ascii -Value @(
        'Letter Hybrid. Local evaluation build. Made with Slint 1.19.1. https://slint.dev/'
        'Qt 6.12.1 is dynamically linked. https://download.qt.io/archive/qt/6.12/6.12.1/'
        'See the accompanying licenses and the license files in assets.'
    )
    & windeployqt.exe --release --no-translations --no-opengl-sw --no-system-d3d-compiler --no-system-dxc-compiler --no-compiler-runtime --skip-plugin-types 'qmltooling,tls,networkinformation,generic,iconengines' --no-quick-import --exclude-plugins 'qgif,qico,qsvg' --include-plugins 'qoffscreen,qjpeg' --verbose 0 $binary
    if ($LASTEXITCODE) { throw 'QtGui deployment failed' }
    Set-Content -LiteralPath "$directory\qt.conf" -Encoding ascii -Value @('[Paths]','Prefix=.','Plugins=.')
    $total = (Get-ChildItem -LiteralPath $directory -Recurse -File | Measure-Object Length -Sum).Sum
    Write-Output ("{0}   {1:N2} MiB" -f $binary, ($total / 1MB))
} finally {
    $env:SLINT_SCALE_FACTOR = $scaleOverride
    Pop-Location
}
