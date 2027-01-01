# YTdwn

A small Windows app that saves a YouTube video as MP4 or MP3.

Paste a link, pick a format and a quality, and click **Download**.

- **MP4:** shows the qualities the video actually has, up to 4K, with file sizes
- **MP3:** 128, 192, 256 or 320 kbps, with cover art
- **Light and dark:** follows your Windows app mode
- **Korean:** titles, file names and MP3 tags keep Korean text intact

## Install

1. Download `YTdwn-Setup.exe` from the [latest release](../../releases/latest).
2. Run it. The installer isn't code-signed, so Windows may show "Windows protected your PC". Click **More info**, then **Run anyway**.
3. Open YTdwn from the Start menu.

Needs 64-bit Windows 10 or 11. It installs for the current user only, with no admin prompt.

If downloads stop working after a change at YouTube, click **Update downloader** at the bottom of the app.

## Limits

It can't download private, members-only or age-restricted videos, live streams that are still running, or whole playlists.

Only download videos you own or have permission to save. YouTube's terms generally don't allow downloading.

## Build it yourself

The app compiles with the C# compiler that comes with Windows. The installer also needs [Inno Setup 7](https://jrsoftware.org/isinfo.php).

```powershell
powershell -ExecutionPolicy Bypass -File get-tools.ps1
powershell -ExecutionPolicy Bypass -File build.ps1 -Installer
```

`get-tools.ps1` downloads yt-dlp, FFmpeg and Deno (about 180 MB) and checks each against a pinned checksum. The installer ends up in `dist\`.

| File | What it does |
| --- | --- |
| `src/MainWindow.xaml` | Window layout and styles |
| `src/App.cs` | Window behaviour and saved settings |
| `src/Theme.cs` | Light and dark colors |
| `src/Engine.cs` | Links, video lookup and downloads |
| `installer.iss` | Installer definition |

## Third-party software

The installer includes [yt-dlp](https://github.com/yt-dlp/yt-dlp), [FFmpeg](https://ffmpeg.org) and [Deno](https://github.com/denoland/deno), unmodified, under their own licenses. See [`licenses`](licenses).