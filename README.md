# Kiskadee

Kiskadee is a Windows Forms app for turning web novel chapters into local audio files. It walks supported chapter pages, extracts readable text, follows the next chapter link, and uses Piper TTS with optional ffmpeg MP3 conversion.

## Features

- Scrapes supported web chapter pages and resumes saved runs.
- Converts chapter text to audio with Piper.
- Converts WAV output to MP3 with ffmpeg when enabled.
- Queues fetched text safely so scraping and audio conversion can recover after interruptions.
- Provides Phone Transfer for moving completed audio to a phone over local Wi-Fi.
- Keeps transfer backups under `_phone_transfer_backup` with titled batch folders.
- Lists and repairs missing audio from the generated manifest.
- Saves a user-selected default audio output folder through App Settings.
- Optionally applies editor cleanup before TTS and records likely character names for review.

## Run From Source

```powershell
dotnet run --project .\Kiskadee\Kiskadee.csproj
```

## Build Portable Exe

```powershell
dotnet publish .\Kiskadee\Kiskadee.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true
```

For portable use, keep `Kiskadee.exe` beside the `tools` folder so Piper voices are available.

## Version

Current version: `1.24.0`

See [VERSION.md](VERSION.md) for the changelog.
