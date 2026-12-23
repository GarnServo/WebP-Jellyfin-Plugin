# Tests the plugin and packages it into dist/. Needs Docker, not a local .NET SDK.
$ErrorActionPreference = 'Stop'
$version = (Get-Content "$PSScriptRoot/src/Jellyfin.Plugin.WebpArtwork/meta.json" -Raw | ConvertFrom-Json).version
$folder = "WebP Artwork_$version"
New-Item -ItemType Directory -Force "$PSScriptRoot/dist" | Out-Null
$script = @(
    'set -e'
    'mkdir /work && cd /repo && tar c --exclude=bin --exclude=obj src tests | tar x -C /work && cd /work'
    'dotnet test tests/Jellyfin.Plugin.WebpArtwork.Tests'
    "dotnet build -c Release -p:Version=$version src/Jellyfin.Plugin.WebpArtwork"
    "rm -rf /repo/dist/* && mkdir '/repo/dist/$folder'"
    "cp src/Jellyfin.Plugin.WebpArtwork/bin/Release/net10.0/Jellyfin.Plugin.WebpArtwork.dll src/Jellyfin.Plugin.WebpArtwork/meta.json '/repo/dist/$folder'"
) -join "`n"
docker run --rm -v "${PSScriptRoot}:/repo" -v webp-nuget:/root/.nuget mcr.microsoft.com/dotnet/sdk:10.0 bash -c $script
if ($LASTEXITCODE) { throw 'Build failed' }
Compress-Archive -Force "$PSScriptRoot/dist/$folder/*" "$PSScriptRoot/dist/webp-artwork_$version.zip"
