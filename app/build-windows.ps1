[CmdletBinding()]
param(
    [string]$OutputDirectory,
    [switch]$Fixtures,
    [switch]$WithImageWorker,
    [switch]$Offline,
    [switch]$StageOnly,
    [switch]$Fast,
    [switch]$Preview,
    [switch]$Live
)
$ErrorActionPreference='Stop'
$here=$PSScriptRoot
$src=[IO.Path]::GetFullPath("$here\..")
$repo=$src
$sdk="$repo\.tools\rust-letter"
if($Live -and ($Preview -or $Fixtures -or $StageOnly)){
    throw 'Letter Live uses real accounts. Build sample mail separately with -Preview.'
}
if($Live){$Fast=$true}
$entry=if($Live){'Letter Live.exe'}else{'Letter.exe'}
if($Preview){
    $Fixtures=$true
    $Fast=$true
}
if(!$OutputDirectory){
    $OutputDirectory=if($Fixtures){"$repo\artifacts\windows\qa"}else{"$repo\artifacts\windows\app"}
    if($Live){$OutputDirectory+='-live'}elseif($Preview){$OutputDirectory+='-preview'}elseif($Fast){$OutputDirectory+='-fast'}
}
$out=[IO.Path]::GetFullPath($OutputDirectory)
if(Test-Path -LiteralPath "$sdk\rust\bin\cargo.exe"){
    $env:PATH="$sdk\rust\bin;$env:PATH"
    $env:CARGO_HOME="$sdk\cargo-cache"
    $env:CARGO_TARGET_DIR="$sdk\target"
}
if(!$env:QMAKE){
    $env:QMAKE=@("$sdk\Qt\bin\qmake.exe","C:\Qt\6.12.1\msvc2022_64\bin\qmake.exe") |
        Where-Object {Test-Path -LiteralPath $_ -PathType Leaf} | Select-Object -First 1
}
if(!$env:QMAKE){$env:QMAKE=(Get-Command qmake.exe -ErrorAction SilentlyContinue).Source}
if(!$env:QMAKE){throw 'Set QMAKE to the path of qmake.exe from a Qt 6 x64 MSVC kit. See WINDOWS.md.'}
$qtbin=(& $env:QMAKE -query QT_INSTALL_BINS).Trim()
$plugins=(& $env:QMAKE -query QT_INSTALL_PLUGINS).Trim()
$env:PATH="$qtbin;$env:PATH"
$env:DOTNET_CLI_TELEMETRY_OPTOUT='1'
$env:DOTNET_NOLOGO='1'
if(Test-Path -LiteralPath "$repo\.tools\dotnet\dotnet.exe"){
    $env:DOTNET_ROOT="$repo\.tools\dotnet"
    $env:NUGET_PACKAGES="$repo\.tools\nuget"
    $env:DOTNET_CLI_HOME="$repo\.tools"
    $env:PATH="$env:DOTNET_ROOT;$env:PATH"
}
$dotnet=(Get-Command dotnet.exe).Source
$dotnetRoot=Split-Path -Parent $dotnet
$pack=Join-Path $dotnetRoot 'packs\Microsoft.NETCore.App.Host.win-x64'
$hostVersion=Get-ChildItem -LiteralPath $pack -Directory|Where-Object Name -Like '10.*'|Sort-Object {[version]$_.Name} -Descending|Select-Object -First 1
if(!$hostVersion){throw '.NET 10 x64 SDK is required.'}
$env:DOTNET_NATIVE_HEADERS="$($hostVersion.FullName)\runtimes\win-x64\native"
$target=if($env:CARGO_TARGET_DIR){$env:CARGO_TARGET_DIR}else{"$here\target"}
if((Test-Path -LiteralPath $out) -and (Get-ChildItem -LiteralPath $out -Force | Select-Object -First 1) -and
   (!(Test-Path -LiteralPath "$out\mail\Letter.Mail.dll") -or !(Test-Path -LiteralPath "$out\$entry"))){
    throw 'Use an empty output folder or a Letter build directory.'
}
if(($Live -and (Test-Path -LiteralPath "$out\Letter.exe")) -or (!$Live -and (Test-Path -LiteralPath "$out\Letter Live.exe"))){
    throw 'Keep Letter Live in its own output folder.'
}
if($Fixtures -and (Test-Path -LiteralPath "$out\mail\Letter.Mail.runtimeconfig.json") -and !(Test-Path -LiteralPath "$out\mail\Letter.Tests.dll")){throw 'Use a separate directory for test builds.'}
if(!$Fixtures -and (Test-Path -LiteralPath "$out\mail\Letter.Tests.dll")){throw 'Use a separate directory for production builds.'}
$project=if($Fixtures){"$here\tests\Letter.Tests.csproj"}else{"$here\mail\Letter.Mail.csproj"}
Push-Location -LiteralPath $here
try{
    if($StageOnly -and !$Fixtures){throw 'StageOnly is only for simulated test packages.'}
    if($StageOnly -and $Fast){throw 'Fast requires a native build. Omit StageOnly.'}
    if(!$StageOnly){
        if(!$Offline){
            & $dotnet restore $project --locked-mode
            if($LASTEXITCODE){throw 'Restore failed.'}
        }
        $flags=@('build','--release','--locked')
        if($Fast){
            # Reuse optimized dependencies. Only the two local packages change.
            foreach($package in 'letter','letter-ui'){
                $profile="profile.release.package.$package"
                $flags+=@('--config',"$profile.opt-level=0",
                          '--config',"$profile.incremental=true",
                          '--config',"$profile.codegen-units=128")
            }
        }
        if($Offline){$flags+='--offline'}
        if($Live){$flags+=@('--features','live')}
        elseif($Preview){$flags+=@('--features','preview')}
        elseif($Fixtures){$flags+=@('--features','qa')}
        $originalFlags=$env:CARGO_ENCODED_RUSTFLAGS
        $originalPreview=$env:SLINT_LIVE_PREVIEW
        try{
            $env:SLINT_LIVE_PREVIEW=if($Preview -or $Live){'1'}else{$null}
            # Match the release path mapping in the local SDK cache. Changing
            # rustflags between builds invalidates the entire dependency tree.
            if(!$originalFlags -and !$env:RUSTFLAGS -and $env:CARGO_HOME -eq "$sdk\cargo-cache"){
                $env:CARGO_ENCODED_RUSTFLAGS="--remap-path-prefix=$repo=letter"+[char]31+"--remap-path-prefix=$env:USERPROFILE=builder"
            }
            & cargo.exe @flags
            if($LASTEXITCODE){throw 'Native build failed.'}
        }finally{
            $env:CARGO_ENCODED_RUSTFLAGS=$originalFlags
            $env:SLINT_LIVE_PREVIEW=$originalPreview
        }
    }
    foreach($folder in 'mail','assets','platforms','imageformats','notices'){
        [void](New-Item -ItemType Directory -Force -Path "$out\$folder")
    }
    $publish=@('publish',$project,'--no-restore','-c','Release','--no-self-contained','-o',"$out\mail",'-v:q')
    & $dotnet @publish
    if($LASTEXITCODE){throw 'Publish failed.'}
    Copy-Item -LiteralPath "$target\release\letter.exe" -Destination "$out\$entry" -Force
    Copy-Item -LiteralPath "$env:DOTNET_NATIVE_HEADERS\nethost.dll","$qtbin\Qt6Gui.dll","$qtbin\Qt6Core.dll" -Destination $out -Force
    Copy-Item -LiteralPath "$plugins\platforms\qwindows.dll" -Destination "$out\platforms" -Force
    Copy-Item -LiteralPath "$plugins\imageformats\qgif.dll","$plugins\imageformats\qjpeg.dll" -Destination "$out\imageformats" -Force
    Set-Content -LiteralPath "$out\qt.conf" -Encoding ascii -Value @('[Paths]','Prefix=.','Plugins=.')
    foreach($part in 'fonts','icons'){
        Copy-Item -LiteralPath "$src\assets\$part" -Destination "$out\assets" -Recurse -Force
    }
    $extra=@{
        bold='<path stroke-width="2.7" d="M7 4h6a4 4 0 0 1 0 8H7zm0 8h7a4 4 0 0 1 0 8H7z"/>'
        italic='<path stroke-width="2" d="M11 4h9M4 20h9M15.5 4l-7 16"/>'
        underline='<path stroke-width="2" d="M6.5 3v8a5.5 5.5 0 0 0 11 0V3M4 21h16"/>'
        strike='<path d="M17.5 7C17 3 8 2 7 6.5c-.4 1.5.5 2.8 2.3 3.4m5.5 3.7c1.9.6 2.6 1.8 2.3 3.5C16.5 21 7 21 6.3 17M3 12h18"/>'
        bullets='<path d="M9 5h12M9 12h12M9 19h12"/><path stroke-width="3" d="M3.5 5h.1M3.5 12h.1m-.1 7h.1"/>'
        numbers='<path d="M10 6h11M10 12h11M10 18h11M3 4l1.5-1v6M3 9h3M2.5 15c1-3 5.5-1.5 3 1.7L2.5 20h4"/>'
        hyperlink='<path d="m10 13 4-4M8 13l-2 2a4 4 0 0 0 6 6l4-4a4 4 0 0 0 0-6M16 11l2-2a4 4 0 0 0-6-6L8 7a4 4 0 0 0 0 6" transform="rotate(180 12 12)"/>'
        unformat='<path d="M4 5h14M11 5v14m-4 0h6M3 3l18 18"/>'
        undo='<path d="M8 4 3 9l5 5M4 9h10a6 6 0 0 1 0 12h-3"/>'
        redo='<path d="m16 4 5 5-5 5m4-5H10a6 6 0 0 0 0 12h3"/>'
        flag='<path d="M5 21V4c5-5 9 4 15-1v11c-6 5-10-4-15 1"/>'
        pin='<path d="M9 5H7a1 1 0 0 1 0-2h10a1 1 0 0 1 0 2h-2v4l4 5v1H5v-1l4-5V5Zm3 10v6"/>'
        'star-fill'='<path d="m12 2 3.1 6.3 6.9 1-5 4.9 1.2 6.9-6.2-3.3-6.2 3.3L7 14.2 2 9.3l6.9-1Z"/>'
        dots='<circle cx="5" cy="12" r="1"/><circle cx="12" cy="12" r="1"/><circle cx="19" cy="12" r="1"/>'
        edit='<path d="m15 4 5 5M4 15l12-12a2 2 0 0 1 3 0l2 2a2 2 0 0 1 0 3L9 20l-6 1Z"/>'
        up='<path d="m6 15 6-6 6 6"/>'
        plus='<path d="M5 12h14M12 5v14"/>'
        settings='<path d="M9 3h6l.6 2.6 2.1 1.3 2.5-.6 2 4-2 1.7v2.1l1.4 2.2-2.7 3.4-2.6-.7-1.9 1.1-.8 2h-4L9 20l-2.5-1.2-2.2.6-2.3-4 1.8-1.9v-2.4L2 9.6l2.2-3.8 2.4.6L9 5.2Z"/><circle cx="12" cy="12.5" r="3.5"/>'
        'reply-all'='<path d="m7 6-5 5 5 5m6-10-5 5 5 5M8 11h7c4 0 7 3 7 8"/>'
        expand='<path d="M8 4H4v4m12-4h4v4M8 20H4v-4m12 4h4v-4"/>'
        user='<circle cx="12" cy="7" r="4"/><path d="M4 21v-2c0-3 2-5 5-5h6c3 0 5 2 5 5v2"/>'
        external='<path d="M14 3h7v7m0-7L10 14m0-10H5c-1 0-2 1-2 2v13c0 1 1 2 2 2h13c1 0 2-1 2-2v-5"/>'
        keyboard='<rect x="2" y="5" width="20" height="14" rx="3"/><path d="M6 9h.5M10 9h.5M14 9h.5M18 9h.5M6 12h.5M10 12h.5M14 12h.5M18 12h.5M8 15h8"/>'
        copy='<rect x="8" y="8" width="13" height="13" rx="2"/><path d="M15 5V4a1 1 0 0 0-1-1H5a2 2 0 0 0-2 2v9a1 1 0 0 0 1 1h1"/>'
        shield='<path d="M12 2 20 5v6c0 5-3 9-8 11-5-2-8-6-8-11V5z"/><path d="m8.5 12 2.3 2.2 4.7-4.8"/>'
        junk='<path d="M8 2h8l6 6v8l-6 6H8l-6-6V8Z M12 7v6m0 4h.01"/>'
        'not-junk'='<path d="M8 2h8l6 6v8l-6 6H8l-6-6V8Z M8 12l3 3 5-6"/>'
        picture='<rect x="3" y="3" width="18" height="18" rx="3"/><circle cx="8.5" cy="8.5" r="1.5"/><path d="m21 15-4.5-4.5a2 2 0 0 0-3 0L4 20"/>'
        caution='<path d="M12 2 20 5v6c0 5-3 9-8 11-5-2-8-6-8-11V5z"/><path d="M12 7v5m0 3v.2"/>'
        clip='<path d="m20 11-8.7 8.7a6 6 0 1 1-8.5-8.5l8.4-8.4a4 4 0 0 1 5.7 5.7l-8.4 8.4a2 2 0 0 1-2.8-2.8l8.1-8.1" transform="translate(1.5 .5)"/>'
        down='<path d="m6 9 6 6 6-6"/>'
        download='<path d="M12 3v12m-5-5 5 5 5-5M4 16v4h16v-4"/>'
        forward='<path d="m15 5 6 6-6 6M21 11H9c-3.5 0-6 2.5-6 6v2"/>'
        refresh='<path d="M20 5v5h-5M4 19v-5h5M5 9a7.5 7.5 0 0 1 13-2l2 3M4 14l2 3a7.5 7.5 0 0 0 13-2"/>'
    }
    $extra['pin-fill']=$extra.pin
    $extra['flag-fill']=$extra.flag
    $tones=@{gold='#92500a';goldDark='#e8b465';dark='#d1d7cd';ink='#474e46';green='#28533d';mint='#b4d6ae'}
    foreach($tone in 'ink','dark'){
        $compose=[IO.File]::ReadAllText("$out\assets\icons\white\compose.svg").Replace('#ffffff',$tones[$tone])
        [IO.File]::WriteAllText("$out\assets\icons\$tone\compose.svg",$compose)
    }
    foreach($tone in $tones.Keys){
        foreach($name in $extra.Keys){
            if($tone -in 'green','mint' -and $name -notin 'shield','star-fill','pin-fill','clip','flag-fill'){continue}
            if($tone -in 'gold','goldDark' -and $name -ne 'flag-fill'){continue}
            $fill=if($name.EndsWith('-fill')){$tones[$tone]}else{'none'}
            $svg='<svg xmlns="http://www.w3.org/2000/svg" width="24" height="24" viewBox="0 0 24 24" fill="'+$fill+'" stroke="'+$tones[$tone]+'" stroke-width="1.7" stroke-linecap="round" stroke-linejoin="round">'+$extra[$name]+'</svg>'
            Set-Content -LiteralPath "$out\assets\icons\$tone\$name.svg" -Encoding ascii -Value $svg
        }
    }
    foreach($item in 'Qt\GPL-3.0-only.txt','Qt\LGPL-3.0-only.txt','Slint\LicenseRef-Slint-Royalty-free-2.0.md'){
        Copy-Item -LiteralPath "$src\notices\$item" -Destination "$out\notices" -Force
    }
    Copy-Item -LiteralPath "$here\NOTICES.txt" -Destination "$out\notices\Readme.txt" -Force
    if(Test-Path -LiteralPath "$dotnetRoot\LICENSE.txt"){Copy-Item -LiteralPath "$dotnetRoot\LICENSE.txt" -Destination "$out\notices\dotnet.txt" -Force}
    if($WithImageWorker){
        # Build separately. Never replace the installed helper or alter its VPN rule.
        $workerProject="$repo\pictures\Letter.Images.csproj"
        $workerOut="$repo\artifacts\windows\image-worker"
        if(!$Offline){
            & $dotnet restore $workerProject --locked-mode
            if($LASTEXITCODE){throw 'Image worker restore failed.'}
        }
        & $dotnet publish $workerProject --no-restore -c Release -o $workerOut -p:Version=0.6.9 -v:q
        if($LASTEXITCODE){throw 'Image worker build failed.'}
        $worker="$workerOut\Letter.Images.exe"
        $pinned=[regex]::Match([IO.File]::ReadAllText("$here\mail\PrivateImages.cs"),'const string Expected = "([A-F0-9]{64})"').Groups[1].Value
        if(!$pinned -or (Get-FileHash -LiteralPath $worker -Algorithm SHA256).Hash -ne $pinned){
            throw 'Image worker did not match the pinned build. Leave pictures paused. See WINDOWS.md for the tested SDK.'
        }
        Write-Output "Verified image worker at $worker"
    }
    $files=Get-ChildItem -LiteralPath $out -Recurse -File
    Write-Output ("{0} ({1} files, {2:N2} MiB)" -f $out,$files.Count,(($files|Measure-Object -Property Length -Sum).Sum/1MB))
}finally{Pop-Location}
