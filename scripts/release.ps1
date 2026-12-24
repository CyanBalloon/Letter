# Release signing stays with this Windows user. Only the public key goes in Letter.
function Open-LetterSigningKey {
    $name = 'Letter.Release.1'
    if ([System.Security.Cryptography.CngKey]::Exists($name)) {
        return [System.Security.Cryptography.CngKey]::Open($name)
    }
    return [System.Security.Cryptography.CngKey]::Create([System.Security.Cryptography.CngAlgorithm]::ECDsaP256, $name)
}

function New-LetterPackage([string] $Release, [string] $Destination, [string] $Notes, [switch] $PublicAssets) {
    Add-Type -AssemblyName System.IO.Compression
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $exe = Join-Path $Release 'Letter.exe'
    $notices = Join-Path $Release 'Third-party notices.txt'
    $manifest = [ordered]@{
        version = (Get-Item -LiteralPath $exe).VersionInfo.ProductVersion
        notes = $Notes.Trim()
        executable = (Get-FileHash -LiteralPath $exe -Algorithm SHA256).Hash
        notices = (Get-FileHash -LiteralPath $notices -Algorithm SHA256).Hash
    }
    $json = [Text.Encoding]::UTF8.GetBytes(($manifest | ConvertTo-Json -Compress))
    if ($json.Length -gt 4096) { throw 'Shorten the release notes.' }
    $key = Open-LetterSigningKey
    $signer = [System.Security.Cryptography.ECDsaCng]::new($key)
    try {
        $signer.HashAlgorithm = [System.Security.Cryptography.CngAlgorithm]::Sha256
        $signature = $signer.SignData($json)
    } finally { $signer.Dispose(); $key.Dispose() }

    # Keep a complete package available even if another build is interrupted.
    $temporary = $Destination + '.' + [guid]::NewGuid().ToString('N') + '.tmp'
    try {
        $archive = [IO.Compression.ZipFile]::Open($temporary, [IO.Compression.ZipArchiveMode]::Create)
        try {
            $store = [IO.Compression.CompressionLevel]::NoCompression
            foreach ($file in @($exe, $notices)) {
                [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive, $file, [IO.Path]::GetFileName($file), $store)
            }
            foreach ($part in @{ 'release.json' = $json; 'release.sig' = $signature }.GetEnumerator()) {
                $stream = $archive.CreateEntry($part.Key, $store).Open()
                try { $stream.Write($part.Value, 0, $part.Value.Length) } finally { $stream.Dispose() }
            }
        } finally { $archive.Dispose() }
        if ([IO.File]::Exists($Destination)) {
            [IO.File]::Replace($temporary, $Destination, [NullString]::Value)
        } else { [IO.File]::Move($temporary, $Destination) }
    } finally { if ([IO.File]::Exists($temporary)) { [IO.File]::Delete($temporary) } }
    if ($PublicAssets) {
        # Reuse the exact signed message from the update archive. Opening
        # Letter only downloads this small announcement, never the full app.
        $announcement = [ordered]@{
            data = [Convert]::ToBase64String($json)
            signature = [Convert]::ToBase64String($signature)
        } | ConvertTo-Json -Compress
        [IO.File]::WriteAllText((Join-Path $Release 'Letter.latest.json'), $announcement, [Text.UTF8Encoding]::new($false))
        $download = Join-Path $Release 'Letter-Windows-x64.zip'
        $stream = [IO.File]::Open($download, [IO.FileMode]::Create, [IO.FileAccess]::Write)
        try {
            $portable = [IO.Compression.ZipArchive]::new($stream, [IO.Compression.ZipArchiveMode]::Create)
            try {
                foreach ($file in @($exe, $notices)) {
                    [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($portable, $file, [IO.Path]::GetFileName($file), $store)
                }
            } finally { $portable.Dispose() }
        } finally { $stream.Dispose() }
    }
}

function Publish-LetterBuild([string] $Release, [string] $Install, [string] $Notes) {
    $source = Join-Path $Release 'Letter.exe'
    $target = Join-Path $Install 'Letter.exe'
    $version = [version](Get-Item -LiteralPath $source).VersionInfo.ProductVersion
    [void][IO.Directory]::CreateDirectory($Install)
    if (Test-Path -LiteralPath $target) {
        $installed = [version](Get-Item -LiteralPath $target).VersionInfo.ProductVersion
        if ($version -le $installed) { throw "Letter $installed is already installed. Bump the package version before publishing." }
        if ($installed -ge [version]'0.5.0') {
            New-LetterPackage $Release (Join-Path $Install 'Letter.update') $Notes
            Write-Output "Letter $version is ready in Settings > Updates."
            return
        }
        # Only older builds need the one-time upgrade outside Letter.
        if (Get-Process -Name Letter -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $target }) {
            throw "Quit Letter $installed with Ctrl+Q to finish this first update. The new build is ready in $Release."
        }
    }
    $temp = Join-Path $Install ('Letter-' + [guid]::NewGuid().ToString('N') + '.tmp')
    [IO.File]::Copy($source, $temp)
    try {
        if ([IO.File]::Exists($target)) {
            if (Get-Process -Name Letter -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $target }) {
                throw 'Quit Letter with Ctrl+Q to complete the first update.'
            }
            [IO.File]::Replace($temp, $target, (Join-Path $Install 'Letter.previous'))
        } else { [IO.File]::Move($temp, $target) }
    } finally { if ([IO.File]::Exists($temp)) { [IO.File]::Delete($temp) } }
    Copy-Item -LiteralPath (Join-Path $Release 'Third-party notices.txt') -Destination $Install -Force
    Write-Output "Installed Letter $version in $Install."
}
