$ErrorActionPreference = 'Stop'
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
$wc = New-Object System.Net.WebClient
$wc.Encoding = [System.Text.Encoding]::UTF8
$wc.Headers.Add('User-Agent', 'Mozilla/5.0')

$latest = $wc.DownloadString('https://raw.githubusercontent.com/czgreat/aramhex-data/main/latest.json') | ConvertFrom-Json
$basePath = $latest.path

$heroes = $wc.DownloadString("https://raw.githubusercontent.com/czgreat/aramhex-data/main/$basePath/heroes.json") | ConvertFrom-Json
$augs = $wc.DownloadString("https://raw.githubusercontent.com/czgreat/aramhex-data/main/$basePath/augments.json") | ConvertFrom-Json

Add-Type -AssemblyName System.Web.Extensions
$ser = New-Object System.Web.Script.Serialization.JavaScriptSerializer
$ser.MaxJsonLength = [int]::MaxValue
$ha = $ser.DeserializeObject($wc.DownloadString("https://raw.githubusercontent.com/czgreat/aramhex-data/main/$basePath/hero_augments.json"))

$compactAugs = [ordered]@{}
foreach ($p in $augs.PSObject.Properties) {
    $compactAugs[$p.Name] = [ordered]@{
        name = [string]$p.Value.name
        rarity = [string]$p.Value.rarity
    }
}

$compactHeroes = [ordered]@{}
foreach ($p in $heroes.PSObject.Properties) {
    $compactHeroes[$p.Name] = [ordered]@{
        name = [string]$p.Value.name
        games = [int]$p.Value.games
        winRate = [Math]::Round([double]$p.Value.win_rate * 100.0, 2)
    }
}

$compactHeroAugs = [ordered]@{}
foreach ($hk in $ha.Keys) {
    $heroTotalGames = 0.0
    if ($compactHeroes.Contains($hk)) { $heroTotalGames = [double]$compactHeroes[$hk]['games'] }
    if ($heroTotalGames -le 0) { $heroTotalGames = 1.0 }

    $inner = [ordered]@{}
    foreach ($ak in $ha[$hk].Keys) {
        $e = $ha[$hk][$ak]
        $g = [int]$e['games']
        $wr = [Math]::Round([double]$e['win_rate'] * 100.0, 2)
        $pr = [Math]::Round($g * 100.0 / $heroTotalGames, 2)
        $ls = if ([bool]$e['low_sample']) { 1 } else { 0 }
        $inner[$ak] = @($wr, $pr, $g, $ls)
    }
    $compactHeroAugs[$hk] = $inner
}

$bundle = [ordered]@{
    patch = [string]$latest.patch
    seq = [int]$latest.seq
    snapshotAt = [string]$latest.snapshot_at
    source = 'github.com/czgreat/aramhex-data (CC BY-NC 4.0)'
    augments = $compactAugs
    heroes = $compactHeroes
    heroAugments = $compactHeroAugs
}

$jsonOut = $bundle | ConvertTo-Json -Depth 6 -Compress
$outPath = Join-Path (Split-Path $PSScriptRoot -Parent) 'data\catalog\hero_augments_bundle.json'
$utf8NoBom = New-Object System.Text.UTF8Encoding($false)
[System.IO.File]::WriteAllText($outPath, $jsonOut, $utf8NoBom)
Write-Output ("Synced hero_augments_bundle.json patch=" + $bundle.patch + " seq=" + $bundle.seq + " heroes=" + $compactHeroAugs.Count)
