# Resolve landscape Steam headers for catalog entries with a legacy cover.
# Only a title's display name is sent to Steam. Paths and settings stay local.
param([hashtable]$SteamIds = @{})
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
$dataDir = Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'SmartGPUSwitcher'
$cache = Join-Path $dataDir 'sgdb'
$catalog = [xml](Get-Content -Raw -LiteralPath (Join-Path $dataDir 'last-library.xml'))
function TitleKey([string]$name) { return ($name.ToLowerInvariant() -replace '[^\p{L}\p{Nd}]','') }
foreach ($entry in $catalog.catalog.title) {
    $hash = [Security.Cryptography.MD5]::Create()
    try { $id = [BitConverter]::ToString($hash.ComputeHash([Text.Encoding]::UTF8.GetBytes([string]$entry.root))).Replace('-','').ToLowerInvariant() } finally { $hash.Dispose() }
    $target = Join-Path $cache "$id.banner.jpg"
    $matchFile = Join-Path $cache "$id.steamid"
    if (([IO.File]::Exists($target) -and [IO.File]::Exists($matchFile)) -or -not [IO.File]::Exists((Join-Path $cache "$id.cover.png"))) { continue }
    $title = [string]$entry.name
    $appId = $SteamIds[$title]
    if (!$appId) {
        $uri = 'https://store.steampowered.com/api/storesearch/?l=english&cc=us&term=' + [uri]::EscapeDataString($title)
        $json = & curl.exe --silent --show-error --fail --max-time 12 --max-filesize 1048576 $uri
        if ($LASTEXITCODE -ne 0) { Write-Warning "Store lookup unavailable for $title."; continue }
        $key = TitleKey $title
        $matchesFound = @((($json -join '') | ConvertFrom-Json).items | Where-Object { $_.id -match '^\d+$' -and (TitleKey $_.name) -eq $key })
        if ($matchesFound.Count -ne 1) { Write-Warning "No unique exact store match for $title."; continue }
        $appId = $matchesFound[0].id
    }
    if ($appId -notmatch '^\d+$') { throw "Invalid Steam app ID for $title." }
    [IO.File]::WriteAllText($matchFile,[string]$appId)
    if ([IO.File]::Exists($target)) { continue }
    $uri = "https://shared.fastly.steamstatic.com/store_item_assets/steam/apps/$appId/header.jpg"
    $temp = "$target.$([guid]::NewGuid().ToString('N')).tmp"
    try {
        & curl.exe --silent --show-error --fail --max-time 15 --max-filesize 1048576 --output $temp $uri
        if ($LASTEXITCODE -ne 0) { Write-Warning "No Steam header for $title."; continue }
        $img = [Drawing.Image]::FromFile($temp)
        try {
            if ($img.Width -lt 1.8 * $img.Height -or $img.RawFormat.Guid -ne [Drawing.Imaging.ImageFormat]::Jpeg.Guid) { Write-Warning "Skipping unexpected image for $title."; continue }
            $dimensions = "$($img.Width)x$($img.Height)"
        } finally { $img.Dispose() }
        if (-not [IO.File]::Exists($target)) { [IO.File]::Move($temp,$target) }
        Write-Output "$title ($appId): $dimensions"
    } finally { if ([IO.File]::Exists($temp)) { [IO.File]::Delete($temp) } }
}
