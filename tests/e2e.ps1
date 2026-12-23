# Runs the packaged plugin in a throwaway Jellyfin server and checks what it does to a small library.
# Run build.ps1 first. Example: ./tests/e2e.ps1 -Version 12.4
param([string]$Version = '12.4', [int]$BulkMovies = 25)
$ErrorActionPreference = 'Stop'
$name = "webp-e2e-$($Version -replace '\W', '-')-$PID"
$password = [guid]::NewGuid().ToString('N')
# A Linux volume rather than a host folder, because Docker for Windows does not pass file events through host mounts.
$media = "$name-media"
$failures = 0
function Assert($what, $ok) { if ($ok) { "  ok    $what" } else { "  FAIL  $what"; $script:failures++ } }
function AssertSame($what, $expected, $actual) {
    $difference = Compare-Object @($expected) @($actual)
    Assert $what (-not $difference)
    $difference | ForEach-Object { "        $($_.SideIndicator) $($_.InputObject)" }
}
function Api($method, $path, $body) {
    $request = @{ Method = $method; Uri = "$base$path"; Headers = @{ Authorization = $auth } }
    if ($null -ne $body) { $request.Body = ConvertTo-Json $body -Depth 9; $request.ContentType = 'application/json' }
    $response = Invoke-RestMethod @request
    $response # Unlike returning the call directly, this unrolls arrays.
}
function RunTask($key) {
    $id = (Api Get '/ScheduledTasks' | Where-Object Key -eq $key).Id
    $before = (Api Get "/ScheduledTasks/$id").LastExecutionResult.EndTimeUtc
    # A library scan may already be queued by the server itself.
    if ((Api Get "/ScheduledTasks/$id").State -eq 'Idle') { Api Post "/ScheduledTasks/Running/$id" | Out-Null }
    foreach ($i in 1..600) {
        Start-Sleep -Milliseconds 200
        $task = Api Get "/ScheduledTasks/$id"
        if ($task.State -eq 'Idle' -and $task.LastExecutionResult.EndTimeUtc -ne $before) { return $task.LastExecutionResult }
    }
    throw "$key did not finish"
}
function Seconds($run) { [math]::Round(([datetime]$run.EndTimeUtc - [datetime]$run.StartTimeUtc).TotalSeconds, 2) }
function Files { docker exec $name find /media /config/metadata -type f -not -path /media/p.jpg | Sort-Object }
# Rows for media only. The server keeps making collages for its own folders, which the plugin leaves alone.
function MediaRows { Rows | Where-Object { $_ -notmatch '^[\w.]+\.(CollectionFolder|AggregateFolder|UserRootFolder|PhotoAlbum)\|' } }
function Rows {
    docker run --rm --volumes-from $name python:3.12-alpine python -c "import sqlite3
for r in sqlite3.connect('/config/data/jellyfin.db').execute('select b.Type, b.Name, i.Path from BaseItemImageInfos i join BaseItems b on b.Id = i.ItemId order by 1,2,3'): print('|'.join(map(str, r)))"
}

try {

    $setup = @(
        'set -e; ff="/usr/lib/jellyfin-ffmpeg/ffmpeg -v error -y"'
        'mkdir -p /media/movies /media/tv/Show/"Season 01" /media/music/Artist/Album /media/photos/Trip "/media/readonly/Locked (2022)"; cd /media'
        '$ff -f lavfi -i testsrc=d=1:s=128x72 -c:v libx264 /tmp/v.mkv; $ff -f lavfi -i sine=d=1 -metadata album=Album -metadata artist=Artist -metadata album_artist=Artist /tmp/a.mp3'
        '$ff -f lavfi -i mandelbrot=s=1000x1500,noise=alls=12 -frames:v 1 -q:v 2 /tmp/p.jpg; $ff -f lavfi -i mandelbrot=s=1920x1080,noise=alls=12 -frames:v 1 -q:v 2 /tmp/b.jpg'
        '$ff -f lavfi -i color=red@0.5:s=400x155,format=rgba -frames:v 1 /tmp/l.png'
        'a="movies/Alpha (2020)"; mkdir "$a"; cp /tmp/v.mkv "$a/Alpha (2020) - 1080p.mkv"; cp /tmp/v.mkv "$a/Alpha (2020) - 720p.mkv"; cp /tmp/p.jpg "$a/poster.jpg"; cp /tmp/b.jpg "$a/fanart.jpg"; cp /tmp/l.png "$a/logo.png"'
        'echo "<movie><title>Alpha</title><actor><name>Jane Doe</name><role>Lead</role></actor></movie>" > "$a/movie.nfo"'
        'c="movies/Corrupt (2021)"; mkdir "$c"; cp /tmp/v.mkv "$c/Corrupt (2021).mkv"; head -c 90000 /tmp/p.jpg > "$c/poster.jpg"'
        'cp /tmp/p.jpg tv/Show/poster.jpg; cp /tmp/p.jpg tv/Show/season01-poster.jpg; cp /tmp/v.mkv "tv/Show/Season 01/Show S01E01.mkv"; cp /tmp/b.jpg "tv/Show/Season 01/Show S01E01-thumb.jpg"'
        'cp /tmp/a.mp3 music/Artist/Album/01.mp3; cp /tmp/p.jpg music/Artist/Album/cover.jpg; cp /tmp/b.jpg photos/Trip/IMG_1.jpg; cp /tmp/v.mkv photos/Trip/clip.mkv'
        "for i in `$(seq $BulkMovies); do d=`"movies/Bulk `$i (2001)`"; mkdir `"`$d`"; cp /tmp/v.mkv `"`$d/Bulk `$i (2001).mkv`"; cp /tmp/p.jpg `"`$d/poster.jpg`"; cp /tmp/b.jpg `"`$d/fanart.jpg`"; done"
        'cp /tmp/v.mkv "readonly/Locked (2022)/Locked (2022).mkv"; cp /tmp/p.jpg "readonly/Locked (2022)/poster.jpg"; cp /tmp/p.jpg /tmp/v.mkv /media/'
    ) -join "`n"
    docker run --rm -v "${media}:/media" --entrypoint bash "jellyfin/jellyfin:$Version" -c $setup
    if ($LASTEXITCODE) { throw 'Creating the library failed' }
    docker run -d --name $name -p 127.0.0.1::8096 -v /config -v /cache -v "$(Split-Path $PSScriptRoot)/dist:/dist:ro" -v "${media}:/media" --mount "type=volume,src=$media,dst=/media/readonly,volume-subpath=readonly,readonly" --entrypoint bash "jellyfin/jellyfin:$Version" -c 'mkdir -p /config/plugins; cp -r /dist/*/ /config/plugins/; exec /jellyfin/jellyfin' | Out-Null

    $base = "http://$(docker port $name 8096/tcp)"
    $auth = 'MediaBrowser Client="e2e", Device="e2e", DeviceId="e2e", Version="1"'
    $ready = $false
    foreach ($i in 1..120) {
        try { if ((Api Get '/System/Info/Public').Version) { Api Get '/Startup/User' | Out-Null; $ready = $true; break } } catch { Start-Sleep -Milliseconds 500 }
    }
    if (-not $ready) { throw "Jellyfin did not start at $base" }
    Api Post '/Startup/Configuration' @{ UICulture = 'en-US'; MetadataCountryCode = 'US'; PreferredMetadataLanguage = 'en' } | Out-Null
    Api Post '/Startup/User' @{ Name = 'e2e'; Password = $password } | Out-Null
    Api Post '/Startup/Complete' | Out-Null
    $login = Api Post '/Users/AuthenticateByName' @{ Username = 'e2e'; Pw = $password }
    $auth += ", Token=`"$($login.AccessToken)`""
    $offline = 'Movie', 'Series', 'Season', 'Episode', 'MusicAlbum', 'MusicArtist', 'Audio', 'Video', 'Person' |
        ForEach-Object { @{ Type = $_; MetadataFetchers = @(); ImageFetchers = @() } }
    foreach ($library in @(('movies', 'movies'), ('tv', 'tvshows'), ('music', 'music'), ('photos', 'homevideos'), ('readonly', 'movies'))) {
        Api Post "/Library/VirtualFolders?name=$($library[0])&collectionType=$($library[1])&refreshLibrary=false" @{
            LibraryOptions = @{ Enabled = $true; EnablePhotos = $true; EnableRealtimeMonitor = $true; PathInfos = @(@{ Path = "/media/$($library[0])" }); TypeOptions = @($offline) }
        } | Out-Null
    }
    $config = Api Get '/System/Configuration'
    $config.LibraryMonitorDelay = 1
    Api Post '/System/Configuration' $config | Out-Null
    RunTask 'RefreshLibrary' | Out-Null

    $person = (Api Get '/Persons?searchTerm=Jane').Items[0].Id
    $portrait = docker exec $name base64 -w0 /media/p.jpg
    Invoke-RestMethod -Method Post "$base/Items/$person/Images/Primary" -Headers @{ Authorization = $auth } -ContentType 'image/jpeg' -Body $portrait | Out-Null
    $filesBefore = Files; $rowsBefore = MediaRows; $appRows = Rows | Where-Object { $_ -match 'CollectionFolder' }

    "Jellyfin $Version"
    $first = RunTask 'WebpArtworkConvert'
    $filesAfter = Files; $rowsAfter = MediaRows
    Assert 'task completes' ($first.Status -eq 'Completed')
    $untouched = 'IMG_1.jpg', 'Corrupt (2021)/poster.jpg', 'Locked (2022)/poster.jpg', '/People/'
    foreach ($part in $untouched) {
        Assert "$part is a jpg before and after" (($filesBefore -match [regex]::Escape($part) -match 'jpg$') -and -not (Compare-Object @($filesBefore -match [regex]::Escape($part)) @($filesAfter -match [regex]::Escape($part))))
    }
    foreach ($file in 'Alpha (2020)/poster', 'Alpha (2020)/fanart', 'Alpha (2020)/logo', 'Show/poster', 'Show/season01-poster', 'Show S01E01-thumb', 'Album/cover') {
        $found = $filesAfter -match "$([regex]::Escape($file))\."
        Assert "$file is now only a webp" ($found.Count -eq 1 -and $found[0].EndsWith('.webp'))
    }
    AssertSame 'library tiles are untouched' $appRows (Rows | Where-Object { $_ -match 'CollectionFolder' })
    $untouched += $appRows | ForEach-Object { ($_ -split '\|')[2] }
    $left = $filesAfter -match '\.(jpe?g|png|tbn|tmp)$' | Where-Object { $path = $_; -not ($untouched | Where-Object { $path.Contains($_) }) }
    Assert 'no other jpg, png or temporary file remains' (-not $left)
    $left
    Assert 'no item lost or gained an image' ($rowsBefore.Count -gt 2 * $BulkMovies -and -not (Compare-Object ($rowsBefore -replace '\.\w+$') ($rowsAfter -replace '\.\w+$')))

    $movie = (Api Get '/Items?recursive=true&includeItemTypes=Movie&searchTerm=Alpha').Items[0]
    foreach ($type in 'Primary', 'Backdrop/0', 'Logo') {
        $response = Invoke-WebRequest "$base/Items/$($movie.Id)/Images/$type" -Headers @{ Accept = 'image/webp,*/*' }
        $legacy = Invoke-WebRequest "$base/Items/$($movie.Id)/Images/$type" -Headers @{ Accept = '*/*' }
        Assert "server falls back to $($legacy.Headers['Content-Type']) for clients without webp" ("$($legacy.Headers['Content-Type'])" -in 'image/jpeg', 'image/png')
        "        webp $($response.RawContentLength) bytes, fallback $($legacy.RawContentLength) bytes"
        Assert "server delivers $type as image/webp" ($response.StatusCode -eq 200 -and "$($response.Headers['Content-Type'])" -eq 'image/webp')
    }

    RunTask 'RefreshLibrary' | Out-Null
    AssertSame 'a library scan keeps every item on its webp' $rowsAfter (MediaRows)
    $filesScanned = Files
    Assert 'a library scan removes none of the files' (-not ($filesAfter | Where-Object { $_ -notin $filesScanned }))
    $second = RunTask 'WebpArtworkConvert'
    AssertSame 'a second run changes nothing' $filesScanned (Files)
    "  first run $(Seconds $first)s, second run $(Seconds $second)s, $($rowsBefore.Count) images"
    $refreshed = { @(docker logs $name 2>&1 | Select-String 'will be refreshed') }
    Assert 'converting triggers no realtime rescans' ((& $refreshed).Count -eq 0)
    docker exec $name bash -c 'mkdir "/media/movies/New (2022)"; cp /media/v.mkv "/media/movies/New (2022)/New (2022).mkv"'
    foreach ($i in 1..30) { if ((& $refreshed).Count) { break }; Start-Sleep -Milliseconds 500 }
    Assert 'the realtime monitor was running (a new movie does trigger it)' ((& $refreshed).Count -gt 0)
    docker logs $name 2>&1 | Select-String 'Artwork to WebP:|Cannot replace|\[ERR\]' | ForEach-Object { "  log   $_" }
}
finally {
    docker rm -fv $name | Out-Null
    docker volume rm $media | Out-Null
}
"$failures check(s) failed on $Version"
exit [int]($failures -gt 0)
