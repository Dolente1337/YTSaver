# YTSaver

A single-video YouTube downloader for Windows and Linux. C# / .NET 10, Avalonia and MVVM.
Use it only for material you have permission to download. Follow the source site's terms.

## Install YTSaver

Open the [latest release](https://github.com/Dolente1337/YTSaver/releases/latest) and choose the archive for your computer under **Assets**. The two **Source code** links are for developers.

| System | File | How to start |
| --- | --- | --- |
| Windows x64 | `YTSaver-1.1.2-win-x64.zip` | Right-click the ZIP, choose **Extract All**, then open **YTSaver.exe** in the extracted folder. |
| Linux x64 (glibc, X11 or XWayland) | `YTSaver-1.1.2-linux-x64.tar.gz` | Extract the archive in your home folder and open **YTSaver**. If needed, enable **Allow executing file as program** in the file's permissions. |

Keep all extracted files together. To upgrade, close the app and extract the new archive into a fresh folder. The release includes `SHA256SUMS` for optional integrity checks.

The .NET runtime is included. No terminal, administrator access, PATH changes or separate tool installers are needed. The first use needs internet access to GitHub. Allow about 1 GB of free space for setup, plus room for your video and temporary media.

## Download a video

1. Paste a YouTube video link and select **Download**. The default is MP4 at the best available quality in your Downloads folder.
2. Optionally select **Preview** before downloading to see the thumbnail, duration and resolution limits. Choose MP4, WebM or MP3 and browse to a different folder if desired.

## Automatic setup and updates

Preview fetches yt-dlp and Deno. Download also fetches FFmpeg and ffprobe. The window shows the current step and download percentage. Cancel stops the operation. For a failed setup, check your connection and free space, then select **Retry**. GitHub may temporarily limit requests. If another YTSaver window is installing tools, wait for it to finish and retry.

Tools are stored under `%LOCALAPPDATA%\YTSaver\tools` on Windows and `$XDG_DATA_HOME/YTSaver/tools` (normally `~/.local/share/YTSaver/tools`) on Linux. YTSaver calls absolute paths and leaves any system installations alone. Deleting this folder while YTSaver is closed resets the cache. Saved videos are separate.

YTSaver checks the latest stable yt-dlp release on use after 24 hours. Updates are staged, verified and version-tested before activation. If the check or update fails, the previously verified installation stays available and the next operation retries. Deno and FFmpeg are fetched when missing or damaged. YTSaver checks cached executable hashes before reuse.

Release metadata and files come from GitHub over HTTPS. YTSaver checks the expected repository, release asset URL, byte count and GitHub release SHA-256 digest before extraction or execution. Only expected filenames are written. This relies on GitHub and the upstream maintainers. It is not independent signature verification.

## Downloads

The quality list shows resolution limits based on the source. MP3 uses the best available audio.
Links containing playlist parameters select only the linked video. Active live streams are unsupported.

Progress, speed and time remaining come from yt-dlp. Percentage can restart when audio and video transfer separately.
Conversion may take longer than the transfer, especially for WebM. During processing the bar is indeterminate.
Cancel stops the process tree. Finished files keep the video ID and existing files are never overwritten.
Temporary files go into a unique .ytsaver-* directory under the destination. Cleanup is best effort after cancellation.

The desktop app has no backend, telemetry, account or advertising. Preview and download contact YouTube and its media hosts directly.
The application ignores local yt-dlp configuration and plugin directories.
Age restrictions, regional restrictions, authentication requirements or rate limits can prevent downloads.

## Build from source

Install the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) and run from the repository root:

```sh
dotnet build YTSaver.slnx -c Release -m:1
dotnet run --project Tests -c Release --no-build
dotnet run --project YTSaver -c Release
```

Publish a standalone directory for each target:

```sh
dotnet publish YTSaver -c Release -r win-x64 --self-contained true -o artifacts/win-x64
dotnet publish YTSaver -c Release -r linux-x64 --self-contained true -o artifacts/linux-x64
```

## Tests

The console test runner returns a nonzero exit code on failure. Default offline checks cover setup, redirects, hash failures, retries, updates, fallback, cancellation, cache repair, URL validation, metadata, progress, view model state and two headless window sizes.
Run `dotnet run --project Tests -c Release --no-build -- --setup` to exercise real installation and version checks.
After the release build, run `bash Tests/media.sh` on Linux with Python 3. This uses the private FFmpeg and ffprobe binaries and clears PATH for the media test process.
It generates a two-second clip, serves it on loopback port 18381, checks all output formats, duplicate protection and cancellation.
For an optional live test, set YTSAVER_TEST_URL to a short video you have permission to download before running the test project.
This downloads the lowest listed video resolution to temporary storage and removes it afterwards.

## Code map

- YTSaver/Views contains the window, folder picker and close handling.
- YTSaver/ViewModels owns UI state and commands.
- YTSaver/Models contains the video, request, progress and link types.
- YTSaver/Services/MediaService.cs builds yt-dlp arguments and manages staged files.
- YTSaver/Services/ProcessRunner.cs handles process execution, redirected streams and cancellation.
- YTSaver/Services/ToolInstaller.cs verifies and installs per-user tools.

## Licensing and sources

YTSaver is MIT licensed. Headings use the local Cormorant Garamond fonts from dolente.se under the SIL Open Font License 1.1. See LICENSE and the notices folder for the runtime, Avalonia, fonts, graphics libraries, Joveler and liblzma notices.

The following programs run as separate processes. The release archives do not redistribute their executables. YTSaver obtains unmodified releases directly from each publisher. Their own licenses and third-party terms apply.

- [yt-dlp releases](https://github.com/yt-dlp/yt-dlp/releases) and [source and licensing](https://github.com/yt-dlp/yt-dlp#license). The project source uses the Unlicense. The standalone executables include GPLv3+ components and bundled YouTube challenge scripts.
- [Deno releases](https://github.com/denoland/deno/releases) and [source](https://github.com/denoland/deno). MIT. See the upstream repository for third-party components.
- [FFmpeg](https://ffmpeg.org/download.html) publishes source and links to independent builds. YTSaver uses the static GPL builds from [FFmpeg-Builds](https://github.com/FFmpeg-Builds/FFmpeg-Builds/releases), formerly BtbN. See [build scripts](https://github.com/FFmpeg-Builds/FFmpeg-Builds), [upstream source](https://ffmpeg.org/download.html#get-sources) and the GPLv3 text retained alongside ffmpeg and ffprobe.
