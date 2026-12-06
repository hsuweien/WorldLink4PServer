param(
    [Parameter(Mandatory = $false)]
    [string]$GameDir = ""
)

[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
Add-Type -AssemblyName System.Web.Extensions
$js = New-Object System.Web.Script.Serialization.JavaScriptSerializer
$js.MaxJsonLength = 30000000

$dbPath = Join-Path $PSScriptRoot "music_db.json"
$db = New-Object 'System.Collections.Generic.SortedDictionary[int,object]'

# 1. Load existing music_db.json as baseline
if (Test-Path $dbPath) {
    $existing = $js.DeserializeObject([IO.File]::ReadAllText($dbPath, [Text.Encoding]::UTF8))
    foreach ($kv in $existing.GetEnumerator()) {
        $id = [int]$kv.Key
        $v = $kv.Value
        $db[$id] = @{
            t = [string]$v['t']
            a = [string]$v['a']
            j = if ($v['j']) { [int]$v['j'] } else { $id % 10000 }
            z = [string]$v['z']
            b = [string]$v['b']
            c = [string]$v['c']
        }
    }
    Write-Host ("Loaded baseline: " + $db.Count + " songs")
}

# 2. Scan local game Music.xml if -GameDir provided
if ($GameDir -and (Test-Path $GameDir)) {
    Write-Host ("Scanning Music.xml in " + $GameDir + " ...")
    $files = Get-ChildItem -Path $GameDir -Recurse -Filter "Music.xml" -ErrorAction SilentlyContinue
    $added = 0
    foreach ($f in $files) {
        try {
            [xml]$x = Get-Content $f.FullName -Encoding UTF8
            $md = $x.MusicData
            if (-not $md -or -not $md.name -or -not $md.name.id) { continue }
            $id = [int]$md.name.id
            $title = [string]$md.name.str
            $artist = if ($md.artistName -and $md.artistName.str) { [string]$md.artistName.str } else { "" }
            $bpm = if ($md.bpm) { [string]$md.bpm } else { "" }
            $cat = if ($md.genreName -and $md.genreName.str) { [string]$md.genreName.str } else { "" }
            $jid = $id % 10000
            if ($md.cueName -and $md.cueName.id -and ([int]$md.cueName.id) -gt 0) {
                $cue = [int]$md.cueName.id
                if ($id -ge 100000 -or $jid -eq 0) { $jid = $cue % 10000 }
            }
            if (-not $db.ContainsKey($id)) { $added++ }
            $prevZ = if ($db.ContainsKey($id)) { $db[$id].z } else { "" }
            $db[$id] = @{ t = $title; a = $artist; j = $jid; z = $prevZ; b = $bpm; c = $cat }
        } catch {}
    }
    Write-Host ("Scanned Music.xml: +" + $added + " new songs (total " + $db.Count + ")")
}

# 3. Fetch latest arcade-songs.zetaraku.dev data.json
Write-Host "Fetching arcade-songs.zetaraku.dev (maimai/data.json) ..."
$wc = New-Object System.Net.WebClient
$wc.Headers.Add("User-Agent", "WorldLink4PServer/1.5")
$zBytes = $wc.DownloadData("https://dp4p6x0xfi5o9.cloudfront.net/maimai/data.json")
$zRoot = $js.DeserializeObject([Text.Encoding]::UTF8.GetString($zBytes))
$zByTA = @{}; $zByT = @{}
foreach ($s in $zRoot['songs']) {
    $t = [string]$s['title']; $a = [string]$s['artist']
    if ($t) {
        $zByTA["$t|$a"] = $s
        if (-not $zByT.ContainsKey($t)) { $zByT[$t] = $s }
    }
}

# 4. Also fetch LXNS numeric song list for any additional IDs
try {
    $lBytes = $wc.DownloadData("https://maimai.lxns.net/api/v0/maimai/song/list")
    $lRoot = $js.DeserializeObject([Text.Encoding]::UTF8.GetString($lBytes))
    foreach ($ls in $lRoot['songs']) {
        $id = [int]$ls['id']
        if (-not $db.ContainsKey($id)) {
            $db[$id] = @{ t = [string]$ls['title']; a = [string]$ls['artist']; j = ($id % 10000); z = ""; b = [string]$ls['bpm']; c = [string]$ls['genre'] }
        }
    }
} catch {}

function Esc([string]$s) {
    if ($null -eq $s) { return "" }
    return $s.Replace('\','\\').Replace('"','\"').Replace("`r",'').Replace("`n",' ').Replace("`t",' ')
}

$sb = New-Object System.Text.StringBuilder(450000)
[void]$sb.Append('{')
$first = $true; $matched = 0
foreach ($kv in $db.GetEnumerator()) {
    if (-not $first) { [void]$sb.Append(',') }
    $first = $false
    $id = $kv.Key; $v = $kv.Value
    $t = [string]$v.t; $a = [string]$v.a; $j = [int]$v.j; $b = [string]$v.b; $c = [string]$v.c; $zImg = [string]$v.z
    $zHit = $zByTA["$t|$a"]; if (-not $zHit) { $zHit = $zByT[$t] }
    if ($zHit) {
        $matched++
        if ($zHit['imageName']) { $zImg = [string]$zHit['imageName'] }
        if ($zHit['bpm']) { $b = [string]$zHit['bpm'] }
        if ($zHit['category']) { $c = [string]$zHit['category'] }
    }
    [void]$sb.Append('"').Append($id).Append('":{"t":"').Append((Esc $t)).Append('","a":"').Append((Esc $a)).Append('","j":').Append($j)
    if ($zImg) { [void]$sb.Append(',"z":"').Append((Esc $zImg)).Append('"') }
    if ($b) { [void]$sb.Append(',"b":"').Append((Esc $b)).Append('"') }
    if ($c) { [void]$sb.Append(',"c":"').Append((Esc $c)).Append('"') }
    [void]$sb.Append('}')
}
[void]$sb.Append('}')

[IO.File]::WriteAllText($dbPath, $sb.ToString(), (New-Object Text.UTF8Encoding($false)))
Write-Host ("Done! Saved " + $db.Count + " songs (" + $matched + " matched with arcade-songs.zetaraku.dev) -> " + $dbPath)
