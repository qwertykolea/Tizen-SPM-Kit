<#
.SYNOPSIS
    Deploys Tizen SPM Kit directly to a Samsung Smart TV on the network.
.DESCRIPTION
    Uses SDB (Smart Development Bridge) to connect over Wi-Fi / LAN, install the WGT package, and execute it.
.PARAMETER TvIp
    The IP address of the Samsung Smart TV (e.g. 192.168.1.120).
.PARAMETER SdbPath
    Optional custom path to sdb.exe.
#>

[CmdletBinding()]
param(
    [Parameter(Position = 0)]
    [string]$TvIp = $env:TIZEN_TV_IP,

    [int]$Port = 26101,

    [string]$SdbPath = ""
)

$ErrorActionPreference = "Stop"

$ExpectedSdbZipSha256 = "829C504DB12CE3E9A598A457762A030D606836CEC916C45438623618FC94333C"

$RepoRoot = Split-Path -Parent $PSScriptRoot
$DistDir = Join-Path $RepoRoot "dist"
$WgtPath = Get-ChildItem -Path $DistDir -Filter "TizenSpmKit_*.wgt" -ErrorAction SilentlyContinue | Sort-Object LastWriteTime -Descending | Select-Object -First 1 -ExpandProperty FullName

if ([string]::IsNullOrEmpty($SdbPath)) {
    $BundledSdb = Join-Path $RepoRoot "tools\sdb\sdb.exe"
    if (-not (Test-Path $BundledSdb)) {
        Write-Host "SDB not found. Downloading official standalone SDB binary..." -ForegroundColor Yellow
        $ToolsDir = Join-Path $RepoRoot "tools\sdb"
        New-Item -ItemType Directory -Path $ToolsDir -Force | Out-Null
        $ZipPath = Join-Path $ToolsDir "sdb.zip"

        $DownloadUrl = "https://download.tizen.org/sdk/tizenstudio/official/binary/sdb_4.2.36_windows-64.zip"
        Invoke-WebRequest -Uri $DownloadUrl -OutFile $ZipPath -UseBasicParsing

        $actualHash = (Get-FileHash -Path $ZipPath -Algorithm SHA256).Hash
        if ($actualHash -ne $ExpectedSdbZipSha256) {
            Remove-Item $ZipPath -Force -ErrorAction SilentlyContinue
            throw "SHA-256 verification failed for sdb_4.2.36_windows-64.zip! Expected $ExpectedSdbZipSha256, got $actualHash."
        }

        Expand-Archive -Path $ZipPath -DestinationPath $ToolsDir -Force
        Remove-Item $ZipPath -Force

        # Move binaries from data\tools if nested
        $NestedTools = Join-Path $ToolsDir "data\tools"
        if (Test-Path $NestedTools) {
            Get-ChildItem -Path $NestedTools | Move-Item -Destination $ToolsDir -Force
            Remove-Item (Join-Path $ToolsDir "data") -Recurse -Force
        }
    }

    if (Test-Path $BundledSdb) {
        $SdbPath = $BundledSdb
    } else {
        $SdbPath = "sdb"
    }
}

if (-not $WgtPath -or -not (Test-Path $WgtPath)) {
    Write-Host "WGT not found in dist/. Building now..." -ForegroundColor Yellow
    & (Join-Path $PSScriptRoot "build.ps1") -Configuration "Release"
    $WgtPath = Get-ChildItem -Path $DistDir -Filter "TizenSpmKit_*.wgt" | Sort-Object LastWriteTime -Descending | Select-Object -First 1 -ExpandProperty FullName
}

if ([string]::IsNullOrWhiteSpace($TvIp)) {
    $connectedLine = & $SdbPath devices 2>$null | Where-Object { $_ -match '(\d+\.\d+\.\d+\.\d+):(\d+)' } | Select-Object -First 1
    if ($connectedLine -match '(\d+\.\d+\.\d+\.\d+)') {
        $TvIp = $Matches[1]
        Write-Host "Auto-detected connected TV at $TvIp" -ForegroundColor Green
    }
}

if ([string]::IsNullOrWhiteSpace($TvIp)) {
    throw "Samsung TV IP address not specified. Please pass -TvIp <IP> or set TIZEN_TV_IP environment variable."
}

$TargetSerial = "${TvIp}:${Port}"

Write-Host "==========================================" -ForegroundColor Cyan
Write-Host " Deploying to Samsung Smart TV at $TvIp" -ForegroundColor Cyan
Write-Host "==========================================" -ForegroundColor Cyan

# 0. Pre-flight check via Samsung REST API (:8001/api/v2/)
try {
    $apiInfo = Invoke-RestMethod -Uri "http://${TvIp}:8001/api/v2/" -TimeoutSec 2 -ErrorAction SilentlyContinue
    if ($apiInfo -and $apiInfo.device) {
        $d = $apiInfo.device
        Write-Host "TV Info: $($d.name) ($($d.modelName)) | DevMode: $($d.developerMode) | HostIP: $($d.developerIP)" -ForegroundColor DarkCyan
        if ($d.developerMode -eq "0") {
            Write-Warning "Developer Mode appears to be OFF on the TV! SDB connection may fail."
        }
    }
} catch { }

# 1. Connect SDB
Write-Host "[1/3] Connecting to TV via SDB ($TargetSerial)..." -ForegroundColor Yellow
$connectOut = (& $SdbPath connect $TargetSerial 2>&1 | Out-String).Trim()
if ($LASTEXITCODE -ne 0 -or $connectOut -match 'error:|failed to connect') {
    throw "SDB connect to $TargetSerial failed: $connectOut"
}
Write-Host $connectOut
Start-Sleep -Seconds 1

# Best-effort DUID read with retries (Samsung sdbd occasionally drops first 0 getduid)
for ($duidTry = 1; $duidTry -le 3; $duidTry++) {
    $duidOut = (& $SdbPath -s $TargetSerial shell 0 getduid 2>$null | Out-String).Trim()
    if (-not [string]::IsNullOrWhiteSpace($duidOut) -and $duidOut -notmatch 'error|closed') {
        Write-Host "TV DUID: $duidOut" -ForegroundColor DarkGray
        break
    }
    if ($duidTry -lt 3) { Start-Sleep -Milliseconds 500 }
}

# Optional: Close previously running instances to allow clean overwrite
try {
    & $SdbPath -s $TargetSerial shell 0 was_kill tizenspmkt.SpmService 2>$null
    & $SdbPath -s $TargetSerial shell 0 was_kill tizenspmkt.SpmServiceUi 2>$null
    Start-Sleep -Seconds 1
} catch { }

# 2. Push & Install WGT
Write-Host "[2/3] Pushing & Installing $WgtPath..." -ForegroundColor Yellow
$prevEap = $ErrorActionPreference
$ErrorActionPreference = "Continue"
& $SdbPath -s $TargetSerial push "$WgtPath" "/home/owner/share/tmp/sdk_tools/TizenSpmKit.wgt"
$pushExit = $LASTEXITCODE
if ($pushExit -ne 0) {
    $ErrorActionPreference = $prevEap
    throw "SDB push failed with exit code $pushExit."
}
$installOut = (& $SdbPath -s $TargetSerial shell "0 vd_appinstall tizenspmkt.SpmServiceUi /home/owner/share/tmp/sdk_tools/TizenSpmKit.wgt" 2>&1 | Out-String)
$installExit = $LASTEXITCODE
$ErrorActionPreference = $prevEap
Write-Host $installOut
if ($installExit -ne 0 -or $installOut -match 'failed\[') {
    if ($installOut -match 'failed\[116\b|\[116,|err(?:or)?[:\s]+116\b') { throw "Install failed [116]: Insufficient storage space on TV." }
    elseif ($installOut -match '118012|118,\s*-12') { throw "Install failed [118012 / 118,-12]: Unsigned or mismatched certificate. Sign TizenSpmKit.wgt via Apps2Samsung (Custom WGT) or set TIZEN_AUTHOR_P12/TIZEN_DIST_P12/TIZEN_CERT_PASS." }
    elseif ($installOut -match '118,\s*-4') { throw "Install failed [118,-4]: Operation not allowed (API version or privilege mismatch)." }
    elseif ($installOut -match '118,\s*-19|118019') { throw "Install failed [118,-19]: Manifest parse error." }
    elseif ($installOut -match '118,\s*-22|118022') { throw "Install failed [118,-22]: Security manager rejected package ID." }
    else { throw "Install failed. Make sure TizenSpmKit.wgt is signed for this TV DUID (or install via Apps2Samsung Custom WGT)." }
}

# 3. Launch App
Write-Host "[3/3] Launching tizenspmkt.SpmServiceUi..." -ForegroundColor Yellow
& $SdbPath -s $TargetSerial shell 0 was_execute tizenspmkt.SpmServiceUi
if ($LASTEXITCODE -ne 0) {
    throw "Failed to launch tizenspmkt.SpmServiceUi (exit code $LASTEXITCODE)."
}

# 4. Synchronize genuine hardware Serial Number from UPnP
try {
    $detectedSn = $null
    foreach ($upnpEndpoint in @("9110/ip_control", "9197/dmr", "7676/smp_2_")) {
        try {
            $resp = Invoke-WebRequest -Uri "http://${TvIp}:${upnpEndpoint}" -TimeoutSec 2 -UseBasicParsing -ErrorAction SilentlyContinue
            if ($resp -and $resp.Content -match '<serialNumber>([^<]+)</serialNumber>') {
                $cand = $Matches[1].Trim()
                if ($cand -and $cand -ne "20090804RCR") {
                    $detectedSn = $cand
                    break
                }
            }
        } catch { }
    }
    if ($detectedSn) {
        if ($detectedSn -and $detectedSn -ne "20090804RCR") {
            for ($attempt = 0; $attempt -lt 10; $attempt++) {
                Start-Sleep -Milliseconds 500
                $status = Invoke-RestMethod -Uri "http://${TvIp}:8088/api/status" -TimeoutSec 1 -ErrorAction SilentlyContinue
                if ($status -and $status.isRunning) {
                    Invoke-RestMethod -Uri "http://${TvIp}:8088/api/telemetry/serial" -Method Post -Body $detectedSn -TimeoutSec 2 -ErrorAction SilentlyContinue | Out-Null
                    Write-Host "Auto-synchronized genuine hardware Serial Number: $detectedSn" -ForegroundColor Green
                    break
                }
            }
        }
    }
} catch { }

Write-Host "==========================================" -ForegroundColor Green
Write-Host " Deployment completed!" -ForegroundColor Green
Write-Host "==========================================" -ForegroundColor Green
