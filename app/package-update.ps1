[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Stage,
    [Parameter(Mandatory)][string]$OutputDirectory,
    [Parameter(Mandatory)][string]$Notes,
    [string]$SigningKeyName='Letter.Release.1',
    [switch]$Portable
)
# Run explicitly on a clean production stage. This script creates local files
# only. The Windows signing key stays in the current user's key store.
$ErrorActionPreference='Stop'
Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem
$root=(Resolve-Path -LiteralPath $Stage).Path.TrimEnd('\')
$out=[IO.Path]::GetFullPath($OutputDirectory)
if($out.StartsWith($root+'\',[StringComparison]::OrdinalIgnoreCase) -or $out -eq $root){throw 'Keep release files outside the app directory.'}
if(!(Test-Path -LiteralPath "$root\Letter.exe") -or !(Test-Path -LiteralPath "$root\mail\Letter.Mail.dll")){throw 'Select a clean Letter build.'}
$assembly=[Reflection.Assembly]::Load([IO.File]::ReadAllBytes("$root\mail\Letter.Mail.dll"))
$version=$assembly.GetName().Version.ToString(3)
$metadata=$assembly.GetCustomAttributesData() | Where-Object {
    $_.AttributeType.Name -eq 'AssemblyMetadataAttribute' -and $_.ConstructorArguments[0].Value -eq 'LetterUpdateKey'
}
if(!$metadata){throw 'This build has no update verification key.'}
if($Notes.Length -gt 4000){throw 'Shorten the release notes.'}
if(![System.Security.Cryptography.CngKey]::Exists($SigningKeyName)){throw 'This user does not have the release signing key.'}
[void](New-Item -ItemType Directory -Path $out -Force)
$package=Join-Path $out 'Letter-Windows-x64.update'
$notice=Join-Path $out 'Letter-Windows-x64.latest.json'
$portableZip=Join-Path $out 'Letter-Windows-x64.zip'
if((Test-Path -LiteralPath $package) -or (Test-Path -LiteralPath $notice) -or ($Portable -and (Test-Path -LiteralPath $portableZip))){throw 'Choose an empty output directory.'}
$files=Get-ChildItem -LiteralPath $root -File -Recurse -Force
function New-LetterArchive {
    $stream=[IO.MemoryStream]::new()
    try{
        $zip=[IO.Compression.ZipArchive]::new($stream,[IO.Compression.ZipArchiveMode]::Create,$true)
        try {
            foreach($file in $files){
                $name=$file.FullName.Substring($root.Length+1).Replace('\','/')
                if($name -notmatch '^(?:(?:Letter\.exe|Qt6(?:Gui|Core)\.dll|nethost\.dll|qt\.conf)|(?:platforms|imageformats)/\w+\.dll|assets/(?:fonts/[^/]+\.(?:ttf|txt)|icons/license\.txt|icons/[^/]+/[^/]+\.svg)|notices/[^/]+\.(?:txt|md)|mail/(?:[\w.-]+/)?(?:Microsoft\.[\w.-]+|System\.[\w.-]+|AngleSharp|Letter\.Mail)\.(?:dll|deps\.json|runtimeconfig\.json))$'){
                    throw "Unexpected package entry $name"
                }
                [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip,$file.FullName,$name,[IO.Compression.CompressionLevel]::Optimal)
            }
        }finally{$zip.Dispose()}
        return ,$stream.ToArray()
    }finally{$stream.Dispose()}
}
# Sign one payload. The portable download is the very same ZIP the updater extracts.
$bytes=New-LetterArchive
$encoding=[Text.UTF8Encoding]::new($false)
$sha=[System.Security.Cryptography.SHA256]::Create()
try {
    $release=[ordered]@{product='Letter.Windows.x64.v1';version=$version;notes=$Notes;sha256=[BitConverter]::ToString($sha.ComputeHash($bytes)).Replace('-','')}
}finally{$sha.Dispose()}
$data=$encoding.GetBytes(($release|ConvertTo-Json -Compress))
if($data.Length -gt 8192){throw 'Shorten the encoded release notes.'}
$key=[System.Security.Cryptography.CngKey]::Open($SigningKeyName)
try{
    $public=[Convert]::ToBase64String($key.Export([System.Security.Cryptography.CngKeyBlobFormat]::EccPublicBlob))
    if($metadata.ConstructorArguments[1].Value -cne $public){throw 'The signing key does not match the update verification key in this build.'}
    $signer=[System.Security.Cryptography.ECDsaCng]::new($key)
    try{$signature=$signer.SignData($data,[System.Security.Cryptography.HashAlgorithmName]::SHA256)}
    finally{$signer.Dispose()}
}finally{$key.Dispose()}
$proof=$encoding.GetBytes(([ordered]@{data=[Convert]::ToBase64String($data);signature=[Convert]::ToBase64String($signature)}|ConvertTo-Json -Compress))
$archive=[IO.Compression.ZipFile]::Open($package,[IO.Compression.ZipArchiveMode]::Create)
try{
    foreach($pair in @(@('payload.zip',$bytes),@('Letter-Windows-x64.latest.json',$proof))){
        $entry=$archive.CreateEntry($pair[0],[IO.Compression.CompressionLevel]::NoCompression)
        $output=$entry.Open()
        try{$output.Write($pair[1],0,$pair[1].Length)}finally{$output.Dispose()}
    }
}finally{$archive.Dispose()}
[IO.File]::WriteAllBytes($notice,$proof)
if($Portable){[IO.File]::WriteAllBytes($portableZip,$bytes)}
Write-Output "Prepared Letter $version in $out"
