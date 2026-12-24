$ErrorActionPreference = 'Stop'
[Net.ServicePointManager]::SecurityProtocol = [System.Net.SecurityProtocolType]::Tls12

Add-Type -AssemblyName System.Net.Http

$client = New-Object System.Net.Http.HttpClient
$client.Timeout = [TimeSpan]::FromSeconds(20)
$client.DefaultRequestHeaders.UserAgent.ParseAdd('HexGem/1.0 (ComboFetcher)')

function Get-JsonAsync($url) {
    $client.GetStringAsync($url)
}

$versJson = $client.GetStringAsync('https://data.aramkit.cn/data/versions.json').GetAwaiter().GetResult() | ConvertFrom-Json
$latestVer = $versJson.versions[0]
$dp = $latestVer.dataPath
$rp = $latestVer.resourcePath
$baseData = "https://data.aramkit.cn/$dp/stats/all"
$baseRes = "https://data.aramkit.cn/$rp/zh-CN/resources"

Write-Output "Using ARAMKit version=$($latestVer.version) dataDate=$($latestVer.dataDate) dataPath=$dp"

$champRankRaw = $client.GetStringAsync("$baseData/champion-rankings.json").GetAwaiter().GetResult() | ConvertFrom-Json
$augRankRaw = $client.GetStringAsync("$baseData/augment-rankings.json").GetAwaiter().GetResult() | ConvertFrom-Json
$funStatsRaw = $client.GetStringAsync("$baseData/fun-stats.json").GetAwaiter().GetResult() | ConvertFrom-Json
$augResRaw = $client.GetStringAsync("$baseRes/augments.json").GetAwaiter().GetResult() | ConvertFrom-Json

$champIds = @($champRankRaw.rows | ForEach-Object { [int]$_.id } | Where-Object { $_ -gt 0 } | Sort-Object -Unique)
$augIds = @($augRankRaw.all | ForEach-Object { [int]$_.id } | Where-Object { $_ -gt 0 } | Sort-Object -Unique)

# Build baseline winrates
$heroBaseWr = @{}
foreach ($r in $champRankRaw.rows) {
    $heroBaseWr[[string]$r.id] = [Math]::Round([double]$r.winRate * 100.0, 2)
}
$augBaseWr = @{}
foreach ($r in $augRankRaw.all) {
    $augBaseWr[[string]$r.id] = [Math]::Round([double]$r.winRate * 100.0, 2)
}

$augMeta = [ordered]@{}
foreach ($prop in $augResRaw.PSObject.Properties) {
    $id = $prop.Name
    $v = $prop.Value
    $tip = ''
    if ($v.tooltip -and $v.tooltip.blocks) {
        $tip = (($v.tooltip.blocks | ForEach-Object { ($_.spans | ForEach-Object { $_.text }) -join '' }) -join ' ') -replace '\s+', ' '
        $tip = $tip.Trim()
        if ($tip.Length -gt 80) { $tip = $tip.Substring(0, 80) + '…' }
    }
    $augMeta[$id] = [ordered]@{
        name = [string]$v.name
        rarity = [string]$v.rarity
        summary = $tip
    }
}

# Fetch champion details in parallel batches
Write-Output ("Fetching $($champIds.Count) champion details and $($augIds.Count) augment details...")
$heroCombos = [ordered]@{}
$batchSize = 20
for ($i = 0; $i -lt $champIds.Count; $i += $batchSize) {
    $end = [Math]::Min($i + $batchSize - 1, $champIds.Count - 1)
    $tasks = @()
    for ($j = $i; $j -le $end; $j++) {
        $cid = $champIds[$j]
        $url = "$baseData/champion-details/$cid.json"
        $tasks += [PSCustomObject]@{ Id = $cid; Task = $client.GetStringAsync($url) }
    }
    foreach ($t in $tasks) {
        try {
            $json = $t.Task.GetAwaiter().GetResult() | ConvertFrom-Json
            $cidStr = [string]$t.Id
            $baseWr = if ($heroBaseWr.ContainsKey($cidStr)) { $heroBaseWr[$cidStr] } else { 50.0 }
            $list = @()
            foreach ($c in $json.augmentCombinations) {
                if (-not $c.augmentIds -or $c.augmentIds.Count -lt 2) { continue }
                $wr = [Math]::Round([double]$c.winRate * 100.0, 2)
                $pr = [Math]::Round([double]$c.pickRate * 100.0, 2)
                $delta = [Math]::Round($wr - $baseWr, 2)
                $list += [ordered]@{
                    a = [string]$c.augmentIds[0]
                    b = [string]$c.augmentIds[1]
                    wr = $wr
                    pr = $pr
                    delta = $delta
                    n = [int]$c.sampleCount
                }
            }
            if ($list.Count -gt 0) { $heroCombos[$cidStr] = $list }
        } catch { }
    }
}

# Fetch augment details in parallel batches & dedupe unordered global pairs
$globalPairMap = @{}
foreach ($row in $funStatsRaw.augmentSoulmates.rows) {
    if (-not $row.augmentIds -or $row.augmentIds.Count -lt 2) { continue }
    $x = [int]$row.augmentIds[0]; $y = [int]$row.augmentIds[1]
    $a = [string][Math]::Min($x, $y); $b = [string][Math]::Max($x, $y)
    $key = "$a+$b"
    $globalPairMap[$key] = [ordered]@{
        a = $a
        b = $b
        wr = [Math]::Round([double]$row.winRate * 100.0, 2)
        pr = [Math]::Round([double]$row.pickRate * 100.0, 2)
        delta = [Math]::Round([double]$row.delta * 100.0, 2)
        n = [int]$row.sampleCount
        soul = $true
    }
}

for ($i = 0; $i -lt $augIds.Count; $i += $batchSize) {
    $end = [Math]::Min($i + $batchSize - 1, $augIds.Count - 1)
    $tasks = @()
    for ($j = $i; $j -le $end; $j++) {
        $aid = $augIds[$j]
        $url = "$baseData/augment-details/$aid.json"
        $tasks += [PSCustomObject]@{ Id = $aid; Task = $client.GetStringAsync($url) }
    }
    foreach ($t in $tasks) {
        try {
            $json = $t.Task.GetAwaiter().GetResult() | ConvertFrom-Json
            $aidStr = [string]$t.Id
            $baseWr = if ($augBaseWr.ContainsKey($aidStr)) { $augBaseWr[$aidStr] } else { 50.0 }
            foreach ($c in $json.combinations) {
                if (-not $c.augmentIds -or $c.augmentIds.Count -lt 2) { continue }
                $x = [int]$c.augmentIds[0]; $y = [int]$c.augmentIds[1]
                $a = [string][Math]::Min($x, $y); $b = [string][Math]::Max($x, $y)
                $key = "$a+$b"
                $wr = [Math]::Round([double]$c.winRate * 100.0, 2)
                $pr = [Math]::Round([double]$c.pickRate * 100.0, 2)
                $baseA = if ($augBaseWr.ContainsKey($a)) { $augBaseWr[$a] } else { 50.0 }
                $baseB = if ($augBaseWr.ContainsKey($b)) { $augBaseWr[$b] } else { 50.0 }
                $maxBase = [Math]::Max($baseA, $baseB)
                $delta = [Math]::Round($wr - $maxBase, 2)
                $n = [int]$c.sampleCount
                if (-not $globalPairMap.ContainsKey($key)) {
                    $globalPairMap[$key] = [ordered]@{
                        a = $a
                        b = $b
                        wr = $wr
                        pr = $pr
                        delta = $delta
                        n = $n
                        soul = $false
                    }
                }
            }
        } catch { }
    }
}

$bundle = [ordered]@{
    version = [string]$latestVer.version
    dataDate = [string]$latestVer.dataDate
    buildTimeUnixMs = [int64]$latestVer.buildTimeUnixMs
    source = 'ARAMKit (aramkit.com)'
    augments = $augMeta
    globalCombos = @($globalPairMap.Values)
    heroCombos = $heroCombos
}

$jsonOut = $bundle | ConvertTo-Json -Depth 6 -Compress
$outPath = Join-Path (Split-Path $PSScriptRoot -Parent) 'data\catalog\augment_combos_bundle.json'
$utf8NoBom = New-Object System.Text.UTF8Encoding($false)
[System.IO.File]::WriteAllText($outPath, $jsonOut, $utf8NoBom)
$fi = Get-Item $outPath
Write-Output ("Saved $($fi.FullName) size=$($fi.Length) heroes=$($heroCombos.Count) globalPairs=$($globalPairMap.Count) augments=$($augMeta.Count)")
