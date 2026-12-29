[CmdletBinding()]
param([string]$BuildRoot=(Join-Path ([IO.Path]::GetTempPath()) 'LetterHybrid.RestartChecks'))
# Use the real installer source with an isolated cache, disposable public-key
# pair, two dummy executables and no mailbox, installed app or network access.
$ErrorActionPreference='Stop'
$live=Split-Path $PSScriptRoot
$repo=(Resolve-Path -LiteralPath "$live\..\..\..").Path
$unique=[Guid]::NewGuid().ToString("N")
$dir=[IO.Path]::GetFullPath((Join-Path $BuildRoot $unique))
if(Test-Path -LiteralPath $dir){throw 'Unexpected fixture directory.'}
foreach($folder in 'worker','host','payload','payload\mail','payload\assets\fonts','payload\platforms'){
    [void](New-Item -ItemType Directory -Path "$dir\$folder" -Force)
}
foreach($path in "$live\mail\HybridInstaller.cs","$live\mail\Updates.cs","$repo\desktop\Contracts.cs"){
    Copy-Item -LiteralPath $path -Destination "$dir\worker"
}
@'
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net10.0-windows</TargetFramework>
    <ImplicitUsings>enable</ImplicitUsings>
    <Nullable>enable</Nullable>
    <OutputType>Exe</OutputType>
    <UseAppHost>false</UseAppHost>
    <Version>0.1.0</Version>
    <AssemblyName>Letter.Hybrid.Mail</AssemblyName>
  </PropertyGroup>
  <ItemGroup>
    <AssemblyMetadata Include="LetterHybridUpdateKey" Value="$(LetterHybridUpdateKey)"/>
  </ItemGroup>
</Project>
'@ | Set-Content -LiteralPath "$dir\worker\Test.csproj"
@'
namespace Letter;
internal sealed record Local(string Root) {
    public static Local Hybrid => new(Path.Combine(
        Environment.GetEnvironmentVariable("LETTER_RESTART_CASE") ?? throw new InvalidOperationException(), "Profile"));
}
public static class Bridge {
    public static async Task Send(string root,string path){
        var expected=HybridPackage.Validate(path,HybridUpdates.PublicKey,HybridUpdates.Current);
        await HybridInstaller.Begin(root,path,expected,default);
    }
}
'@ | Set-Content -LiteralPath "$dir\worker\Profile.cs"
@'
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net10.0-windows</TargetFramework>
    <ImplicitUsings>enable</ImplicitUsings>
    <OutputType>WinExe</OutputType>
    <AssemblyName>Letter-Hybrid</AssemblyName>
  </PropertyGroup>
</Project>
'@ | Set-Content -LiteralPath "$dir\host\Test.csproj"
@'
var folder = Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory);
if (args.Length==0) {
    File.WriteAllText(Path.Combine(folder,"restored"),"old");
    return;
}
var worker=System.Reflection.Assembly.LoadFrom(Path.Combine(folder,"mail","Letter.Hybrid.Mail.dll"));
await (Task)worker.GetType("Letter.Bridge")!.GetMethod("Send")!.Invoke(null,new object[]{folder,args[0]})!;
'@ | Set-Content -LiteralPath "$dir\host\Host.cs"
@'
#![windows_subsystem = "windows"]
fn main() {
    let exe=std::env::current_exe().unwrap();
    let here=exe.parent().unwrap();
    std::fs::write(here.join("opened"),"fixture").unwrap();
    if here.parent().unwrap().join("fail-next").exists() { std::process::exit(1); }
    // A GUI process must reach input-idle before it counts as launched.
    #[link(name="user32")]
    unsafe extern "system" {
        fn SetTimer(hwnd:usize,id:usize,ms:u32,callback:usize)->usize;
        fn GetMessageW(message:*mut usize,hwnd:usize,min:u32,max:u32)->i32;
        fn KillTimer(hwnd:usize,id:usize)->i32;
    }
    unsafe {
        let id=SetTimer(0,0,5500,0);
        assert_ne!(id,0);
        let mut message=[0usize;16];
        assert!(GetMessageW(message.as_mut_ptr(),0,0x0113,0x0113)>0);
        KillTimer(0,id);
    }
    std::fs::write(here.join("finished"),"fixture").unwrap();
}
'@ | Set-Content -LiteralPath "$dir\sentinel.rs"
& rustc.exe "$dir\sentinel.rs" -o "$dir\stub.exe" -C debuginfo=0
if($LASTEXITCODE){throw 'Could not build a dummy executable.'}
Copy-Item -LiteralPath "$dir\stub.exe" -Destination "$dir\payload\Letter.exe"
foreach($file in 'qt.conf','Qt6Core.dll','Qt6Gui.dll','nethost.dll','platforms\qwindows.dll','assets\fonts\inter-400.ttf'){
    [IO.File]::WriteAllText("$dir\payload\$file","fixture")
}
$name="Letter.Hybrid.QA.$unique"
$key=[Security.Cryptography.CngKey]::Create([Security.Cryptography.CngAlgorithm]::ECDsaP256,$name)
try{
    $public=[Convert]::ToBase64String($key.Export([Security.Cryptography.CngKeyBlobFormat]::EccPublicBlob))
    foreach($project in 'host','worker'){
        & dotnet.exe publish "$dir\$project\Test.csproj" -c Release --nologo --self-contained false --ignore-failed-sources -p:NuGetAudit=false "-p:LetterHybridUpdateKey=$public" -o "$dir\$project\out" --verbosity quiet
        if($LASTEXITCODE){throw "Failed to build $project"}
    }
    & dotnet.exe publish "$dir\worker\Test.csproj" -c Release --no-restore --nologo --self-contained false -p:Version=0.2.0 "-p:LetterHybridUpdateKey=$public" -o "$dir\future" --verbosity quiet
    if($LASTEXITCODE){throw "Failed to build a mock release"}
    Get-ChildItem -LiteralPath "$dir\future" -File | Where-Object Extension -ne '.pdb' | Copy-Item -Destination "$dir\payload\mail"
    & "$live\package-update.ps1" -Stage "$dir\payload" -OutputDirectory "$dir\bundle" -Notes 'Fixture only' -SigningKeyName $name -Portable
}finally{
    try{if($key.KeyName -ceq $name){$key.Delete()}}finally{$key.Dispose()}
}
$notice=Get-Content -Raw -LiteralPath "$dir\bundle\Letter-Hybrid.latest.json" | ConvertFrom-Json
$metadata=[Text.Encoding]::UTF8.GetString([Convert]::FromBase64String($notice.data)) | ConvertFrom-Json
$portable="$dir\bundle\Letter-Windows-x64.zip"
if((Get-FileHash -LiteralPath $portable).Hash -ne $metadata.portableSha256){throw 'Incorrect portable digest.'}
$archive=[IO.Compression.ZipFile]::OpenRead($portable)
try {
    if(!$archive.GetEntry('Letter.exe') -or $archive.GetEntry('Letter-Hybrid.exe')){throw 'Wrong portable entry.'}
}finally{$archive.Dispose()}
foreach($case in 'success','rollback','legacy'){
    $entry=if($case -eq 'legacy'){'Letter-Hybrid.exe'}else{'Letter.exe'}
    $base=Join-Path $dir $case
    $root=Join-Path $base 'Letter'
    [void](New-Item -ItemType Directory -Path "$root\mail" -Force)
    Get-ChildItem -LiteralPath "$dir\host\out" -File | Copy-Item -Destination $root
    Get-ChildItem -LiteralPath "$dir\worker\out" -File | Copy-Item -Destination "$root\mail"
    if($case -eq 'rollback'){[IO.File]::WriteAllText("$base\fail-next","fixture")}
    if($case -ne 'legacy'){
        Rename-Item -LiteralPath "$root\Letter-Hybrid.exe" -NewName 'Letter.exe'
        Copy-Item -LiteralPath "$dir\payload\qt.conf" -Destination $root
        Copy-Item -LiteralPath "$dir\payload\platforms" -Recurse -Destination $root
    }
    $start=[Diagnostics.ProcessStartInfo]::new("$root\$entry")
    $start.WorkingDirectory=$base
    $start.CreateNoWindow=$true
    $start.WindowStyle=[Diagnostics.ProcessWindowStyle]::Hidden
    $start.UseShellExecute=$false
    $start.Environment['LETTER_RESTART_CASE']=$base
    $start.ArgumentList.Add("$dir\bundle\Letter-Hybrid.update")
    $proc=[Diagnostics.Process]::Start($start)
    if(!$proc.WaitForExit(70000) -or $proc.ExitCode -ne 0){throw "Failed to prepare $case"}
    $clock=[Diagnostics.Stopwatch]::StartNew()
    $expected=if($case -ne 'rollback'){"$root\finished"}else{"$root\restored"}
    while(!(Test-Path -LiteralPath $expected) -and $clock.Elapsed.TotalSeconds -lt 45){
        if($case -ne 'rollback' -and (Test-Path -LiteralPath "$root\restored")){throw 'Unexpected rollback in success check'}
        Start-Sleep -Milliseconds 120
    }
    if(!(Test-Path -LiteralPath $expected)){throw "Restart check failed in $dir ($case)"}
    $names=Get-ChildItem -LiteralPath $base -Directory -Name
    if($names -like '*.pending-*'){throw 'Update did not finish'}
    if($case -ne 'rollback'){
        if(!($names -like '*.previous-*') -or !(Test-Path -LiteralPath "$root\opened") -or (Test-Path -LiteralPath "$root\restored")){throw 'Did not retain working previous version'}
        $original="$dir\payload\Letter.exe"
    }else{
        if(!($names -like '*.failed-*') -or !(Test-Path -LiteralPath "$base\Profile\Updates\rollback.txt") -or (Test-Path -LiteralPath "$root\opened")){throw 'Did not roll back to prior version'}
        $original="$dir\host\out\Letter-Hybrid.exe"
    }
    if((Get-FileHash -LiteralPath $original).Hash -ne (Get-FileHash -LiteralPath "$root\$entry").Hash){throw "Incorrect app after $case"}
    Write-Output "Verified signed restart ($case)"
}
