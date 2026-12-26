[CmdletBinding()]
param(
    [string]$OutputDirectory,
    [switch]$SkipBuild
)
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$repo = [IO.Path]::GetFullPath((Join-Path $root '..\..'))
if (-not $OutputDirectory) { $OutputDirectory = Join-Path $repo 'artifacts\rust-comparison' }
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
$target = if ($env:CARGO_TARGET_DIR) { $env:CARGO_TARGET_DIR } else { Join-Path $root 'target' }
$release = Join-Path $target 'release'
Push-Location $root
try {
    if (-not $SkipBuild) {
        & cargo.exe test --release --locked -p letter-core
        if ($LASTEXITCODE -ne 0) { throw 'Core tests failed' }
        & cargo.exe build --release --locked --workspace
        if ($LASTEXITCODE -ne 0) { throw 'Build failed' }
    }
    foreach ($ui in 'Qt','Slint') {
        $directory = Join-Path $OutputDirectory $ui
        [void](New-Item -ItemType Directory -Force -Path $directory)
        $binary = Join-Path $directory "Letter-$ui.exe"
        Copy-Item -LiteralPath "$release\letter-$($ui.ToLowerInvariant()).exe" -Destination $binary -Force
        $assets = Join-Path $directory 'assets'
        [void](New-Item -ItemType Directory -Force -Path $assets)
        foreach ($item in (Get-ChildItem -LiteralPath "$root\assets" | Where-Object Extension -NotIn '.rc','.ico')) {
            Copy-Item -LiteralPath $item.FullName -Destination $assets -Recurse -Force
        }
        if ($ui -eq 'Qt') {
            & windeployqt.exe --release --qmldir "$root\qt-ui" --no-translations --no-opengl-sw --no-system-d3d-compiler --no-system-dxc-compiler --no-compiler-runtime --skip-plugin-types 'qmltooling,tls,networkinformation,generic,iconengines' --exclude-plugins 'qgif,qico' --verbose 0 $binary
            if ($LASTEXITCODE -ne 0) { throw 'Qt deployment failed' }
            Set-Content -LiteralPath "$directory\qt.conf" -Encoding ascii -Value @('[Paths]','Prefix=.','Plugins=.','QmlImports=qml')
        }
        if (Test-Path -LiteralPath "$root\notices\$ui") {
            [void](New-Item -ItemType Directory -Force -Path "$directory\notices")
            Get-ChildItem -LiteralPath "$root\notices\$ui" -File | ForEach-Object {
                Copy-Item -LiteralPath $_.FullName -Destination "$directory\notices" -Force
            }
        }
        $total = (Get-ChildItem -LiteralPath $directory -Recurse -File | Measure-Object Length -Sum).Sum
        Write-Output ("{0}    {1:N2} MiB" -f $binary, ($total / 1MB))
    }
} finally { Pop-Location }
