# Code signing policy

Free code signing provided by [SignPath.io](https://about.signpath.io), certificate by [SignPath Foundation](https://signpath.org).

Windows releases of Book Downloader (`BookDownloader.exe` and the installer `BookDownloader-Setup-X.Y.Z.exe`) are built from this repository by GitHub Actions ([`.github/workflows/release.yml`](.github/workflows/release.yml)) and signed through SignPath. Only files built from the source code in this repository are signed. Nothing built on a personal computer is signed.

## Team roles

| Role | Members |
| --- | --- |
| Committers and reviewers | [realbasescu](https://github.com/realbasescu) |
| Approvers | [realbasescu](https://github.com/realbasescu) |

- **Committers** may change the source code directly.
- **Reviewers** review every change from anyone outside the team (pull requests) before it is merged.
- **Approvers** approve each signing request in SignPath, after checking that the release was built by the workflow above from a commit on `main`.

All team members use multi-factor authentication for GitHub and SignPath.

## Release process

1. The version is raised in `src/Program.cs` and the change is committed to `main`.
2. `release.ps1` pushes an annotated tag `vX.Y.Z` that holds the release notes.
3. The workflow builds `BookDownloader.exe`, has it signed, then builds the installer from the signed executable and has the installer signed.
4. The workflow checks both signatures and publishes the GitHub release with the SHA-256 hash of the installer. The application's updater refuses any installer whose hash does not match.

## Privacy policy

This program will not transfer any information to other networked systems unless specifically requested by the user or the person installing or operating it. The two exceptions are the start-up checks listed below, and both can be turned off.

- **Searches and downloads.** These contact only the sources involved: online libraries, catalogues, scholarly indexes, bookshops, Sci-Hub mirrors and download servers. They receive the search text and the user's IP address.
- **Topic searches.** The topic is translated by Google Translate (`translate.googleapis.com`), with MyMemory as a fallback. Choosing "doar originalul" (original only) under "Limbi" (languages) disables translation.
- **Advanced search.** This also queries DuckDuckGo.
- **At start-up:**
  - the program reads the status of the online libraries from [open-slum.org](https://open-slum.org/);
  - it checks for a new version on GitHub Releases.
  
  Both checks can be turned off in Settings.

The program contains no telemetry and no advertising. It identifies itself with a generic user agent. Settings and statistics stay on the user's computer, in `%APPDATA%\BookDownloader`.

The installer shows this notice in Romanian (`installer/privacy.txt`) before installation. The program is removed through Windows Settings → Apps, or through Start menu → Book Downloader → Uninstall.

## Scope and responsible use

Book Downloader searches and downloads publicly reachable files. Files from unknown websites are accepted only if their content is a document format: PDF, EPUB, DjVu, MOBI, FB2 or plain text. Executables and scripts are always rejected. Accepted files are scanned with Microsoft Defender and marked as downloaded from the internet. Users are responsible for respecting copyright and the laws of their country.
