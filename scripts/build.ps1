param([string] $OutputDirectory = 'build', [string] $Notes = '', [switch] $PrepareOnly)
. (Join-Path $PSScriptRoot 'common.ps1')
. (Join-Path $PSScriptRoot 'release.ps1')
if ([IO.Path]::IsPathRooted($OutputDirectory)) { $install = [IO.Path]::GetFullPath($OutputDirectory) }
else { $install = [IO.Path]::GetFullPath((Join-Path $root $OutputDirectory)) }
$release = Join-Path $root 'artifacts\release'
if ($release -eq $install.TrimEnd('\') -and !$PrepareOnly) { throw 'Choose an install folder separate from artifacts\release.' }
if (Get-Process -Name Letter -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq (Join-Path $release 'Letter.exe') }) {
    throw 'Close the staged copy of Letter before publishing.'
}
$version = (Get-Content -Raw -LiteralPath 'package.json' | ConvertFrom-Json).version
if ($version -notmatch '^\d+\.\d+\.\d+$') { throw 'Letter releases use major.minor.patch version numbers.' }
$key = Open-LetterSigningKey
try { $publicKey = [Convert]::ToBase64String($key.Export([System.Security.Cryptography.CngKeyBlobFormat]::EccPublicBlob)) }
finally { $key.Dispose() }
& npm.cmd run build
Assert-LetterExit 'frontend build'
& $dotnet publish desktop\Letter.csproj -c Release -r win-x64 --self-contained true -o $release "-p:Version=$version" "-p:LetterUpdateKey=$publicKey" -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=None
Assert-LetterExit 'desktop publish'
$assets = Get-Content -Raw -LiteralPath 'desktop\obj\project.assets.json' | ConvertFrom-Json
$runtime = $assets.libraries.PSObject.Properties.Name | Where-Object { $_ -like 'Microsoft.NETCore.App.Runtime.win-x64/*' } | Select-Object -First 1
if ($runtime) { $rtVersion = $runtime.Split('/')[1] } else { $rtVersion = ($assets.project.frameworks.PSObject.Properties.Value.downloadDependencies | Where-Object { $_.name -eq 'Microsoft.NETCore.App.Runtime.win-x64' }).version.TrimStart('[').Split(',')[0] }
& node scripts\notices.mjs $release $rtVersion
Assert-LetterExit 'collect license notices'
Get-Item -LiteralPath (Join-Path $release 'Letter.exe') | Select-Object FullName,Length,LastWriteTime
if ($PrepareOnly) { New-LetterPackage $release (Join-Path $release 'Letter.update') $Notes -PublicAssets }
else { Publish-LetterBuild $release $install $Notes }
