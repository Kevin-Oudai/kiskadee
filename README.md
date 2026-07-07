# Kiskadee

Kiskadee is a Windows Forms app for turning supported web novel chapters into local audio files. It extracts chapter text, follows the next chapter link, optionally cleans or edits rough translated prose, and generates audio with bundled local tools.

Current version: `1.25.0`

## What Is Included

- Web novel scraper with saved URL history and resume support.
- Piper text-to-speech using the bundled `tools\piper` folder.
- MP3 conversion using bundled `ffmpeg\ffmpeg.exe` or an installed `ffmpeg` on PATH.
- Optional offline editor cleanup for spacing, punctuation, capitalization, repeated words, and common contraction fixes.
- Optional managed local AI editor using the bundled `tools\ai-editor` llama.cpp runtime and GGUF model.
- Phone Transfer for moving completed audio to a phone over local Wi-Fi.
- Transfer backups under `_phone_transfer_backup` with titled batch folders.
- Missing Audio repair from the generated audio manifest.

## Recommended Install

Download the latest release from:

https://github.com/Kevin-Oudai/kiskadee/releases

Use the full Windows bundle when available:

- `Kiskadee-v<version>-win-x64-full.zip`

That bundle is intended to contain:

```text
Kiskadee.exe
ffmpeg\
  ffmpeg.exe
tools\
  piper\
    piper\
      piper.exe
    voices\
      *.onnx
      *.onnx.json
  ai-editor\
    runtime\
      llama-server.exe
      *.dll
    models\
      qwen2.5-1.5b-instruct-q4_k_m.gguf
```

Install steps:

1. Extract the zip to a normal folder you own, for example `Documents\Kiskadee`.
2. Keep `Kiskadee.exe` beside the `tools` and `ffmpeg` folders.
3. Run `Kiskadee.exe`.
4. In `App Settings`, choose a default output folder for generated audio.
5. Click `AI Bundle` to confirm whether the local AI editor runtime and model are installed.

Avoid extracting the app into protected Windows folders. If OneDrive causes file locks, use a normal local folder such as `Documents\Kiskadee Audio` for generated audio.

## Upgrade

1. Close Kiskadee.
2. Download the newest release bundle.
3. Extract it over the old app folder, or extract it to a new folder.
4. Keep your generated audio output folder separate from the app folder.

Kiskadee stores user settings under your Windows app data folder, so the default output folder and run preferences survive app upgrades.

## Basic Use

1. Paste a supported chapter URL into `Start chapter URL`.
2. Choose or confirm the default output folder in `App Settings`.
3. Choose a Piper voice.
4. Set `Start #` and `Max chapters`.
   - `Max chapters = 0` means keep going until the novel has no next chapter link.
   - Use a small number first when testing a new site or novel.
5. Choose cleanup/editing options.
6. Click `Start`.

Kiskadee creates one subfolder per novel under the output folder. Progress, manifests, queued text, logs, and repair metadata are saved inside that novel folder.

## Editor Options

Kiskadee has two editor layers:

- `Editor cleanup before TTS`: fast offline cleanup. It does not rewrite the story. It fixes conservative text problems and records likely names in `editor_name_glossary_<novel>.txt`.
- `Local AI editor before TTS`: starts the bundled local llama.cpp editor model and asks it to act strictly as a copy editor.

The local AI editor prompt tells the model to:

- fix grammar, spelling, punctuation, spacing, awkward literal translation, and broken line-by-line wording
- preserve plot, meaning, dialogue, character names, chapter order, and point of view
- return only the edited passage
- avoid summaries, explanations, censorship, or added scene details

Kiskadee also validates AI editor output. If the edited text is empty, too short, too long, contains model commentary, or drops detected character names, Kiskadee rejects that AI output and continues with the non-AI cleaned text.

For rough machine-translated novels, enable both editor options:

```text
Editor cleanup before TTS
Local AI editor before TTS
```

The first pass normalizes the text and detects names. The second pass lets the local model improve grammar and wording before Piper reads it.

## AI Editor Bundle

The AI editor is fully local. Kiskadee does not need an OpenAI account, Ollama install, LM Studio install, or cloud service.

The managed bundle uses:

- Runtime: portable `llama-server.exe` from llama.cpp.
- Default model: `qwen2.5-1.5b-instruct-q4_k_m.gguf`.

If `Local AI editor before TTS` is enabled but the bundle is missing, Kiskadee logs the missing files and continues without AI editing. Use the `AI Bundle` button in `App Settings` to see the expected paths.

## Phone Transfer

Use `Phone Transfer` after audio files are generated.

- Select files by title and batch size.
- Scan the QR code from your phone while both devices are on the same Wi-Fi network.
- Download the ZIP from the phone page.
- After transfer, Kiskadee moves originals into `_phone_transfer_backup` instead of permanently deleting them.
- Use `Restore Backup` if you need to move backed-up files back into the output folder.

## Missing Audio Repair

Use `Missing Audio` when files are missing from both the output folder and the phone-transfer backup.

Kiskadee reads the audio manifest, lists missing chapters, and regenerates only the checked chapters.

## Build From Source

Requirements:

- Windows
- .NET SDK compatible with `net10.0-windows`

Run from source:

```powershell
dotnet run --project .\Kiskadee\Kiskadee.csproj
```

Build a portable executable:

```powershell
dotnet publish .\Kiskadee\Kiskadee.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true
```

The repository intentionally does not track generated executables, Piper tools, llama.cpp runtime files, AI models, or release zips. Those belong in release assets, not Git.

## Changelog

See [VERSION.md](VERSION.md).
