#Requires -Version 5.1
<#
.SYNOPSIS
    Builds the Espanso Simple Editor packages into dist\. Works in Windows PowerShell 5.1 and PowerShell 7.

.DESCRIPTION
    1. Reads the version from src\EspansoEditor.App\EspansoEditor.App.csproj.
    2. Runs the tests and stops if one fails.
    3. Stops with a clear message if the editor is running (its exe could not be replaced).
    4. Empties dist\ and publishes:
         dist\small\EspansoSimpleEditor.exe                 needs the .NET 10 Desktop Runtime
         dist\portable\                                     EspansoSimpleEditor-portable.exe with .NET inside, plus its few
                                                            native DLLs next to it (nothing is unpacked into %TEMP%, which
                                                            some company PCs block), nothing to install
         dist\with-dotnet\                                  small exe + Microsoft's runtime installer + Start.bat
         dist\snipconv\snipconv.exe                         the checker (needs the .NET 10 Runtime)
    5. Zips the three editor packages: dist\EspansoSimpleEditor-<version>-small.zip, -with-dotnet.zip, -portable.zip,
       plus dist\EspansoSimpleEditor-portable.zip (same as the versioned portable zip, with a name that stays the
       same from version to version, so the guides can link to it).

    The runtime installer is downloaded once from Microsoft into .cache\ and reused. If the download fails, the
    other packages are still built and the with-dotnet package is skipped with a warning.

.EXAMPLE
    powershell -NoProfile -ExecutionPolicy Bypass -File tools\package.ps1
#>
[CmdletBinding()]
param(
    # Skip the tests (only for trying the packaging itself).
    [switch]$SkipTests,
    # Download the runtime installer again even if .cache\ has one.
    [switch]$RefreshRuntime
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version 2.0

$RuntimeUrl = 'https://aka.ms/dotnet/10.0/windowsdesktop-runtime-win-x64.exe'
$RuntimeFile = 'windowsdesktop-runtime-win-x64.exe'
$AppExe = 'EspansoSimpleEditor.exe'
$PortableExe = 'EspansoSimpleEditor-portable.exe'

function Join-Parts {
    # Join-Path with any number of parts (Windows PowerShell 5.1 takes only two).
    param([Parameter(Mandatory = $true, ValueFromRemainingArguments = $true)][string[]]$Parts)
    $path = $Parts[0]
    for ($i = 1; $i -lt $Parts.Count; $i++) { $path = Join-Path $path $Parts[$i] }
    return $path
}

function Write-Step([string]$text) {
    Write-Host ''
    Write-Host $text -ForegroundColor Cyan
}

function Write-Warn([string]$text) {
    Write-Host "WARNING: $text" -ForegroundColor Yellow
    $script:Warnings += $text
}

function Invoke-Dotnet {
    param([Parameter(Mandatory = $true)][string[]]$Arguments, [Parameter(Mandatory = $true)][string]$What)
    & dotnet @Arguments
    if ($LASTEXITCODE -ne 0) { throw "$What failed (dotnet exit code $LASTEXITCODE). Scroll up for the first error." }
}

function Format-Size([long]$bytes) {
    if ($bytes -ge 1MB) { return ('{0:N1} MB' -f ($bytes / 1MB)) }
    return ('{0:N0} KB' -f [math]::Ceiling($bytes / 1KB))
}

function Test-RuntimeInstaller([string]$path) {
    # A real Microsoft installer: present, a Windows program, of a plausible size and, where Windows can check it,
    # signed by Microsoft.
    if (-not (Test-Path -LiteralPath $path -PathType Leaf)) { return $false }
    $item = Get-Item -LiteralPath $path
    if ($item.Length -lt 20MB) { return $false }
    $stream = [System.IO.File]::OpenRead($path)
    try {
        $mz = ($stream.ReadByte() -eq 0x4D) -and ($stream.ReadByte() -eq 0x5A)
    }
    finally {
        $stream.Dispose()
    }
    if (-not $mz) { return $false }
    if (Get-Command Get-AuthenticodeSignature -ErrorAction SilentlyContinue) {
        $sig = Get-AuthenticodeSignature -LiteralPath $path
        if ($sig.Status -ne 'Valid' -or $null -eq $sig.SignerCertificate -or $sig.SignerCertificate.Subject -notmatch 'O=Microsoft Corporation') {
            return $false
        }
    }
    return $true
}

function Get-RuntimeInstaller([string]$cacheDir) {
    # Returns the path of the cached installer, downloading it when needed; $null when it cannot be had.
    $cached = Join-Path $cacheDir $RuntimeFile
    if (-not $RefreshRuntime -and (Test-RuntimeInstaller $cached)) {
        Write-Host "Using the runtime installer already in .cache ($(Format-Size (Get-Item -LiteralPath $cached).Length))."
        return $cached
    }
    New-Item -ItemType Directory -Force -Path $cacheDir | Out-Null
    $partial = "$cached.download"
    Write-Host "Downloading the .NET 10 Desktop Runtime installer from Microsoft:"
    Write-Host "  $RuntimeUrl"
    $oldProgress = $ProgressPreference
    try {
        # Windows PowerShell 5.1 may not offer TLS 1.2 by default; the progress bar makes it very slow.
        [Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12
        $ProgressPreference = 'SilentlyContinue'
        if (Test-Path -LiteralPath $partial) { Remove-Item -LiteralPath $partial -Force }
        Invoke-WebRequest -Uri $RuntimeUrl -OutFile $partial -UseBasicParsing
        if (-not (Test-RuntimeInstaller $partial)) {
            Remove-Item -LiteralPath $partial -Force -ErrorAction SilentlyContinue
            Write-Warn 'The downloaded file is not a valid Microsoft-signed installer, so it was deleted.'
            return $null
        }
        Move-Item -LiteralPath $partial -Destination $cached -Force
        Write-Host "Downloaded ($(Format-Size (Get-Item -LiteralPath $cached).Length))."
        return $cached
    }
    catch {
        Remove-Item -LiteralPath $partial -Force -ErrorAction SilentlyContinue
        Write-Warn "Could not download the runtime installer: $($_.Exception.Message)"
        return $null
    }
    finally {
        $ProgressPreference = $oldProgress
    }
}

function New-Zip([string]$sourceDir, [string]$zipPath) {
    if (Test-Path -LiteralPath $zipPath) { Remove-Item -LiteralPath $zipPath -Force }
    $files = @(Get-ChildItem -LiteralPath $sourceDir -File | ForEach-Object { $_.FullName })
    if ($files.Count -eq 0) { throw "Nothing to zip in $sourceDir." }
    Compress-Archive -LiteralPath $files -DestinationPath $zipPath -CompressionLevel Optimal
}

$script:Warnings = @()
$root = Split-Path -Parent $PSScriptRoot
$dist = Join-Path $root 'dist'
$cacheDir = Join-Path $root '.cache'
$appProject = Join-Parts $root 'src' 'EspansoEditor.App' 'EspansoEditor.App.csproj'
$snipProject = Join-Parts $root 'src' 'snipconv' 'snipconv.csproj'
$testProject = Join-Parts $root 'tests' 'EspansoEditor.Tests'
$packagingDir = Join-Path $root 'packaging'
$staging = Join-Path ([System.IO.Path]::GetTempPath()) ('ese-package-' + [Guid]::NewGuid().ToString('N'))
$exitCode = 0

try {
    Set-Location -LiteralPath $root

    # ---------- 0. checks ----------
    if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) {
        throw 'The dotnet command was not found. Install the .NET 10 SDK from https://dotnet.microsoft.com/download/dotnet/10.0'
    }
    $sdks = @(& dotnet --list-sdks | Where-Object { $_ -match '^10\.' })
    if ($sdks.Count -eq 0) {
        throw 'No .NET 10 SDK was found (a runtime alone cannot build). Install the .NET 10 SDK from https://dotnet.microsoft.com/download/dotnet/10.0'
    }

    [xml]$projectXml = Get-Content -LiteralPath $appProject -Raw
    $versionNode = $projectXml.SelectSingleNode('/Project/PropertyGroup/Version')
    if ($null -eq $versionNode -or $versionNode.InnerText.Trim() -notmatch '^\d+\.\d+\.\d+') {
        throw "No <Version> found in $appProject."
    }
    $version = $versionNode.InnerText.Trim()
    Write-Host "Espanso Simple Editor $version" -ForegroundColor White
    Write-Host "SDK: $($sdks[0])"

    foreach ($needed in @('Start.bat', 'with-dotnet-README.txt')) {
        if (-not (Test-Path -LiteralPath (Join-Path $packagingDir $needed))) { throw "packaging\$needed is missing." }
    }

    # ---------- 1. tests ----------
    if ($SkipTests) {
        Write-Warn 'Tests skipped (-SkipTests).'
    }
    else {
        Write-Step '[1/6] Running the tests (they never touch your Espanso files)...'
        Invoke-Dotnet -What 'The tests' -Arguments @('test', $testProject, '-c', 'Release', '--nologo', '-v', 'quiet')
    }

    # ---------- 2. clean dist ----------
    Write-Step '[2/6] Cleaning dist...'
    # Only a copy started from this dist folder is in the way; a copy running from anywhere else is fine.
    $distPrefix = [System.IO.Path]::GetFullPath($dist).TrimEnd('\', '/') + [System.IO.Path]::DirectorySeparatorChar
    $running = @(Get-Process -ErrorAction SilentlyContinue |
        Where-Object { $_.ProcessName -eq 'EspansoSimpleEditor' -or $_.ProcessName -eq 'EspansoSimpleEditor-portable' -or $_.ProcessName -eq 'snipconv' } |
        Where-Object {
            $exePath = $null
            try { $exePath = $_.Path } catch { }
            # A process whose path cannot be read is counted as in the way, to be safe.
            ($null -eq $exePath) -or $exePath.StartsWith($distPrefix, [System.StringComparison]::OrdinalIgnoreCase)
        })
    if ($running.Count -gt 0) {
        $list = ($running | ForEach-Object { "$($_.ProcessName) (process $($_.Id))" }) -join ', '
        throw "Espanso Simple Editor is running from this dist folder: $list. Close it (save your changes first), then run the build again."
    }
    if (Test-Path -LiteralPath $dist) {
        try {
            Remove-Item -LiteralPath $dist -Recurse -Force
        }
        catch {
            throw "Could not empty dist ($($_.Exception.Message)). A file in it is probably open, for example in Explorer's preview or a zip tool. Close it and run the build again."
        }
    }
    New-Item -ItemType Directory -Force -Path $dist | Out-Null

    # ---------- 3. publish into a temporary folder, then copy ----------
    $common = @('-c', 'Release', '-r', 'win-x64', '-p:PublishSingleFile=true', '-p:DebugType=none', '-p:DebugSymbols=false', '--nologo', '-v', 'quiet')

    Write-Step '[3/6] Small exe (needs the .NET 10 Desktop Runtime)...'
    $smallTmp = Join-Path $staging 'small'
    Invoke-Dotnet -What 'Publishing the small exe' -Arguments (@('publish', $appProject, '--self-contained', 'false', '-o', $smallTmp) + $common)

    Write-Step '[4/6] Portable package (.NET inside, nothing to install)...'
    $portableTmp = Join-Path $staging 'portable'
    Invoke-Dotnet -What 'Publishing the portable exe' -Arguments (@('publish', $appProject, '--self-contained', 'true',
            '-p:IncludeNativeLibrariesForSelfExtract=false', '-p:EnableCompressionInSingleFile=true', '-o', $portableTmp) + $common)
    # WPF's native DLLs stay next to the exe instead of being unpacked into %TEMP% at every start: some company
    # PCs (AppLocker, WDAC) block running code from %TEMP%, which would stop exactly the colleagues without admin rights.

    Write-Step '[5/6] snipconv checker...'
    $snipTmp = Join-Path $staging 'snipconv'
    Invoke-Dotnet -What 'Publishing snipconv' -Arguments (@('publish', $snipProject, '--self-contained', 'false', '-o', $snipTmp) + $common)

    foreach ($expected in @((Join-Path $smallTmp $AppExe), (Join-Path $portableTmp $AppExe), (Join-Path $snipTmp 'snipconv.exe'))) {
        if (-not (Test-Path -LiteralPath $expected)) { throw "The publish did not produce $expected." }
    }

    $smallDir = Join-Path $dist 'small'
    $portableDir = Join-Path $dist 'portable'
    $snipDir = Join-Path $dist 'snipconv'
    $withDir = Join-Path $dist 'with-dotnet'
    foreach ($d in @($smallDir, $portableDir, $snipDir)) { New-Item -ItemType Directory -Force -Path $d | Out-Null }

    Copy-Item -Path (Join-Path $smallTmp '*') -Destination $smallDir -Recurse -Force
    Copy-Item -Path (Join-Path $snipTmp '*') -Destination $snipDir -Recurse -Force
    # The portable exe gets its own name. The assembly keeps its name: WPF finds its pages by it.
    foreach ($f in Get-ChildItem -LiteralPath $portableTmp -File) {
        $name = $f.Name
        if ($name -eq $AppExe) { $name = $PortableExe }
        Copy-Item -LiteralPath $f.FullName -Destination (Join-Path $portableDir $name) -Force
    }
    Set-Content -LiteralPath (Join-Path $portableDir 'README.txt') -Encoding ASCII -Value @(
        'Espanso Simple Editor, portable',
        '',
        'Unzip this folder anywhere (for example Documents\EspansoSimpleEditor) and run EspansoSimpleEditor-portable.exe.',
        '.NET is inside, so nothing needs installing and no admin rights are needed.',
        'Keep the DLL files next to the exe: it needs them.',
        'Windows may warn because the exe is not code-signed: choose More info, then Run anyway.')

    # ---------- 4. with-dotnet ----------
    Write-Step '[6/6] Package with the .NET runtime installer, and zips...'
    $installer = Get-RuntimeInstaller $cacheDir
    if ($null -ne $installer) {
        New-Item -ItemType Directory -Force -Path $withDir | Out-Null
        Copy-Item -LiteralPath (Join-Path $smallDir $AppExe) -Destination $withDir -Force
        Copy-Item -LiteralPath $installer -Destination (Join-Path $withDir $RuntimeFile) -Force
        Copy-Item -LiteralPath (Join-Path $packagingDir 'Start.bat') -Destination (Join-Path $withDir 'Start.bat') -Force
        Copy-Item -LiteralPath (Join-Path $packagingDir 'with-dotnet-README.txt') -Destination (Join-Path $withDir 'README.txt') -Force
    }
    else {
        Write-Warn 'The with-dotnet package was not built. The small and portable packages are fine. Run the build again when the download works.'
    }

    # ---------- 5. zips ----------
    $zips = @(
        @{ Dir = $smallDir; Zip = (Join-Path $dist "EspansoSimpleEditor-$version-small.zip") },
        @{ Dir = $withDir; Zip = (Join-Path $dist "EspansoSimpleEditor-$version-with-dotnet.zip") },
        @{ Dir = $portableDir; Zip = (Join-Path $dist "EspansoSimpleEditor-$version-portable.zip") }
    )
    foreach ($z in $zips) {
        if (Test-Path -LiteralPath $z.Dir) { New-Zip $z.Dir $z.Zip }
    }
    $portableZip = Join-Path $dist "EspansoSimpleEditor-$version-portable.zip"
    if (Test-Path -LiteralPath $portableZip) {
        Copy-Item -LiteralPath $portableZip -Destination (Join-Path $dist 'EspansoSimpleEditor-portable.zip') -Force
    }

    # ---------- summary ----------
    Write-Host ''
    Write-Host "Done: Espanso Simple Editor $version" -ForegroundColor Green
    $rootPrefix = $root.TrimEnd('\', '/') + [System.IO.Path]::DirectorySeparatorChar
    foreach ($f in Get-ChildItem -LiteralPath $dist -Recurse -File | Sort-Object FullName) {
        $rel = $f.FullName
        if ($rel.StartsWith($rootPrefix)) { $rel = $rel.Substring($rootPrefix.Length) }
        Write-Host ('  {0,-58} {1,10}' -f $rel, (Format-Size $f.Length))
    }
    Write-Host ''
    Write-Host '  small:       needs the .NET 10 Desktop Runtime.'
    if (Test-Path -LiteralPath $withDir) { Write-Host '  with-dotnet: run Start.bat once; it installs the runtime if needed.' }
    Write-Host '  portable:    unzip and run EspansoSimpleEditor-portable.exe; nothing to install.'
    Write-Host '  Try the checker: dist\snipconv\snipconv.exe check "%APPDATA%\espanso"'
    if ($script:Warnings.Count -gt 0) {
        Write-Host ''
        Write-Host 'Warnings:' -ForegroundColor Yellow
        foreach ($w in $script:Warnings) { Write-Host "  - $w" -ForegroundColor Yellow }
    }
}
catch {
    Write-Host ''
    Write-Host "BUILD FAILED: $($_.Exception.Message)" -ForegroundColor Red
    $exitCode = 1
}
finally {
    if (Test-Path -LiteralPath $staging) { Remove-Item -LiteralPath $staging -Recurse -Force -ErrorAction SilentlyContinue }
}
exit $exitCode
