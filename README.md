# WebP Artwork for Jellyfin 12+

Converts media artwork (posters, logos, backdrops, banners, thumbs, disc art) to `.webp` in a scheduled task.

**Conversion replaces the original files.** Jellyfin prefers `poster.jpg` over `poster.webp`, so keeping both would undo the conversion at the next scan. Back up any artwork you can't download again.

## Install

1. In Jellyfin, open **Dashboard > Plugins** and add this repository:

   ```
   https://github.com/GarnServo/WebP-Jellyfin-Plugin/releases/latest/download/manifest.json
   ```

2. Install **WebP Artwork** from the catalogue and restart Jellyfin.

The server needs write access to your media folders to convert artwork stored there.

The task runs daily at 04:00 and stops after 4 hours. The next run continues where it stopped. To change the schedule or run it now, open **Dashboard > Scheduled Tasks > Convert artwork to WebP**. To change the quality (default 90, 100 is lossless), open the plugin's settings.

## What it converts

`.jpg`, `.jpeg`, `.png` and `.tbn` artwork of movies, collections, trailers, series, seasons, episodes, videos, music videos, artists, albums, songs, audiobooks and books. It covers artwork stored next to your media and in Jellyfin's metadata folder.

It leaves these alone:

- People, genres, studios, users, playlists and library tiles.
- Photos and photo albums, and any file that a photo or other non-media item also uses.
- Chapter images and trickplay, which Jellyfin generates and tracks separately.
- GIF and SVG files, animated images, and images that rely on EXIF rotation.
- Artwork in folders the server can't write to, such as a library mounted read-only.
- Damaged images. These are logged on every run until you replace them.
- An image that shares its name with another, such as `poster.jpg` beside `poster.png`.

## Server load

Nothing runs outside the scheduled task. There are no event hooks or background watchers. The task finds work with one database query and converts one image at a time, so it uses at most one CPU core. When there is nothing to convert, a run ends almost at once.

## Limits

- Clients that don't accept WebP get a PNG made by the server, which is much larger than the original JPEG.
- After an image is converted, Jellyfin rebuilds its resized copies the next time someone views it.
- If another tool such as Radarr or Sonarr writes `poster.jpg` again, the next run converts it again. Turn off image writing in that tool to avoid the repeated work.

## Development

You need PowerShell 7 and Docker, not a .NET SDK. CI runs the same two scripts.

- `./build.ps1` runs the unit tests and packages the plugin into `dist/`. To install that build by hand, copy the `dist/WebP Artwork_<version>` folder into Jellyfin's `plugins` folder and restart.
- `./tests/e2e.ps1 -Version 12.4` runs the packaged plugin in a throwaway Jellyfin container. It checks files, database rows, delivered images, a rescan and a repeat run.

### Release

1. Set `version` and `changelog` in `src/Jellyfin.Plugin.WebpArtwork/meta.json`, and merge that to `main`.
2. Push a tag that matches the version, such as `v1.0.0.0`.

The release workflow runs all tests, then publishes the package and an updated `manifest.json`. Servers that added the repository then see the new version.

## Licence

[GPL-3.0](LICENSE), the same licence as the Jellyfin packages this plugin builds on.
