# Writes dist/manifest.json, the plugin repository that Jellyfin servers read.
# Adds the version in meta.json on top of the versions in the previous manifest. Run build.ps1 first.
param(
    [Parameter(Mandatory)][string]$Tag,
    [Parameter(Mandatory)][string]$RepositoryUrl,
    [string]$Previous
)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
$meta = Get-Content "$root/src/Jellyfin.Plugin.WebpArtwork/meta.json" -Raw | ConvertFrom-Json
if ($Tag -ne "v$($meta.version)") { throw "Tag $Tag does not match version $($meta.version) in meta.json" }

$zip = Get-Item "$root/dist/webp-artwork_$($meta.version).zip"
$versions = @([ordered]@{
    version   = $meta.version
    changelog = $meta.changelog
    targetAbi = $meta.targetAbi
    sourceUrl = "$RepositoryUrl/releases/download/$Tag/$($zip.Name)"
    checksum  = (Get-FileHash $zip -Algorithm MD5).Hash.ToLowerInvariant() # Jellyfin only supports MD5 here.
    timestamp = [DateTime]::UtcNow.ToString('yyyy-MM-ddTHH:mm:ssZ')
})
if ($Previous -and (Test-Path $Previous)) {
    $old = Get-Content $Previous -Raw | ConvertFrom-Json
    $versions += @($old[0].versions | Where-Object version -ne $meta.version)
}

$package = [ordered]@{}
foreach ($field in 'guid', 'name', 'overview', 'description', 'owner', 'category') { $package[$field] = $meta.$field }
$package.versions = $versions
ConvertTo-Json @($package) -Depth 5 | Set-Content "$root/dist/manifest.json"
