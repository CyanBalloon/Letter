# Disposable MSI integration check. Uses inert fixtures, private shortcut folders,
# fresh product/component GUIDs and a test-only registry key. Never opens Letter.
[CmdletBinding()]
param([string]$Layout)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$root = Split-Path -Parent $PSScriptRoot
if (!$Layout) { $Layout = Join-Path $root 'artifacts\setup' }
if (!(Test-Path -LiteralPath "$Layout\Files.wxi")) { throw 'Run setup\Build.ps1 first.' }
$wix = "$root\.tools\letter-wix\wix.exe"
$id = [guid]::NewGuid().ToString('N')
$work = Join-Path $root "artifacts\setup\probe-$($id.Substring(0,10))"
$target = Join-Path $work 'A folder with spaces\Letter'
$images = Join-Path $work 'Images'
$testKey = "Software\LetterSetupTest-$id"
$product = [guid]::NewGuid().ToString('B').ToUpperInvariant()
$msi = "$work\Fixture.msi"
[void](New-Item -ItemType Directory -Path $work)
$source = Get-Content -LiteralPath "$PSScriptRoot\Letter.wxs" -Raw
$source = $source.Replace('<Package Name="Letter"', ('<Package Name="Letter setup fixture {0}" ProductCode="{1}"' -f $id,$product))
$source = $source.Replace('Value="C:\Letter"',('Value="{0}"' -f [Security.SecurityElement]::Escape($images)))
$source = $source.Replace('<Directory Id="INSTALLFOLDER" Name="Letter"/>', @'
<Directory Id="INSTALLFOLDER" Name="LetterTestOnly">
  <Directory Id="TestMenu" Name="TestMenu"/>
  <Directory Id="TestDesktop" Name="TestDesktop"/>
</Directory>
'@)
foreach ($pair in @(@('ProgramMenuFolder','TestMenu'),@('DesktopFolder','TestDesktop'))) {
    $source = [regex]::Replace($source, ('(?s)<StandardDirectory Id="{0}">(.*?)</StandardDirectory>' -f $pair[0]), ('<DirectoryRef Id="{0}">$1</DirectoryRef>' -f $pair[1]))
}
function ConvertTo-TestLayout([string]$text) {
    $text = $text.Replace('Software\CyanBalloon\Letter\Setup',$testKey)
    $text = [regex]::Replace($text,'(?i)(Guid|UpgradeCode)="[0-9a-f-]{36}"',{param($m) $m.Groups[1].Value+'="'+[guid]::NewGuid().ToString()+'"'})
    if ($text -match 'ProgramMenuFolder|DesktopFolder|C:\\Letter|Software\\CyanBalloon|EE1FCC57|[a-z]:\\Windows\\' ) { throw 'Unexpected live destination in the fixture.' }
    $text
}
$source = ConvertTo-TestLayout $source
$include = ConvertTo-TestLayout (Get-Content -LiteralPath "$Layout\Files.wxi" -Raw)
if (!$source.Contains($product) -or !$source.Contains($testKey) -or !$source.Contains('TestDesktop') -or !$source.Contains('TestMenu')) { throw 'Missing test isolation.' }
[IO.File]::WriteAllText("$work\Fixture.wxs",$source)
[IO.File]::WriteAllText("$work\Files.wxi",$include)
$paths = [regex]::Matches($include,'Source="\$\(var\.Payload\)\\([^"]+)"')
if($paths.Count -lt 10){throw 'Missing test layout'}
foreach($path in $paths) {
    $leaf = $path.Groups[1].Value
    if ($leaf -match '\.\.|:|^\\') {throw 'Unexpected file path'}
    $file = Join-Path "$work\files" $leaf
    [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($file))
    [IO.File]::WriteAllText($file,"INERT fixture $id $leaf")
}
[IO.File]::WriteAllText("$work\image.txt","INERT image fixture $id")
& $wix build "$work\Fixture.wxs" -arch x64 -d "Version=0.0.1" -d "Worker=$work\image.txt" -d "Payload=$work\files" -d "Icon=$root\assets\Letter.ico" -i $work -intermediateFolder "$work\obj" -out $msi
if($LASTEXITCODE){throw 'Test fixture build failed'}
$testHost = @'
namespace LetterSetup
{
    internal class SetupProblem : Exception { internal SetupProblem(string text) : base(text) {} }
    internal class Choices { public string Location, Features; public bool Images => Features.Contains("Images"); }
    public static class Probe
    {
        [DllImport("msi.dll", CharSet=CharSet.Unicode)]
        static extern uint MsiConfigureProductEx(string product, int level, int state, string properties);
        [DllImport("msi.dll", CharSet=CharSet.Unicode)]
        public static extern int MsiQueryProductState(string product);
        [DllImport("msi.dll")]
        static extern uint MsiSetInternalUI(uint level, IntPtr unused);
        public static void Remove(string product)
        {
            if (MsiQueryProductState(product) < 1) return;
            uint original = MsiSetInternalUI(2, IntPtr.Zero);
            try {
                uint result = MsiConfigureProductEx(product,0,2,"REBOOT=ReallySuppress");
                if(result!=0) throw new Exception("Uninstall status " + result);
            } finally { MsiSetInternalUI(original, IntPtr.Zero); }
        }
        public static int Apply(string path, string target, string features)
        {
            int count = 0;
            WindowsInstaller.Apply(path, new Choices { Location = target, Features = features },
                (progress, label) => { count++; }, CancellationToken.None);
            return count;
        }
    }
}
'@
if (!('LetterSetup.Probe' -as [type])) { Add-Type -TypeDefinition ((Get-Content -LiteralPath "$PSScriptRoot\WindowsInstaller.cs" -Raw) + [Environment]::NewLine + $testHost) }
if([LetterSetup.Probe]::MsiQueryProductState($product) -ge 1) { throw 'Product is not new' }
foreach($features in @('Letter,Shortcut,Images','Letter','Letter,Images','Letter,Shortcut')) {
    $fixtureInstalled = $false
    try {
        $progress = [LetterSetup.Probe]::Apply($msi,$target,$features)
        $fixtureInstalled = $true
        if([LetterSetup.Probe]::MsiQueryProductState($product) -ne 5){throw 'No Windows Installer registration'}
        if ([IO.Path]::TrimEndingDirectorySeparator((Get-ItemPropertyValue -LiteralPath "HKCU:\$testKey" -Name Location)) -ne $target){throw 'Installation path not remembered'}
        foreach($path in $paths) {
            $leaf = $path.Groups[1].Value
            if([IO.File]::ReadAllText((Join-Path $target $leaf)) -cne "INERT fixture $id $leaf"){throw "Wrong content $leaf"}
        }
        $expectedDesktop = $features.Contains('Shortcut')
        $expectedWorker = $features.Contains('Images')
        if ((Test-Path -LiteralPath "$images\Letter.Images.exe") -ne $expectedWorker) {throw 'Incorrect image component'}
        if ((Test-Path -LiteralPath "$target\TestDesktop\Letter.lnk") -ne $expectedDesktop) {throw 'Incorrect desktop shortcut'}
        $shell = New-Object -ComObject WScript.Shell
        foreach($name in @('TestMenu','TestDesktop')) {
            if(!$expectedDesktop -and $name -eq 'TestDesktop'){continue}
            $path = "$target\$name\Letter.lnk"
            if (!(Test-Path -LiteralPath $path)) {throw "Missing $name link"}
            $link = $shell.CreateShortcut($path)
            if ($link.TargetPath -ne "$target\Letter.exe" -or $link.WorkingDirectory.TrimEnd('\') -ne $target) {throw "Wrong $name link"}
        }
        [IO.File]::WriteAllText("$target\unrelated.txt",'preserve')
        "Installed disposable $features with $($paths.Count) placeholder files and $progress progress events."
    } finally {
        [LetterSetup.Probe]::Remove($product)
    }
    if($fixtureInstalled -and ((Test-Path -LiteralPath "HKCU:\$testKey") -or (Test-Path -LiteralPath "$images\Letter.Images.exe") -or
        [LetterSetup.Probe]::MsiQueryProductState($product) -ge 1 -or [IO.File]::ReadAllText("$target\unrelated.txt") -ne 'preserve')) {
        throw 'Uninstall did not preserve the expected state.'
    }
    $remaining = @(Get-ChildItem -LiteralPath $target -Recurse -File -Force | Where-Object Name -ne 'unrelated.txt')
    if ($remaining.Count) {throw "Uninstall left $($remaining.Count) fixture files"}
    "Removed test registration and fixtures, preserving the unrelated file."
}
