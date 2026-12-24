$ErrorActionPreference = 'Stop'
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12

function Normalize-AugName([string]$s) {
    if ([string]::IsNullOrWhiteSpace($s)) { return '' }
    return ($s -replace '[\s：:!！·•・。.,，、；;“”"''‘’（）()【】\[\]—\-_]', '').ToUpperInvariant()
}

$rootDir = Split-Path $PSScriptRoot -Parent
$augPath = Join-Path $rootDir 'data\catalog\augments.json'
$heroBundlePath = Join-Path $rootDir 'data\catalog\hero_augments_bundle.json'

$wc = New-Object System.Net.WebClient
$wc.Encoding = [System.Text.Encoding]::UTF8
$wc.Headers.Add('User-Agent', 'Mozilla/5.0')

$ver = $wc.DownloadString('https://data.aramkit.cn/data/versions.json') | ConvertFrom-Json
$latest = $ver.versions[0]
$baseStats = "https://data.aramkit.cn/$($latest.dataPath.Trim('/'))/stats/all"
$resUrl = "https://data.aramkit.cn/$($latest.resourcePath.Trim('/'))/zh-CN/resources/augments.json"

Write-Output "Fetching ARAMKit v$($latest.version) ($($latest.dataDate))..."
$augRank = ($wc.DownloadString("$baseStats/augment-rankings.json") | ConvertFrom-Json).all
$resAugs = $wc.DownloadString($resUrl) | ConvertFrom-Json

$rankById = @{}
foreach ($r in $augRank) {
    $rankById["$($r.id)"] = $r
}

$augWrap = Get-Content $augPath -Raw -Encoding UTF8 | ConvertFrom-Json
$heroBundle = Get-Content $heroBundlePath -Raw -Encoding UTF8 | ConvertFrom-Json

# Compute game-weighted global winrate/pickrate from 173-hero bundle as fallback (covers 3170/3171/3172/3173 etc.)
$weightedById = @{}
foreach ($hp in $heroBundle.heroAugments.PSObject.Properties) {
    foreach ($ep in $hp.Value.PSObject.Properties) {
        $aid = $ep.Name
        $wr = [double]$ep.Value[0]
        $pr = [double]$ep.Value[1]
        $g = [double]$ep.Value[2]
        if ($g -le 0) { continue }
        if (-not $weightedById.ContainsKey($aid)) {
            $weightedById[$aid] = @{ wSum = 0.0; pSum = 0.0; gSum = 0.0 }
        }
        $weightedById[$aid].wSum += $wr * $g
        $weightedById[$aid].pSum += $pr * $g
        $weightedById[$aid].gSum += $g
    }
}

$globalByNorm = @{}
foreach ($p in $resAugs.PSObject.Properties) {
    $id = $p.Name
    $name = [string]$p.Value.name
    $norm = Normalize-AugName $name
    if (-not $norm) { continue }

    if ($rankById.ContainsKey($id)) {
        $r = $rankById[$id]
        $wrPct = [Math]::Round([double]$r.winRate * 100.0, 1)
        $prPct = [Math]::Round([double]$r.pickRate * 100.0, 1)
        $globalByNorm[$norm] = @{
            winRate  = "$($wrPct.ToString('F1', [System.Globalization.CultureInfo]::InvariantCulture))%"
            pickRate = "$($prPct.ToString('F1', [System.Globalization.CultureInfo]::InvariantCulture))%"
            tier     = [string]$r.tier
        }
    }
    elseif ($weightedById.ContainsKey($id) -and $weightedById[$id].gSum -gt 0) {
        $w = $weightedById[$id]
        $wrPct = [Math]::Round($w.wSum / $w.gSum, 1)
        $prPct = [Math]::Round($w.pSum / $w.gSum, 1)
        $globalByNorm[$norm] = @{
            winRate  = "$($wrPct.ToString('F1', [System.Globalization.CultureInfo]::InvariantCulture))%"
            pickRate = "$($prPct.ToString('F1', [System.Globalization.CultureInfo]::InvariantCulture))%"
            tier     = ''
        }
    }
}

# Preserve existing non-empty entries across alias IDs and backfill missing entries
$filledCount = 0
foreach ($p in $augWrap.augments.PSObject.Properties) {
    $entry = $p.Value
    $norm = Normalize-AugName ([string]$entry.name)
    if ($norm -and $globalByNorm.ContainsKey($norm)) {
        $g = $globalByNorm[$norm]
        if ([string]::IsNullOrWhiteSpace($entry.globalWinRate)) {
            $entry.globalWinRate = $g.winRate
            if ([string]::IsNullOrWhiteSpace($entry.globalPickRate)) { $entry.globalPickRate = $g.pickRate }
            if ([string]::IsNullOrWhiteSpace($entry.globalTier) -and -not [string]::IsNullOrWhiteSpace($g.tier)) { $entry.globalTier = $g.tier }
            $filledCount++
        }
    }
}

# Add any resource augment completely absent by ID
$addedCount = 0
foreach ($p in $resAugs.PSObject.Properties) {
    $id = $p.Name
    if (-not $augWrap.augments.PSObject.Properties[$id]) {
        $name = [string]$p.Value.name
        $norm = Normalize-AugName $name
        $g = if ($norm -and $globalByNorm.ContainsKey($norm)) { $globalByNorm[$norm] } else { $null }
        $newObj = [ordered]@{
            id             = $id
            name           = $name
            icon           = ''
            iconFallback   = ''
            globalWinRate  = if ($g) { $g.winRate } else { $null }
            globalPickRate = if ($g) { $g.pickRate } else { $null }
            globalTier     = if ($g -and $g.tier) { $g.tier } else { $null }
        }
        $augWrap.augments | Add-Member -NotePropertyName $id -NotePropertyValue ([pscustomobject]$newObj)
        $addedCount++
    }
}

$augWrap.updatedAt = (Get-Date).ToUniversalTime().ToString('o')
$outJson = $augWrap | ConvertTo-Json -Depth 6
$utf8NoBom = New-Object System.Text.UTF8Encoding($false)
[System.IO.File]::WriteAllText($augPath, $outJson, $utf8NoBom)

Write-Output "Backfilled empty globalWinRate entries: $filledCount, added new entries: $addedCount"
