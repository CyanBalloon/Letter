[CmdletBinding()]
param(
    [string]$Package,
    [string]$ImageWorker,
    [string]$Runtime,
    [string]$OutputDirectory,
    [switch]$Offline,
    [switch]$Preview,
    [switch]$ReuseMsi
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$here = $PSScriptRoot
$repo = Split-Path -Parent $here
$cache = Join-Path $repo 'artifacts\setup'
$dotnet = Join-Path $repo '.tools\dotnet\dotnet.exe'
if (!(Test-Path -LiteralPath $dotnet)) { $dotnet = (Get-Command dotnet.exe).Source }
$env:DOTNET_ROOT = Split-Path -Parent $dotnet
$env:DOTNET_CLI_HOME = Join-Path $repo '.tools'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_NOLOGO = '1'
$env:NUGET_PACKAGES = Join-Path $repo '.tools\nuget'
$env:PATH = "$env:DOTNET_ROOT;$env:PATH"
if (!$OutputDirectory) { $OutputDirectory = $cache }
$out = [IO.Path]::GetFullPath($OutputDirectory)
foreach ($dir in @($cache,$out)) { [IO.Directory]::CreateDirectory($dir) | Out-Null }
$wixFolder = Join-Path $repo '.tools\letter-wix'
$wix = Join-Path $wixFolder 'wix.exe'
$project = [xml](Get-Content -LiteralPath "$repo\app\mail\Letter.Mail.csproj" -Raw)
$version = $project.Project.PropertyGroup.Version
$key = $project.Project.PropertyGroup.LetterUpdateKey.'#text'
$notice = Get-Content -LiteralPath "$repo\updates\Letter-Windows-x64.latest.json" -Raw | ConvertFrom-Json
$raw = [Convert]::FromBase64String($notice.data)
$publicKey = [Security.Cryptography.CngKey]::Import([Convert]::FromBase64String($key),[Security.Cryptography.CngKeyBlobFormat]::EccPublicBlob)
$verifier = [Security.Cryptography.ECDsaCng]::new($publicKey)
try {
    if (!$verifier.VerifyData($raw,[Convert]::FromBase64String($notice.signature),[Security.Cryptography.HashAlgorithmName]::SHA256)) {
        throw 'The Letter release notice has an invalid signature.'
    }
} finally { $verifier.Dispose(); $publicKey.Dispose() }
$release = [Text.Encoding]::UTF8.GetString($raw) | ConvertFrom-Json
if ($release.product -cne 'Letter.Windows.x64.v1' -or $version -cne $release.version -or $version -notmatch '^\d+\.\d+\.\d+$') {
    throw 'The signed release and app version must match.'
}
if (!$Package) { $Package = Join-Path $cache 'Letter-Windows-x64.update' }
if (!$ImageWorker) {
    $ImageWorker = Join-Path $repo 'artifacts\windows\image-worker\Letter.Images.exe'
    if (!(Test-Path -LiteralPath $ImageWorker)) { $ImageWorker = Join-Path $repo 'artifacts\image-worker\Letter.Images.exe' }
}
$pin = [regex]::Match([IO.File]::ReadAllText("$repo\app\mail\PrivateImages.cs"),'const string Expected = "([A-F0-9]{64})"').Groups[1].Value
if (!$pin -or !(Test-Path -LiteralPath $ImageWorker -PathType Leaf) -or (Get-FileHash -LiteralPath $ImageWorker).Hash -ne $pin) {
    throw 'Supply -ImageWorker with the verified Letter.Images.exe from app\build-windows.ps1 -WithImageWorker.'
}
$ImageWorker = (Get-Item -LiteralPath $ImageWorker).FullName
$runtimeName = 'dotnet-runtime-10.0.16-win-x64.exe'
$runtimeHash = 'dd733763df4cbcf638d7ab5abc36f401823b0e7d00d29eebaab2317955b3e1c80eec85cf8cad40924212c104908dfaaa2b7c714615985180aaca6d6c791d7890'
if (!$Runtime) { $Runtime = Join-Path $cache $runtimeName }
if (!$Offline) {
    if (!(Test-Path -LiteralPath $Package)) {
        Invoke-WebRequest "https://github.com/CyanBalloon/Letter/releases/download/v$version/Letter-Windows-x64.update" -OutFile $Package -TimeoutSec 180
    }
    if (!(Test-Path -LiteralPath $Runtime)) {
        Invoke-WebRequest "https://builds.dotnet.microsoft.com/dotnet/Runtime/10.0.16/$runtimeName" -OutFile $Runtime -TimeoutSec 180
    }
    if (!(Test-Path -LiteralPath $wix)) {
        & $dotnet tool install wix --version 5.0.2 --tool-path $wixFolder --configfile "$repo\NuGet.Config"
        if ($LASTEXITCODE) { throw 'WiX setup failed.' }
    }
}
if ((Get-FileHash -LiteralPath $Runtime -Algorithm SHA512).Hash -ne $runtimeHash) { throw 'The .NET runtime checksum does not match.' }
$signature = Get-AuthenticodeSignature -LiteralPath $Runtime
if ($signature.Status -ne 'Valid' -or $signature.SignerCertificate.Subject -notmatch 'O=Microsoft Corporation(,|$)') { throw 'The .NET installer must have a valid Microsoft signature.' }
$Runtime = (Get-Item -LiteralPath $Runtime).FullName
$work = Join-Path $cache ('build-' + [guid]::NewGuid().ToString('N'))
$payload = Join-Path $work 'app'
[void][IO.Directory]::CreateDirectory($work)
function Get-ReleasePart($zip, [string]$name, [int]$max) {
    $entry = $zip.GetEntry($name)
    if (!$entry -or $entry.Length -lt 1 -or $entry.Length -gt $max) { throw "Unexpected release part $name" }
    $buffer = [byte[]]::new($entry.Length)
    $stream = $entry.Open()
    try {
        $stream.ReadExactly($buffer,0,$buffer.Length)
        if ($stream.ReadByte() -ne -1) { throw 'Unexpected trailing bytes' }
        return ,$buffer
    } finally { $stream.Dispose() }
}
$outer = [IO.Compression.ZipFile]::OpenRead((Get-Item -LiteralPath $Package).FullName)
try {
    $included = [Text.Encoding]::UTF8.GetString((Get-ReleasePart $outer 'Letter-Windows-x64.latest.json' 16384)) | ConvertFrom-Json
    if ($outer.Entries.Count -ne 2 -or $included.data -cne $notice.data -or $included.signature -cne $notice.signature) { throw 'Get the .update package matching the signed release in this checkout.' }
    $bytes = Get-ReleasePart $outer 'payload.zip' 160MB
} finally { $outer.Dispose() }
if ([Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($bytes)) -ne $release.sha256) { throw 'Invalid Letter package digest.' }
$zip = [IO.Compression.ZipArchive]::new([IO.MemoryStream]::new($bytes,$false),[IO.Compression.ZipArchiveMode]::Read)
$files = @{}
[long]$size = 0
try {
    if ($zip.Entries.Count -gt 1200) { throw 'Too many files.' }
    foreach ($item in $zip.Entries) {
        $name = $item.FullName
        $size += $item.Length
        if ($size -gt 320MB -or $files.ContainsKey($name) -or $name.Length -gt 210 -or $name -match '(^|/)[. ]|[. ](/|$)|//|/$|[^a-zA-Z0-9_.+ /()-]' -or
            $name -notmatch '^(Letter\.exe|nethost\.dll|qt\.conf|Qt6(Core|Gui)\.dll|(platforms|imageformats|mail|assets|notices)/.+\.(dll|svg|ttf|md|txt|json))$' -or $name -match '(?:^|/)(?:Letter\.Tests|Hybrid\.Tests)') { throw "Unexpected archive member $name" }
        $files[$name] = $item.Length
    }
    foreach ($name in 'Letter.exe','mail/Letter.Mail.dll','mail/Letter.Mail.runtimeconfig.json','platforms/qwindows.dll','qt.conf','Qt6Core.dll','Qt6Gui.dll','nethost.dll') {
        if (!$files.ContainsKey($name)) { throw "Missing $name." }
    }
    if (!$ReuseMsi) { [IO.Compression.ZipFileExtensions]::ExtractToDirectory($zip,$payload) }
} finally { $zip.Dispose() }
Write-Output "Verified signed Letter $version ($($files.Count) files), pinned image helper and Microsoft runtime."
$msi = Join-Path $cache "Letter-$version-x64.msi"
$icon = Join-Path $repo 'assets\Letter.ico'
function Get-Id([string]$name) {
    'L' + [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes($name))).Substring(0,20)
}
if (!$ReuseMsi) {
    $dirMap = @{ '' = 'INSTALLFOLDER' }
    $xml = [Collections.Generic.List[string]]::new()
    $xml.Add('<Include xmlns="http://wixtoolset.org/schemas/v4/wxs">')
    $groups = $files.Keys | Sort-Object | Group-Object { [IO.Path]::GetDirectoryName($_).Replace('\','/') } | Sort-Object { $_.Name.Length },Name
    $components = @()
    foreach ($group in $groups) {
        $path = $group.Name
        $parent = ''
        foreach ($segment in $path.Split('/',[StringSplitOptions]::RemoveEmptyEntries)) {
            $child = if ($parent) { "$parent/$segment" } else { $segment }
            if (!$dirMap.ContainsKey($child)) {
                $dirMap[$child] = Get-Id "directory/$child"
                $xml.Add(('<DirectoryRef Id="{0}"><Directory Id="{1}" Name="{2}"/></DirectoryRef>' -f $dirMap[$parent],$dirMap[$child],$segment))
            }
            $parent = $child
        }
        $component = Get-Id "component/$path"
        $components += $component
        $digest = [Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes("CyanBalloon.Letter.Windows.x64/$path"))
        $componentId = [guid]::new([byte[]]$digest[0..15])
        $xml.Add(('<DirectoryRef Id="{0}"><Component Id="{1}" Guid="{2}">' -f $dirMap[$path],$component,$componentId))
        foreach ($name in $group.Group) {
            $xml.Add(('<File Id="{0}" Source="$(var.Payload)\{1}" />' -f (Get-Id "file/$name"),$name.Replace('/','\')))
        }
        $value = if (!$path) { 'Location' } else { $component }
        $xml.Add(('<RegistryValue Root="HKCU" Key="Software\CyanBalloon\Letter\Setup" Name="{0}" Type="string" Value="[INSTALLFOLDER]" KeyPath="yes" />' -f $value))
        $xml.Add(('<RemoveFolder Id="R{0}" On="uninstall"/></Component></DirectoryRef>' -f $component))
    }
    $xml.Add('<ComponentGroup Id="ReleaseFiles">')
    foreach ($component in $components) { $xml.Add(('<ComponentRef Id="{0}" />' -f $component)) }
    $xml.Add('</ComponentGroup></Include>')
    [IO.File]::WriteAllLines("$work\Files.wxi",$xml)
    & $wix build "$here\Letter.wxs" -arch x64 -d "Version=$version" -d "Worker=$ImageWorker" -d "Payload=$payload" -d "Icon=$icon" -i $work -intermediateFolder "$work\obj" -out "$work\Letter.msi"
    if ($LASTEXITCODE) { throw 'Windows Installer build failed.' }
    Copy-Item -LiteralPath "$work\Letter.msi" -Destination $msi -Force
    Copy-Item -LiteralPath "$work\Files.wxi" -Destination "$cache\Files.wxi" -Force
}

# Use the Windows .NET Framework for the bootstrapper so it can start on a
# machine without .NET 10. The app itself is the untouched release build.
$framework = Join-Path ([Environment]::GetFolderPath('ProgramFilesX86')) 'Reference Assemblies\Microsoft\Framework\.NETFramework\v4.8.1'
$compiler = Get-ChildItem -LiteralPath "$env:DOTNET_ROOT\sdk" -Directory |
    Where-Object Name -Like '10.*' | Sort-Object -Property Name -Descending | Select-Object -First 1
$csc = Join-Path $compiler.FullName 'Roslyn\bincore\csc.dll'
if (!(Test-Path -LiteralPath "$framework\PresentationFramework.dll")) { throw 'Install the .NET Framework 4.8.1 targeting pack.' }
$main = if ($Preview) { 'LetterSetup.Preview' } else { 'LetterSetup' }
$exe = Join-Path $out "$main.exe"
$resources = "$work\$main.g.resources"
$writer = [Resources.ResourceWriter]::new($resources)
try {
    foreach ($font in @('inter-400.ttf','inter-600.ttf','newsreader-500.ttf')) {
        $writer.AddResource("fonts/$font",[IO.File]::OpenRead("$repo\assets\fonts\$font"),$true)
    }
    $writer.Generate()
} finally { $writer.Dispose() }

# Pin the MSI to the verified source package. Reusing it in fast UI builds
# is allowed only while the payload, worker, packaging inputs and MSI match.
$stamp = "$msi.build.json"
$inputs = [ordered]@{
    Release = $release.sha256
    Helper = $pin
    Msi = (Get-FileHash -LiteralPath $msi).Hash
    Layout = (Get-FileHash -LiteralPath "$here\Letter.wxs").Hash
    Generator = (Get-FileHash -LiteralPath $PSCommandPath).Hash
    Icon = (Get-FileHash -LiteralPath $icon).Hash
}
if ($ReuseMsi) {
    $record = Get-Content -LiteralPath $stamp -Raw | ConvertFrom-Json
    foreach ($k in $inputs.Keys) { if ($record.$k -ne $inputs[$k]) { throw 'The package changed. Rebuild without -ReuseMsi.' } }
    $exeHash = $record.ExeHash
    $mailHash = $record.MailHash
} else {
    $exeHash = (Get-FileHash -LiteralPath "$payload\Letter.exe").Hash
    $mailHash = (Get-FileHash -LiteralPath "$payload\mail\Letter.Mail.dll").Hash
    $inputs.ExeHash = $exeHash
    $inputs.MailHash = $mailHash
    $inputs | ConvertTo-Json | Set-Content -LiteralPath $stamp -Encoding UTF8
}
$workerSize = (Get-Item -LiteralPath $ImageWorker).Length
@"
namespace LetterSetup {
    internal static class Release {
        internal const string Version = "$version";
        internal const string WorkerHash = "$pin";
        internal const string ExeHash = "$exeHash";
        internal const string MailHash = "$mailHash";
        internal const string RuntimeHash = "$runtimeHash";
        internal const string MsiHash = "$($inputs.Msi)";
        internal const long Size = $size;
        internal const long WorkerSize = $workerSize;
    }
}
"@ | Set-Content -LiteralPath "$work\Release.cs" -Encoding UTF8
$flags = @('/nologo','/noconfig','/nostdlib+','/platform:x64','/langversion:latest','/optimize+','/deterministic+','/warnaserror+',
    '/utf8output','/codepage:65001',"/out:$exe","/win32icon:$icon","/win32manifest:$here\Setup.manifest",
    "/resource:$resources,$main.g.resources","/resource:$here\Window.xaml,Window.xaml",
    "/resource:$here\Postcard.xaml,Postcard.xaml","/resource:$icon,Letter.ico","$work\Release.cs")
if ($Preview) {
    $flags += @('/target:exe','/define:PREVIEW')
} else {
    $flags += @('/target:winexe',"/resource:$msi,Letter.msi","/resource:$Runtime,Runtime.exe")
}
foreach ($assembly in 'mscorlib','System','System.Core','System.Xaml','System.Xml','WindowsBase','PresentationCore','PresentationFramework') {
    $flags += "/reference:$framework\$assembly.dll"
}
$flags += @(Get-ChildItem -LiteralPath $here -File -Filter '*.cs' | ForEach-Object FullName)
& $dotnet $csc @flags
if ($LASTEXITCODE) { throw 'Letter Setup compilation failed.' }
if ($Preview) {
    $env:LETTER_SETUP_PREVIEW = Join-Path $out 'preview'
    & $exe
    if ($LASTEXITCODE) { throw 'Letter Setup rendering failed.' }
} else {
    $digest = (Get-FileHash -LiteralPath $exe).Hash
    "$digest  $main.exe" | Set-Content -LiteralPath "$exe.sha256" -Encoding ASCII
    "Created $exe ($([math]::Round((Get-Item -LiteralPath $exe).Length/1MB,1)) MiB). SHA-256 $digest"
}
