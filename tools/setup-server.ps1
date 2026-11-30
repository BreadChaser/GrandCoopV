# Grand Coop V - Windows Server Setup Script
# Downloads RAGECOOP-V Server (win-x64), installs the Grand Coop V resource,
# and writes friends-only Settings.xml and StoryCoopConfig.json templates.

[CmdletBinding()]
param(
    [string]$ServerDir = "",
    [switch]$Yes
)

$ErrorActionPreference = "Stop"
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12

$RageCoopApiUrl   = "https://api.github.com/repos/RAGECOOP/RAGECOOP-V/releases/latest"
$GrandCoopApiUrl  = "https://api.github.com/repos/BreadChaser/GrandCoopV/releases/latest"
$UserAgent        = "GrandCoopV-Setup"
$ScriptDir        = Split-Path -Parent $MyInvocation.MyCommand.Path
$RepoRoot         = Split-Path -Parent $ScriptDir

$DefaultSettingsXml = @'
<Settings xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance" xmlns:xsd="http://www.w3.org/2001/XMLSchema">
	<Port>4499</Port>
	<MaxPlayers>8</MaxPlayers>
	<MaxLatency>500</MaxLatency>
	<Name>Grand Coop V Server</Name>
	<Website>https://github.com/BreadChaser/GrandCoopV</Website>
	<Description>Private GTA V Story Mode co-op session</Description>
	<GameMode>Story Co-op</GameMode>
	<Language>English</Language>
	<WelcomeMessage>Welcome to Grand Coop V!</WelcomeMessage>
	<AnnounceSelf>false</AnnounceSelf>
	<MasterServer>https://masterserver.ragecoop.com/</MasterServer>
	<LogLevel>0</LogLevel>
	<NpcStreamingDistance>500</NpcStreamingDistance>
	<PlayerStreamingDistance>-1</PlayerStreamingDistance>
	<WeatherTimeSync>true</WeatherTimeSync>
	<AllowedUsernameChars>ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz1234567890-_</AllowedUsernameChars>
	<UseP2P>false</UseP2P>
	<UseZeroTier>false</UseZeroTier>
	<UseVoice>false</UseVoice>
	<ZeroTierNetworkID>8056c2e21c000001</ZeroTierNetworkID>
	<AutoUpdate>false</AutoUpdate>
	<KickGodMode>false</KickGodMode>
	<KickSpamming>false</KickSpamming>
	<SpamLimit>100</SpamLimit>
</Settings>
'@

$DefaultStoryCoopConfigJson = @'
{
  "HostUsername": "",
  "PreferLocalhostHost": true,
  "AutoAssignFirstHost": true,
  "AllowLiveHostSwap": true,
  "DebugTelemetry": false
}
'@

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

function Find-LocalResourcesDir {
    $candidates = @(
        (Join-Path $RepoRoot "Resources"),
        (Join-Path $ScriptDir "Resources"),
        (Join-Path $RepoRoot "dist\Resources")
    )
    foreach ($cand in $candidates) {
        if (Test-Path -LiteralPath (Join-Path $cand "Server\GrandCoopV\GrandCoopV.Server.dll")) {
            return $cand
        }
    }
    return $null
}

function Copy-TreeMerge([string]$SourceDir, [string]$DestDir) {
    $srcFull = [System.IO.Path]::GetFullPath($SourceDir).TrimEnd("\")
    New-Item -ItemType Directory -Path $DestDir -Force | Out-Null
    Get-ChildItem -LiteralPath $srcFull -Recurse -File | ForEach-Object {
        $rel = $_.FullName.Substring($srcFull.Length).TrimStart("\")
        $target = Join-Path $DestDir $rel
        $targetParent = Split-Path -Parent $target
        if (-not (Test-Path -LiteralPath $targetParent)) {
            New-Item -ItemType Directory -Path $targetParent -Force | Out-Null
        }
        Copy-Item -LiteralPath $_.FullName -Destination $target -Force
    }
}

function Write-ConfigIfConfirmed([string]$DestPath, [string]$TemplateFile, [string]$FallbackContent, [string]$Label) {
    $writeIt = $true
    if (Test-Path -LiteralPath $DestPath) {
        if ($Yes) {
            Write-Host "  Keeping existing $Label ($DestPath)" -ForegroundColor DarkYellow
            $writeIt = $false
        } else {
            $ans = Read-Host "$Label already exists at '$DestPath'. Overwrite with template? (y/N)"
            if ($ans -notmatch '^[Yy]') {
                Write-Host "  Keeping existing $Label." -ForegroundColor DarkYellow
                $writeIt = $false
            }
        }
    }

    if ($writeIt) {
        $parent = Split-Path -Parent $DestPath
        if (-not [string]::IsNullOrWhiteSpace($parent)) {
            New-Item -ItemType Directory -Path $parent -Force | Out-Null
        }
        if ((Test-Path -LiteralPath $TemplateFile)) {
            Copy-Item -LiteralPath $TemplateFile -Destination $DestPath -Force
        } else {
            $utf8NoBom = New-Object System.Text.UTF8Encoding($false)
            [System.IO.File]::WriteAllText($DestPath, ($FallbackContent.TrimEnd() + "`n"), $utf8NoBom)
        }
        Write-Host "  Wrote $Label -> $DestPath" -ForegroundColor Green
    }
}

Write-Header "Grand Coop V - Server Setup (Windows)"
Write-Host "Only ONE player needs to run the server."
Write-Host "Friends joining do NOT need to download Grand Coop V separately."

if ([string]::IsNullOrWhiteSpace($ServerDir)) {
    $defaultDir = Join-Path (Get-Location).Path "grandcoopv-server"
    if ($Yes) {
        $ServerDir = $defaultDir
    } else {
        $entered = Read-Host "Target server directory [$defaultDir]"
        if ([string]::IsNullOrWhiteSpace($entered)) {
            $ServerDir = $defaultDir
        } else {
            $ServerDir = $entered.Trim().Trim('"')
        }
    }
} else {
    $ServerDir = $ServerDir.Trim().Trim('"')
}

$ServerDir = [System.IO.Path]::GetFullPath($ServerDir)
New-Item -ItemType Directory -Path $ServerDir -Force | Out-Null
Write-Host "Using server directory: $ServerDir" -ForegroundColor Green

$tempRoot = Join-Path ([System.IO.Path]::GetTempPath()) ("grandcoopv-server-" + [Guid]::NewGuid().ToString("N"))
New-Item -ItemType Directory -Path $tempRoot -Force | Out-Null

try {
    # ------------------------------------------------------------------
    # 1. Download RAGECOOP-V Server (win-x64)
    # ------------------------------------------------------------------
    Write-Step "Downloading latest RAGECOOP-V Server (win-x64)..."
    $rcRelease = Invoke-GitHubReleaseApi $RageCoopApiUrl
    $rcAsset = $rcRelease.assets | Where-Object { $_.name -like "*Server*win-x64*.zip" } | Select-Object -First 1
    if (-not $rcAsset) {
        throw "Could not find a win-x64 Server .zip asset in the latest RAGECOOP-V release."
    }

    Write-Host "  Release: $($rcRelease.tag_name) ($($rcAsset.name))"
    $rcZip = Join-Path $tempRoot $rcAsset.name
    $rcExtract = Join-Path $tempRoot "ragecoop-server"
    Download-File $rcAsset.browser_download_url $rcZip
    Expand-Archive -LiteralPath $rcZip -DestinationPath $rcExtract -Force

    Copy-TreeMerge $rcExtract $ServerDir
    Write-Host "  Installed RAGECOOP-V Server into $ServerDir"

    # ------------------------------------------------------------------
    # 2. Install Grand Coop V Resources/
    # ------------------------------------------------------------------
    Write-Step "Installing Grand Coop V resource..."
    $localResources = Find-LocalResourcesDir
    $destResources = Join-Path $ServerDir "Resources"
    New-Item -ItemType Directory -Path $destResources -Force | Out-Null

    if ($localResources) {
        Write-Host "  Using local Resources from: $localResources"
        Copy-TreeMerge $localResources $destResources
    } else {
        Write-Host "  Fetching latest Grand Coop V release from GitHub..."
        $gcRelease = Invoke-GitHubReleaseApi $GrandCoopApiUrl
        $gcAsset = $gcRelease.assets | Where-Object { $_.name -like "GrandCoopV*.zip" } | Select-Object -First 1
        if (-not $gcAsset) {
            $gcAsset = $gcRelease.assets | Where-Object { $_.name -like "*.zip" } | Select-Object -First 1
        }
        if (-not $gcAsset) {
            throw "Could not find a .zip asset in the latest GrandCoopV release."
        }

        Write-Host "  Release: $($gcRelease.tag_name) ($($gcAsset.name))"
        $gcZip = Join-Path $tempRoot $gcAsset.name
        $gcExtract = Join-Path $tempRoot "grandcoopv"
        Download-File $gcAsset.browser_download_url $gcZip
        Expand-Archive -LiteralPath $gcZip -DestinationPath $gcExtract -Force

        $extractedRes = Join-Path $gcExtract "Resources"
        if (-not (Test-Path -LiteralPath $extractedRes)) {
            $foundRes = Get-ChildItem -LiteralPath $gcExtract -Directory -Recurse | Where-Object { $_.Name -eq "Resources" } | Select-Object -First 1
            if ($foundRes) {
                $extractedRes = $foundRes.FullName
            }
        }
        if (-not (Test-Path -LiteralPath $extractedRes)) {
            throw "Could not locate Resources/ inside downloaded GrandCoopV archive."
        }

        Copy-TreeMerge $extractedRes $destResources
    }
    Write-Host "  Installed Grand Coop V into $destResources"

    # ------------------------------------------------------------------
    # 3. Write Friends-Only Config Templates (non-destructive)
    # ------------------------------------------------------------------
    Write-Step "Writing friends-only server configs..."
    $tplSettings = Join-Path $RepoRoot "server-template\Settings.xml"
    $tplStoryCfg = Join-Path $RepoRoot "server-template\StoryCoopConfig.json"

    Write-ConfigIfConfirmed `
        -DestPath (Join-Path $ServerDir "Settings.xml") `
        -TemplateFile $tplSettings `
        -FallbackContent $DefaultSettingsXml `
        -Label "Settings.xml"

    Write-ConfigIfConfirmed `
        -DestPath (Join-Path $ServerDir "Resources\Server\data\GrandCoopV\StoryCoopConfig.json") `
        -TemplateFile $tplStoryCfg `
        -FallbackContent $DefaultStoryCoopConfigJson `
        -Label "StoryCoopConfig.json"
}
finally {
    if (Test-Path -LiteralPath $tempRoot) {
        Remove-Item -LiteralPath $tempRoot -Recurse -Force -ErrorAction SilentlyContinue
    }
}

# ----------------------------------------------------------------------
# 4. Verification Checklist
# ----------------------------------------------------------------------
Write-Header "Verification Checklist ($ServerDir)"

$clientDll = Get-ChildItem -LiteralPath (Join-Path $ServerDir "Resources\Client\GrandCoopV") -Filter "GrandCoopV_Client_*.dll" -ErrorAction SilentlyContinue | Select-Object -First 1

$checks = @(
    @{ Label = "RageCoop.Server.exe";                                        Ok = (Test-Path -LiteralPath (Join-Path $ServerDir "RageCoop.Server.exe")) },
    @{ Label = "Settings.xml (AnnounceSelf=false, KickGodMode=false)";       Ok = (Test-Path -LiteralPath (Join-Path $ServerDir "Settings.xml")) },
    @{ Label = "Resources\Server\GrandCoopV\GrandCoopV.Server.dll";          Ok = (Test-Path -LiteralPath (Join-Path $ServerDir "Resources\Server\GrandCoopV\GrandCoopV.Server.dll")) },
    @{ Label = "Resources\Server\data\GrandCoopV\StoryCoopConfig.json";      Ok = (Test-Path -LiteralPath (Join-Path $ServerDir "Resources\Server\data\GrandCoopV\StoryCoopConfig.json")) },
    @{ Label = "Resources\Client\GrandCoopV\GrandCoopV_Client_*.dll";        Ok = ($null -ne $clientDll) }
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

# ----------------------------------------------------------------------
# 5. Next Steps & Friends-Only Reminder
# ----------------------------------------------------------------------
Write-Step "Next steps"
Write-Host "  1. Start the server:"
Write-Host "       cd `"$ServerDir`"" -ForegroundColor Cyan
Write-Host "       .\RageCoop.Server.exe" -ForegroundColor Cyan
Write-Host "     Look for 'Loaded 2 script(s)' in the console."
Write-Host ""
Write-Host "  2. Let friends connect (pick one):"
Write-Host "     - Port forwarding: forward UDP port 4499 on your router and allow UDP 4499"
Write-Host "       through Windows Firewall, then share <your-public-ip>:4499."
Write-Host "     - Mesh VPN (no router config): install Tailscale or ZeroTier on everyone's PC"
Write-Host "       and connect via <vpn-ip>:4499."
Write-Host "     - Connecting from the same PC as the server: 127.0.0.1:4499"
Write-Host ""
Write-Host "  [SECURITY REMINDER - FRIENDS ONLY]" -ForegroundColor Yellow
Write-Host "  Grand Coop V is built for private co-op sessions with trusted friends."
Write-Host "  There is no authentication, no anti-cheat, and no permission system --"
Write-Host "  any connected player can claim Host, trigger sync/teleport events, or"
Write-Host "  overwrite profiles by username. Keep <AnnounceSelf>false</AnnounceSelf>"
Write-Host "  in Settings.xml and only share your IP/VPN with people you trust."
