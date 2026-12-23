<#
.SYNOPSIS
    Unified build script for Tizen SPM Kit (.wgt).
.DESCRIPTION
    1. Validates Tizen XML manifests (preventing '--' inside XML comments).
    2. Runs the unit test suite (decrypt_spm.Tests).
    3. Compiles the background .NET Service (decrypt_spm.Service) with dynamic InformationalVersion.
    4. Packages an unsigned WGT (dist/TizenSpmKit_v<version>.wgt) containing:
       - Background .NET Service (tizenspmkt.SpmService) with boot autostart & Web UI (:8088)
       - Full TV remote UI (res/wgt/index.html)
       Ready for signing and installation via Apps2Samsung ("Custom WGT").
    5. Optionally signs the WGT when TIZEN_AUTHOR_P12, TIZEN_DIST_P12, and TIZEN_CERT_PASS are set
       (or when -SignWithDefault is passed for local testing).
#>

[CmdletBinding()]
param(
    [ValidateSet("Debug", "Release")]
    [string]$Configuration = "Release",

    [string]$CustomVersion = "",

    [switch]$SkipTests,

    [switch]$SignWithDefault
)

$ErrorActionPreference = "Stop"

$RepoRoot = Split-Path -Parent $PSScriptRoot
$ServiceProj = Join-Path $RepoRoot "src\decrypt_spm.Service\decrypt_spm.Service.csproj"
$TestProj = Join-Path $RepoRoot "tests\decrypt_spm.Tests\decrypt_spm.Tests.csproj"
$WgtDir = Join-Path $RepoRoot "wgt"
$DistDir = Join-Path $RepoRoot "dist"
$IconSrc = Join-Path $RepoRoot "src\decrypt_spm.Service\shared\res\icon.png"

function Assert-ValidTizenXml {
    param([string]$XmlContent, [string]$Label)
    $comments = [regex]::Matches($XmlContent, '<!--([\s\S]*?)-->')
    foreach ($c in $comments) {
        if ($c.Groups[1].Value -match '--') {
            throw "XML validation failed for ${Label}: '--' is forbidden inside XML comments (Tizen installer rejects it)."
        }
    }
    try {
        [void][xml]$XmlContent
    }
    catch {
        throw "XML validation failed for ${Label}: $($_.Exception.Message)"
    }
}

# Dynamic monotonic UTC versioning (yy.MM.dd — fits Tizen Major <= 255 and grows strictly across months)
$inv = [System.Globalization.CultureInfo]::InvariantCulture
$utc = [DateTime]::UtcNow
$DynamicVersion = if ([string]::IsNullOrWhiteSpace($CustomVersion)) {
    $utc.ToString("yy.MM.dd", $inv)
} else {
    $CustomVersion.Trim()
}

if ($DynamicVersion -notmatch '^(\d{1,3})\.(\d{1,3})\.(\d{1,5})$') {
    throw "Invalid version '$DynamicVersion'. Expected numeric Tizen X.Y.Z format (e.g. 26.12.10)."
}
if ([int]$Matches[1] -gt 255 -or [int]$Matches[2] -gt 255 -or [int]$Matches[3] -gt 65535) {
    throw "Version '$DynamicVersion' exceeds Tizen manifest limits (Major<=255, Minor<=255, Patch<=65535)."
}

$ManifestVersion = $DynamicVersion
$BuildTimestampUtc = "$($utc.ToString('dd-MM-yyyy HH:mm:ss', $inv)) UTC"
$InfoVersion = "$DynamicVersion+$BuildTimestampUtc"

# Icon source (copied directly into wgt_stage/res/wgt/icon.png during packaging)

Write-Host "==========================================" -ForegroundColor Cyan
Write-Host " Building Tizen SPM Kit WGT" -ForegroundColor Cyan
Write-Host " Version: $DynamicVersion ($Configuration)" -ForegroundColor Cyan
Write-Host "==========================================" -ForegroundColor Cyan

# 1. Run unit tests
if (-not $SkipTests) {
    Write-Host "[1/3] Running unit tests..." -ForegroundColor Yellow
    dotnet test $TestProj --configuration $Configuration --nologo "-p:InformationalVersion=$InfoVersion"
    if ($LASTEXITCODE -ne 0) {
        throw "Unit tests failed! Aborting build."
    }
}

# 2. Build Service TPK
Write-Host "[2/3] Compiling background Service (decrypt_spm.Service)..." -ForegroundColor Yellow
$BuildExtraArgs = @()
if ($Configuration -eq "Release") {
    $BuildExtraArgs += "-p:DebugType=none"
    $BuildExtraArgs += "-p:DebugSymbols=false"
}
dotnet build $ServiceProj --configuration $Configuration --nologo "-p:InformationalVersion=$InfoVersion" @BuildExtraArgs
if ($LASTEXITCODE -ne 0) {
    throw "Service build failed!"
}

$ServiceTpkItem = Get-ChildItem -Path (Join-Path $RepoRoot "src\decrypt_spm.Service\bin\$Configuration\tizen40") -Filter "*.tpk" -ErrorAction SilentlyContinue |
    Sort-Object LastWriteTime -Descending |
    Select-Object -First 1
if (-not $ServiceTpkItem -or -not (Test-Path $ServiceTpkItem.FullName)) {
    throw "Service TPK output was not found."
}
$ServiceTpk = $ServiceTpkItem.FullName

# 3. Assemble WGT package (Service + TV HTML UI)
Write-Host "[3/3] Assembling TizenSpmKit_v${DynamicVersion}.wgt..." -ForegroundColor Yellow
if (-not (Test-Path $DistDir)) {
    New-Item -ItemType Directory -Path $DistDir | Out-Null
}

$WgtCfgPath = Join-Path $WgtDir "config.xml"
$WgtCfg = Get-Content -Path $WgtCfgPath -Raw -Encoding UTF8
Assert-ValidTizenXml -XmlContent $WgtCfg -Label "wgt/config.xml"

$ManifestPath = Join-Path $RepoRoot "src\decrypt_spm.Service\tizen-manifest.xml"
if (-not (Test-Path $ManifestPath)) {
    throw "Service manifest not found: $ManifestPath"
}
$RawManifest = Get-Content -Path $ManifestPath -Raw -Encoding UTF8
Assert-ValidTizenXml -XmlContent $RawManifest -Label "src/decrypt_spm.Service/tizen-manifest.xml"
$PackageManifest = $RawManifest -replace '(<manifest\b[^>]*?\sversion=")[^"]*(")', "`${1}$ManifestVersion`$2"
Assert-ValidTizenXml -XmlContent $PackageManifest -Label "tizen-manifest.xml"

# Inject native privileges into root config.xml (Tizen reads package privileges from root config.xml)
$privMatches = [regex]::Matches($PackageManifest, '<privilege>([^<]+)</privilege>')
$extraPrivs = ""
foreach ($m in $privMatches) {
    $p = $m.Groups[1].Value
    if ($WgtCfg -notmatch [regex]::Escape("name=`"$p`"")) {
        $extraPrivs += "    <tizen:privilege name=`"$p`"/>`n"
    }
}
$RootCfg = $WgtCfg -replace '(<widget\b[^>]*\bversion=")[^"]*(")', "`${1}$ManifestVersion`$2"
$RootCfg = $RootCfg -replace '<icon\s+src="icon\.png"\s*/>', '<icon src="res/wgt/icon.png"/>'
$RootCfg = $RootCfg -replace '<content\s+src="index\.html"\s*/>', '<content src="res/wgt/index.html"/>'
if ($extraPrivs) { $RootCfg = $RootCfg -replace '</widget>', "$extraPrivs</widget>" }
Assert-ValidTizenXml -XmlContent $RootCfg -Label "root config.xml"

Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem

$StageDir = Join-Path $RepoRoot "src\decrypt_spm.Service\obj\wgt_stage"
if (Test-Path $StageDir) { Remove-Item $StageDir -Recurse -Force }
New-Item -ItemType Directory -Path $StageDir -Force | Out-Null

$utf8NoBom = New-Object System.Text.UTF8Encoding($false)
[System.IO.File]::WriteAllText((Join-Path $StageDir "config.xml"), $RootCfg, $utf8NoBom)
[System.IO.File]::WriteAllText((Join-Path $StageDir "tizen-manifest.xml"), $PackageManifest, $utf8NoBom)

$tpkZip = [System.IO.Compression.ZipFile]::OpenRead($ServiceTpk)
try {
    $excludedBinDlls = @(
        "bin/System.Text.Encoding.CodePages.dll",
        "bin/System.Security.AccessControl.dll",
        "bin/System.Security.Principal.Windows.dll"
    )
    foreach ($entry in $tpkZip.Entries) {
        $name = $entry.FullName
        if ($name.EndsWith("/") -or $name -eq "tizen-manifest.xml" -or $name -eq "author-signature.xml" -or $name -match "^signature\d+\.xml$" -or ($excludedBinDlls -contains $name)) {
            continue
        }
        if ($name.EndsWith(".pdb", [System.StringComparison]::OrdinalIgnoreCase) -or $name -match "(^|/)runtimes/win") {
            continue
        }
        $dstPath = Join-Path $StageDir ($name.Replace("/", "\"))
        $dstParent = Split-Path -Parent $dstPath
        if (-not (Test-Path $dstParent)) { New-Item -ItemType Directory -Path $dstParent -Force | Out-Null }
        $srcStream = $entry.Open()
        try {
            $dstStream = [System.IO.File]::Create($dstPath)
            try {
                $srcStream.CopyTo($dstStream)
            }
            finally {
                $dstStream.Dispose()
            }
        }
        finally {
            $srcStream.Dispose()
        }
    }
}
finally {
    $tpkZip.Dispose()
}

# Copy wgt/ TV UI into res/wgt/ (Tizen wascmd requires res/wgt/config.xml; stamp its version to match root config.xml)
$WgtResCfg = $WgtCfg -replace '(<widget\b[^>]*\bversion=")[^"]*(")', "`${1}$ManifestVersion`$2"
Assert-ValidTizenXml -XmlContent $WgtResCfg -Label "res/wgt/config.xml"
$wgtFiles = Get-ChildItem -Path $WgtDir -Recurse -File
foreach ($f in $wgtFiles) {
    $rel = $f.FullName.Substring($WgtDir.Length + 1)
    $dstPath = Join-Path (Join-Path $StageDir "res\wgt") $rel
    $dstParent = Split-Path -Parent $dstPath
    if (-not (Test-Path $dstParent)) { New-Item -ItemType Directory -Path $dstParent -Force | Out-Null }
    if ($rel -ieq "config.xml") {
        [System.IO.File]::WriteAllText($dstPath, $WgtResCfg, $utf8NoBom)
    } else {
        Copy-Item $f.FullName $dstPath -Force
    }
}

if (Test-Path $IconSrc) {
    $stageWgtDir = Join-Path $StageDir "res\wgt"
    if (-not (Test-Path $stageWgtDir)) { New-Item -ItemType Directory -Path $stageWgtDir -Force | Out-Null }
    Copy-Item $IconSrc (Join-Path $stageWgtDir "icon.png") -Force
}

$SafeVer = $DynamicVersion -replace '[^0-9A-Za-z\.\-_]', '_'
$OutWgt = Join-Path $DistDir "TizenSpmKit_v${SafeVer}.wgt"
if (Test-Path $OutWgt) { Remove-Item $OutWgt -Force }

$AuthorP12 = $env:TIZEN_AUTHOR_P12
$DistP12 = $env:TIZEN_DIST_P12
$CertPass = $env:TIZEN_CERT_PASS

$hasAnyCertEnv = (-not [string]::IsNullOrWhiteSpace($AuthorP12)) -or (-not [string]::IsNullOrWhiteSpace($DistP12)) -or (-not [string]::IsNullOrWhiteSpace($CertPass))
$hasAllCertEnv = (-not [string]::IsNullOrWhiteSpace($AuthorP12)) -and (-not [string]::IsNullOrWhiteSpace($DistP12)) -and (-not [string]::IsNullOrWhiteSpace($CertPass))
if ($hasAnyCertEnv -and -not $hasAllCertEnv) {
    throw "Partial TIZEN_AUTHOR_P12 / TIZEN_DIST_P12 / TIZEN_CERT_PASS environment configuration detected. Set all three variables or unset them."
}

if ($hasAllCertEnv -or $SignWithDefault) {
    if ($SignWithDefault -and -not $hasAllCertEnv) {
        Write-Warning "Using Tizen SDK default test certificates (-SignWithDefault). Not valid for retail Samsung TV boot autostart."
    }
    Write-Host "Signing $OutWgt..." -ForegroundColor Yellow
    $SignProj = Join-Path $PSScriptRoot "sign-wgt.proj"
    # Pass certificate paths/passwords strictly via environment variables (read by sign-wgt.proj), never CLI arguments
    $SignArgs = @("msbuild", $SignProj, "/t:SignWgt", "/p:RootDir=$StageDir", "/p:OutWgt=$OutWgt", "/nologo", "/v:m")
    & dotnet @SignArgs
    if ($LASTEXITCODE -ne 0 -or -not (Test-Path $OutWgt)) {
        throw "Signing WGT failed!"
    }
    $SignState = "Signed"
}
else {
    # Always write POSIX '/' separators in ZIP entries (Windows PowerShell 5.1 CreateFromDirectory writes '\', which Tizen rejects with [118, -19])
    $outZip = [System.IO.Compression.ZipFile]::Open($OutWgt, [System.IO.Compression.ZipArchiveMode]::Create)
    try {
        $stageFiles = Get-ChildItem -Path $StageDir -Recurse -File | Sort-Object FullName
        foreach ($sf in $stageFiles) {
            $entryName = $sf.FullName.Substring($StageDir.Length + 1).Replace("\", "/")
            [System.IO.Compression.ZipFileExtensions]::CreateEntryFromFile($outZip, $sf.FullName, $entryName, [System.IO.Compression.CompressionLevel]::Optimal) | Out-Null
        }
    }
    finally {
        $outZip.Dispose()
    }
    $SignState = "Unsigned (ready for Apps2Samsung Custom WGT)"
}

$Size = (Get-Item $OutWgt).Length
Write-Host "==========================================" -ForegroundColor Green
Write-Host " Build Succeeded!" -ForegroundColor Green
Write-Host " Package: $OutWgt ($Size bytes)" -ForegroundColor Green
Write-Host " Status:  $SignState" -ForegroundColor Green
Write-Host "==========================================" -ForegroundColor Green
