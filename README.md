# Kiskadee

[![Latest release](https://img.shields.io/github/v/release/Kevin-Oudai/kiskadee?display_name=tag)](https://github.com/Kevin-Oudai/kiskadee/releases/latest)
![Windows](https://img.shields.io/badge/platform-Windows-0078D4)
![.NET](https://img.shields.io/badge/.NET-10.0-512BD4)

Kiskadee is a Windows desktop application that turns supported web-novel chapters into organized local audio. It follows chapters, resumes interrupted work, cleans text before narration, and keeps speech generation and optional AI editing on your computer.

![Kiskadee main window](docs/screenshots/main-window.png)

Current version: **1.29.1**

## Download

Get the newest version from [GitHub Releases](https://github.com/Kevin-Oudai/kiskadee/releases/latest).

| Download | Best for | Contents |
| --- | --- | --- |
| `Kiskadee-v1.29.1-win-x64-full.zip` | Most users | Kiskadee, FFmpeg, the optional local AI editor, and third-party license files |
| `Kiskadee-v1.29.1-win-x64.exe` | Existing installations and advanced users | Self-contained app only; FFmpeg and optional runtimes must already be available |
| `Kiskadee-v1.29.1-sha256.txt` | Verification | SHA-256 checksums for the downloadable files |

Kiskadee requires 64-bit Windows. Windows TTS uses voices already installed with Windows and does not require a cloud account. MP3 output requires the bundled `ffmpeg\ffmpeg.exe` or an FFmpeg installation on `PATH`.

## Quick Start

1. Download the full ZIP and extract it to a normal folder such as `Documents\Kiskadee`.
2. Run `Kiskadee.exe`.
3. Choose a folder for generated audio.
4. Paste a supported chapter URL.
5. Keep **Windows TTS — fast & clear** selected for the quickest, most reliable narration.
6. Set a small chapter limit for the first test, then choose **Start creating audio**.

Kiskadee creates a separate folder for each novel and saves progress, manifests, queued text, character context, and finished audio there. Close Kiskadee before replacing files during an upgrade; your output library and AppData settings remain separate.

For the complete walkthrough, see the [User Guide](docs/USER_GUIDE.md).

## Supported Chapter Layouts

Kiskadee includes parsers for:

- Slashrealm chapter pages
- NovelBin-style pages that expose a `chapter-content` section
- NovelArrow-style pages that serialize chapter data through Next.js

Website layouts can change without warning. Test one or two chapters first, respect the site's terms and rate limits, and stop if Kiskadee cannot identify the chapter text or next link.

## Highlights

- Fast offline Windows text-to-speech with installed Microsoft voices.
- Optional Piper neural narration for users who prefer its voice style.
- MP3 conversion and multi-worker audio processing through FFmpeg.
- Resume-safe scraping, disk-backed text queues, and missing-audio repair.
- Conservative text cleanup plus an optional local llama.cpp copy editor.
- Persistent per-novel character context, occurrence ranking, and careful pronoun correction.
- Phone downloads over trusted local Wi-Fi with resumable ZIP transfers and inactivity-based expiry.
- Visible transfer-backup restore and deletion controls.
- Guarded whole-novel deletion with exact scope review and two default-No confirmations.
- Local speech and editing: novel text is fetched from the selected chapter host, but narration and AI processing stay on the computer.

## Application Views

| Phone Transfer | Novel Library |
| --- | --- |
| ![Phone Transfer window showing audio and backup selection](docs/screenshots/phone-transfer.png) | ![Novel Library showing saved novels and deletion safeguards](docs/screenshots/novel-library.png) |

## Documentation

- [User Guide](docs/USER_GUIDE.md) - installation, narration, editor context, transfer, backup, and deletion workflows
- [Troubleshooting](docs/TROUBLESHOOTING.md) - common setup, audio, AI, OneDrive, and phone-transfer problems
- [v1.29.1 Release Notes](docs/RELEASE_NOTES_1.29.1.md) - highlights and upgrade notes
- [Version History](VERSION.md) - complete changelog
- [Third-Party Components](THIRD_PARTY_NOTICES.md) - bundled runtime and model information

## Safety And Privacy

Kiskadee does not send novel text or generated audio to an AI or speech cloud service. It does contact the chapter website selected by the user. Phone Transfer serves selected files through a tokenized plain-HTTP address on the local network; use it only on trusted Wi-Fi, treat the link and QR code as a bearer secret, and stop sharing when finished.

Whole-novel deletion is permanent. Kiskadee limits it to recognized direct novel folders, refuses real symbolic links and junctions, protects the novel currently being processed, shows the complete file/size scope, and asks twice before deleting. Keep unrelated files outside recognized novel folders.

Use Kiskadee only with content you are permitted to access and convert. Respect website terms, copyright, and rate limits. The application does not bypass paywalls or access controls.

## Build From Source

Requirements:

- Windows
- .NET SDK compatible with `net10.0-windows`

```powershell
dotnet restore .\Kiskadee\Kiskadee.csproj
dotnet build .\Kiskadee\Kiskadee.csproj -c Release
dotnet run --project .\Kiskadee\Kiskadee.csproj
```

Create a self-contained executable:

```powershell
dotnet publish .\Kiskadee\Kiskadee.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true
```

Generated executables, FFmpeg, optional speech/editor runtimes, models, and release archives are intentionally kept out of Git. The public full bundle includes FFmpeg and the local AI editor; Piper must be installed separately with a voice whose terms you accept.

## Project License

This repository does not currently contain a project-level license. The published release is intended for people to download and use, but redistribution or modification rights for Kiskadee itself have not been granted. Contact the repository owner before redistributing Kiskadee or publishing a derivative. Third-party components remain governed by their own licenses and notices.

## Getting Help

Check [Troubleshooting](docs/TROUBLESHOOTING.md), then [open a GitHub issue](https://github.com/Kevin-Oudai/kiskadee/issues) with the Kiskadee version, the affected workflow, and the relevant error text. Remove private paths, URLs, and novel text before sharing logs.
