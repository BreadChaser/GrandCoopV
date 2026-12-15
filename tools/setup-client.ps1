# Grand Coop V - Windows Client Setup Script
# Installs ScriptHookVDotNet (v3.7.0 Nightly) and RAGECOOP-V Client into your
# GTA V Legacy folder, then verifies every required file.

[CmdletBinding()]
param(
    [string]$GameDir = "",
    [switch]$Yes
)

$ErrorActionPreference = "Stop"
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12

$ShvdnApiUrl     = "https://api.github.com/repos/scripthookvdotnet/scripthookvdotnet-nightly/releases/latest"
# Tested client: official 1.5.12.x plus fixes for current game and ScriptHookVDotNet builds.
$RageCoopApiUrl  = "https://api.github.com/repos/Draythianna/RAGECOOP-V/releases/tags/Legacy"
$ScriptHookVUrl  = "http://www.dev-c.com/gtav/scripthookv/"
$UserAgent       = "GrandCoopV-Setup"

function Write-Header([string]$Text) {
    Write-Host ""
    Write-Host "============================================================" -ForegroundColor Cyan
    Write-Host "  $Text" -ForegroundColor Cyan
    Write-Host "============================================================" -ForegroundColor Cyan
}

function Write-Step([string]$Text) {
    Write-Host ""
    Write-Host "==> $Text" -ForegroundColor Yellow
}

function Get-SteamLibraryFolders {
    $steamRoots = New-Object System.Collections.Generic.List[string]

    $regChecks = @(
        @{ Path = "HKCU:\Software\Valve\Steam"; Name = "SteamPath" },
        @{ Path = "HKLM:\SOFTWARE\WOW6432Node\Valve\Steam"; Name = "InstallPath" },
        @{ Path = "HKLM:\SOFTWARE\Valve\Steam"; Name = "InstallPath" }
    )

    foreach ($check in $regChecks) {
        try {
            if (Test-Path -LiteralPath $check.Path) {
                $val = (Get-ItemProperty -LiteralPath $check.Path -Name $check.Name -ErrorAction SilentlyContinue).$($check.Name)
                if (-not [string]::IsNullOrWhiteSpace($val)) {
                    $normalized = $val.Replace("/", "\").TrimEnd("\")
                    if ((Test-Path -LiteralPath $normalized) -and (-not $steamRoots.Contains($normalized))) {
                        $steamRoots.Add($normalized)
                    }
                }
            }
        } catch {
            # Ignore unreadable registry keys
        }
    }

    $libraries = New-Object System.Collections.Generic.List[string]
    foreach ($root in $steamRoots) {
        if (-not $libraries.Contains($root)) {
            $libraries.Add($root)
        }
        $vdfPath = Join-Path $root "steamapps\libraryfolders.vdf"
        if (Test-Path -LiteralPath $vdfPath) {
            try {
                $content = Get-Content -LiteralPath $vdfPath -Raw -ErrorAction SilentlyContinue
                $matches = [regex]::Matches($content, '"path"\s+"([^"]+)"')
                foreach ($m in $matches) {
                    $libPath = $m.Groups[1].Value.Replace("\\", "\").Replace("/", "\").TrimEnd("\")
                    if ((Test-Path -LiteralPath $libPath) -and (-not $libraries.Contains($libPath))) {
                        $libraries.Add($libPath)
                    }
                }
            } catch {
                # Ignore malformed VDF
            }
        }
    }

    return $libraries
}

function Find-GtaVLegacyDir {
    $candidates = New-Object System.Collections.Generic.List[string]

    foreach ($lib in (Get-SteamLibraryFolders)) {
        $p = Join-Path $lib "steamapps\common\Grand Theft Auto V"
        if (-not $candidates.Contains($p)) { $candidates.Add($p) }
    }

    $defaults = @(
        "C:\Program Files (x86)\Steam\steamapps\common\Grand Theft Auto V",
        "C:\Program Files\Steam\steamapps\common\Grand Theft Auto V",
        "D:\SteamLibrary\steamapps\common\Grand Theft Auto V",
        "E:\SteamLibrary\steamapps\common\Grand Theft Auto V",
        "C:\Program Files\Epic Games\GTAV",
        "D:\Epic Games\GTAV",
        "C:\Program Files\Rockstar Games\Grand Theft Auto V",
        "D:\Games\Grand Theft Auto V"
    )
    foreach ($p in $defaults) {
        if (-not $candidates.Contains($p)) { $candidates.Add($p) }
    }

    foreach ($dir in $candidates) {
        if ((Test-Path -LiteralPath $dir) -and (Test-Path -LiteralPath (Join-Path $dir "GTA5.exe"))) {
            return $dir
        }
    }

    return $null
}

function Find-GtaVEnhancedOnly {
    foreach ($lib in (Get-SteamLibraryFolders)) {
        $p = Join-Path $lib "steamapps\common\Grand Theft Auto V Enhanced"
        if (Test-Path -LiteralPath (Join-Path $p "GTA5_Enhanced.exe")) {
            return $p
        }
    }
    return $null
}

function Invoke-GitHubReleaseApi([string]$Url) {
    $headers = @{
        "User-Agent" = $UserAgent
        "Accept"     = "application/vnd.github+json"
    }
    return Invoke-RestMethod -Uri $Url -Headers $headers -Method Get
}

function Download-File([string]$Url, [string]$OutFile) {
    $headers = @{ "User-Agent" = $UserAgent }
    Invoke-WebRequest -Uri $Url -OutFile $OutFile -Headers $headers -UseBasicParsing
}

function Resolve-TargetGameDir {
    if (-not [string]::IsNullOrWhiteSpace($GameDir)) {
        return $GameDir.Trim().Trim('"')
    }

    $detected = Find-GtaVLegacyDir
    if ($detected) {
        Write-Host "Detected GTA V Legacy folder:" -ForegroundColor Green
        Write-Host "  $detected"
        if ($Yes) {
            return $detected
        }
        $inputPath = Read-Host "Press Enter to use this folder, or paste another GTA V Legacy path"
        if ([string]::IsNullOrWhiteSpace($inputPath)) {
            return $detected
        }
        return $inputPath.Trim().Trim('"')
    }

    $enhanced = Find-GtaVEnhancedOnly
    if ($enhanced) {
        Write-Host ""
        Write-Host "[WARNING] Found GTA V Enhanced at:" -ForegroundColor Red
        Write-Host "  $enhanced" -ForegroundColor Red
        Write-Host "GTA V Enhanced is NOT supported by ScriptHookVDotNet3 or RAGECOOP-V." -ForegroundColor Red
        Write-Host "Install 'Grand Theft Auto V Legacy' (the version with GTA5.exe) to play Grand Coop V." -ForegroundColor Yellow
        Write-Host ""
    } else {
        Write-Host "Could not auto-detect your GTA V Legacy folder." -ForegroundColor Yellow
    }

    if ($Yes) {
        throw "GTA V Legacy folder not found. Re-run with -GameDir '<path to Grand Theft Auto V>'."
    }

    $entered = Read-Host "Enter the full path to your GTA V Legacy folder (containing GTA5.exe)"
    if ([string]::IsNullOrWhiteSpace($entered)) {
        throw "No GTA V folder provided. Aborting."
    }
    return $entered.Trim().Trim('"')
}

Write-Header "Grand Coop V - Client Setup (Windows)"
Write-Host "This sets up ScriptHookVDotNet (v3.7.0 Nightly) and RAGECOOP-V Client."
Write-Host "Friends joining a server do not need Grand Coop V files locally;"
Write-Host "RAGECOOP-V downloads the client script automatically on connect."

$targetDir = Resolve-TargetGameDir

if (-not (Test-Path -LiteralPath $targetDir)) {
    throw "Directory does not exist: $targetDir"
}

$hasLegacyExe   = Test-Path -LiteralPath (Join-Path $targetDir "GTA5.exe")
$hasEnhancedExe = Test-Path -LiteralPath (Join-Path $targetDir "GTA5_Enhanced.exe")

if ($hasEnhancedExe -and (-not $hasLegacyExe)) {
    Write-Host ""
    Write-Host "[ERROR] Detected GTA5_Enhanced.exe instead of GTA5.exe!" -ForegroundColor Red
    Write-Host "GTA V Enhanced is NOT supported by ScriptHookVDotNet3 or RAGECOOP-V." -ForegroundColor Red
    Write-Host "Please select your 'Grand Theft Auto V' (Legacy) installation instead." -ForegroundColor Yellow
    exit 1
}

if (-not $hasLegacyExe) {
    Write-Host ""
    Write-Host "[WARNING] GTA5.exe was not found in: $targetDir" -ForegroundColor Yellow
    if (-not $Yes) {
        $confirm = Read-Host "Continue anyway? (y/N)"
        if ($confirm -notmatch '^[Yy]') {
            Write-Host "Cancelled."
            exit 1
        }
    }
}

$tempRoot = Join-Path ([System.IO.Path]::GetTempPath()) ("grandcoopv-client-" + [Guid]::NewGuid().ToString("N"))
New-Item -ItemType Directory -Path $tempRoot -Force | Out-Null

try {
    # ------------------------------------------------------------------
    # 1. ScriptHookVDotNet v3.7.0 Nightly
    # ------------------------------------------------------------------
    Write-Step "Downloading latest ScriptHookVDotNet v3.7.0 Nightly..."
    $shvdnRelease = Invoke-GitHubReleaseApi $ShvdnApiUrl
    $shvdnAsset = $shvdnRelease.assets | Where-Object { $_.name -like "*.zip" } | Select-Object -First 1
    if (-not $shvdnAsset) {
        throw "Could not find a .zip asset in the latest ScriptHookVDotNet nightly release."
    }

    Write-Host "  Release: $($shvdnRelease.tag_name) ($($shvdnAsset.name))"
    $shvdnZip = Join-Path $tempRoot $shvdnAsset.name
    $shvdnExtract = Join-Path $tempRoot "shvdn"
    Download-File $shvdnAsset.browser_download_url $shvdnZip
    Expand-Archive -LiteralPath $shvdnZip -DestinationPath $shvdnExtract -Force

    # Copy all root .asi, .dll, and .ini files (handles both Loader.asi + .dll and older .asi layouts)
    $shvdnFiles = Get-ChildItem -LiteralPath $shvdnExtract -File | Where-Object {
        $_.Extension -in @(".asi", ".dll", ".ini")
    }
    if ($shvdnFiles.Count -eq 0) {
        throw "Unexpected ScriptHookVDotNet archive layout (no .asi/.dll/.ini files found at root)."
    }

    $installedLoaderAsi = $false
    foreach ($f in $shvdnFiles) {
        Copy-Item -LiteralPath $f.FullName -Destination (Join-Path $targetDir $f.Name) -Force
        Write-Host "  Installed $($f.Name)"
        if ($f.Name -eq "ScriptHookVDotNet-Loader.asi") {
            $installedLoaderAsi = $true
        }
    }

    # Avoid stale dual-loader conflict when upgrading from older SHVDN builds
    if ($installedLoaderAsi) {
        $oldAsi = Join-Path $targetDir "ScriptHookVDotNet.asi"
        if (Test-Path -LiteralPath $oldAsi) {
            Remove-Item -LiteralPath $oldAsi -Force
            Write-Host "  Removed stale ScriptHookVDotNet.asi (replaced by ScriptHookVDotNet-Loader.asi)" -ForegroundColor DarkYellow
        }
    }

    # ------------------------------------------------------------------
    # 2. RAGECOOP-V Client
    # ------------------------------------------------------------------
    Write-Step "Downloading latest RAGECOOP-V Client..."
    $rcRelease = Invoke-GitHubReleaseApi $RageCoopApiUrl
    $rcAsset = $rcRelease.assets | Where-Object { $_.name -like "Legacy_RageCOOP-V-dev-nightly-*.zip" } | Select-Object -First 1
    if (-not $rcAsset) {
        throw "Could not find a Client .zip asset in the latest RAGECOOP-V release."
    }

    Write-Host "  Release: $($rcRelease.tag_name) ($($rcAsset.name))"
    $rcZip = Join-Path $tempRoot $rcAsset.name
    $rcExtract = Join-Path $tempRoot "ragecoop-client"
    Download-File $rcAsset.browser_download_url $rcZip
    Expand-Archive -LiteralPath $rcZip -DestinationPath $rcExtract -Force

    $rcDest = Join-Path $targetDir "scripts\RageCoop"
    New-Item -ItemType Directory -Path $rcDest -Force | Out-Null

    # Handle archives that wrap contents in Client/Scripts/RageCoop/, scripts/RageCoop/ or RageCoop/
    $rcSource = $rcExtract
    $bundledRc = Join-Path $rcExtract "Client\Scripts\RageCoop"
    $nestedScriptsRc = Join-Path $rcExtract "scripts\RageCoop"
    $nestedRc = Join-Path $rcExtract "RageCoop"
    if (Test-Path -LiteralPath $bundledRc) {
        $rcSource = $bundledRc
    } elseif (Test-Path -LiteralPath $nestedScriptsRc) {
        $rcSource = $nestedScriptsRc
    } elseif (Test-Path -LiteralPath $nestedRc) {
        $rcSource = $nestedRc
    }

    $rcSrcFull = [System.IO.Path]::GetFullPath($rcSource).TrimEnd("\")
    Get-ChildItem -LiteralPath $rcSrcFull -Recurse -File | ForEach-Object {
        if ($_.Name -like "RageCoop.Client.Installer*") {
            return
        }
        $rel = $_.FullName.Substring($rcSrcFull.Length).TrimStart("\")
        $target = Join-Path $rcDest $rel
        $targetParent = Split-Path -Parent $target
        if (-not (Test-Path -LiteralPath $targetParent)) {
            New-Item -ItemType Directory -Path $targetParent -Force | Out-Null
        }
        Copy-Item -LiteralPath $_.FullName -Destination $target -Force
    }
    Write-Host "  Installed RAGECOOP-V Client into scripts\RageCoop\"
}
finally {
    if (Test-Path -LiteralPath $tempRoot) {
        Remove-Item -LiteralPath $tempRoot -Recurse -Force -ErrorAction SilentlyContinue
    }
}

# ----------------------------------------------------------------------
# 3. Check ScriptHookV (manual download required by license)
# ----------------------------------------------------------------------
Write-Step "Checking ScriptHookV..."
$hasDinput = Test-Path -LiteralPath (Join-Path $targetDir "dinput8.dll")
$hasShv    = Test-Path -LiteralPath (Join-Path $targetDir "ScriptHookV.dll")

if ($hasDinput -and $hasShv) {
    Write-Host "  dinput8.dll and ScriptHookV.dll are already present." -ForegroundColor Green
} else {
    Write-Host ""
    Write-Host "ScriptHookV cannot be bundled directly and must be downloaded from its official site:" -ForegroundColor Yellow
    Write-Host "  $ScriptHookVUrl" -ForegroundColor Cyan
    Write-Host ""
    Write-Host "Download the zip, open its bin\ folder, and copy ONLY these 2 files into:"
    Write-Host "  $targetDir" -ForegroundColor White
    Write-Host "    - dinput8.dll"
    Write-Host "    - ScriptHookV.dll"
    Write-Host "  (Skip NativeTrainer.asi.)"

    if (-not $Yes) {
        $openPage = Read-Host "Open $ScriptHookVUrl in your browser now? (Y/n)"
        if ([string]::IsNullOrWhiteSpace($openPage) -or ($openPage -match '^[Yy]')) {
            try {
                Start-Process $ScriptHookVUrl
            } catch {
                Write-Host "Could not open browser automatically. Please visit the URL above." -ForegroundColor Yellow
            }
        }
    }
}

# ----------------------------------------------------------------------
# 4. BattlEye & Launch Options Reminder
# ----------------------------------------------------------------------
Write-Step "Important launch settings"
Write-Host "  1. Rockstar Games Launcher -> Settings -> General -> uncheck BattlEye."
Write-Host "  2. Steam -> Grand Theft Auto V Legacy -> Properties -> Launch Options:"
Write-Host "       -nobattleye" -ForegroundColor Cyan
Write-Host "  3. NEVER launch GTA Online with ScriptHookV or RAGECOOP-V installed." -ForegroundColor Red
Write-Host "     Always boot into Story Mode only."

# ----------------------------------------------------------------------
# 5. Final Verification Checklist
# ----------------------------------------------------------------------
Write-Header "Verification Checklist ($targetDir)"

$hasShvdnLoader = (
    ((Test-Path -LiteralPath (Join-Path $targetDir "ScriptHookVDotNet-Loader.asi")) -and
     (Test-Path -LiteralPath (Join-Path $targetDir "ScriptHookVDotNet.dll"))) -or
    (Test-Path -LiteralPath (Join-Path $targetDir "ScriptHookVDotNet.asi"))
)

$checks = @(
    @{ Label = "GTA5.exe (GTA V Legacy)";                          Ok = (Test-Path -LiteralPath (Join-Path $targetDir "GTA5.exe")) },
    @{ Label = "dinput8.dll (from ScriptHookV bin\)";              Ok = (Test-Path -LiteralPath (Join-Path $targetDir "dinput8.dll")) },
    @{ Label = "ScriptHookV.dll (from ScriptHookV bin\)";          Ok = (Test-Path -LiteralPath (Join-Path $targetDir "ScriptHookV.dll")) },
    @{ Label = "ScriptHookVDotNet Loader (.asi + core .dll)";      Ok = $hasShvdnLoader },
    @{ Label = "ScriptHookVDotNet2.dll";                           Ok = (Test-Path -LiteralPath (Join-Path $targetDir "ScriptHookVDotNet2.dll")) },
    @{ Label = "ScriptHookVDotNet3.dll";                           Ok = (Test-Path -LiteralPath (Join-Path $targetDir "ScriptHookVDotNet3.dll")) },
    @{ Label = "ScriptHookVDotNet.ini";                            Ok = (Test-Path -LiteralPath (Join-Path $targetDir "ScriptHookVDotNet.ini")) },
    @{ Label = "scripts\RageCoop\RageCoop.Client.dll";             Ok = (Test-Path -LiteralPath (Join-Path $targetDir "scripts\RageCoop\RageCoop.Client.dll")) },
    @{ Label = "scripts\RageCoop\RageCoop.Core.dll";               Ok = (Test-Path -LiteralPath (Join-Path $targetDir "scripts\RageCoop\RageCoop.Core.dll")) }
)

$missingCount = 0
foreach ($item in $checks) {
    if ($item.Ok) {
        Write-Host ("  [OK]      " + $item.Label) -ForegroundColor Green
    } else {
        Write-Host ("  [MISSING] " + $item.Label) -ForegroundColor Red
        $missingCount++
    }
}

Write-Host ""
if ($missingCount -eq 0) {
    Write-Host "All client files are in place! Launch GTA V Legacy into Story Mode and press F9 to connect." -ForegroundColor Green
} else {
    Write-Host "$missingCount required item(s) still missing (see [MISSING] lines above)." -ForegroundColor Yellow
    Write-Host "Once added, launch GTA V Legacy into Story Mode and press F9 to verify RAGECOOP-V loads."
}
