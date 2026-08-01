# Kiskadee User Guide

This guide covers installation, chapter-to-audio processing, local editing, Phone Transfer, backups, and safe novel removal in Kiskadee 1.29.1.

## Contents

- [Install](#install)
- [Create Audio](#create-audio)
- [Speech And Editor Options](#speech-and-editor-options)
- [Resume, Pause, And Stop](#resume-pause-and-stop)
- [Character Context](#character-context)
- [Phone Transfer](#phone-transfer)
- [Transfer Backups](#transfer-backups)
- [Novel Library](#novel-library)
- [Files And Settings](#files-and-settings)
- [Upgrade Or Remove Kiskadee](#upgrade-or-remove-kiskadee)

## Install

Kiskadee runs on 64-bit Windows.

### Recommended: full bundle

1. Open the [latest GitHub release](https://github.com/Kevin-Oudai/kiskadee/releases/latest).
2. Download `Kiskadee-v1.29.1-win-x64-full.zip` and its checksum file.
3. Extract the ZIP to a folder you own, such as `Documents\Kiskadee`.
4. Run `Kiskadee.exe` from the extracted folder.

The full bundle keeps these components together:

```text
Kiskadee.exe
ffmpeg\
  ffmpeg.exe
tools\
  ai-editor\
THIRD_PARTY_LICENSES\
```

Do not run Kiskadee directly inside the ZIP. Avoid protected locations such as `Program Files`, and use a normal local output folder if OneDrive frequently locks or hydrates files.

### Standalone executable

The standalone EXE includes the .NET runtime and Windows TTS support. It does not contain FFmpeg, Piper voices, or the local AI model. To produce MP3 with this download, place `ffmpeg.exe` in `ffmpeg\` beside Kiskadee or install FFmpeg on `PATH`.

Windows may show a reputation warning for a newly downloaded unsigned application. Verify the SHA-256 checksum against the release checksum file before deciding whether to run it.

## Create Audio

![Main Kiskadee workspace](screenshots/main-window.png)

The main window is organized around three steps.

### 1. Source and destination

- **Start chapter URL** is the first chapter Kiskadee should process.
- **Audio output folder** is the library root. Each novel receives its own subfolder.
- Saved URLs appear in the URL dropdown for later continuation.

Built-in parsers target Slashrealm chapter pages, NovelBin-style `chapter-content` pages, and NovelArrow-style Next.js chapter data. Website layouts change. Start with a chapter limit of one or two whenever trying a new source. If Kiskadee cannot identify the chapter text or next link, stop and review the Activity log rather than repeatedly requesting the page.

### 2. Narration

- Choose **Windows TTS — fast & clear** for the recommended fast, stable local voice.
- Choose one of the installed voices.
- Adjust speech rate and MP3 volume if needed.
- **Choose MP3 workers automatically** selects a conservative MP3 worker count based on the computer.

### 3. Chapter processing

- **Start chapter #** controls the number used in output filenames and saved progress.
- **Chapter limit** controls how many chapters this run may process. `0` continues until there is no next chapter.
- Minimum and maximum request delays reduce repeated load on the source website.
- **Resume saved progress** continues from Kiskadee state and checks that expected audio still exists.
- **Conservative editor cleanup** applies the fast non-AI text cleanup.
- **Local AI copy editor (slow)** enables the optional local model.

MP3 is the application output format and requires FFmpeg. Choose **Start creating audio**. The Activity log moves to the top while work is active and shows fetching, editing, speech, conversion, publishing, and error details.

Kiskadee enforces a 20 GB budget beneath the configured output root. Generated files, queued text, temporary work, and transfer backups all contribute to that budget.

## Speech And Editor Options

### Windows TTS

Windows TTS is free, offline, fast, and the recommended default. Available voices come from Windows. Add another voice through Windows language or speech settings if the voice list is empty or does not contain the language you need.

### Piper

Piper is an optional local neural speech engine. It is not included in the public full bundle because each runtime and voice can carry separate redistribution terms. A user-supplied installation requires `piper.exe` and its runtime beneath `tools\piper\piper`, plus a matching `.onnx` voice and `.onnx.json` configuration beneath `tools\piper\voices`. Preserve the runtime licenses and voice model card when installing it. Piper can sound more natural but is slower and may occasionally repeat or garble text. Switch back to Windows TTS when speed and intelligibility matter most.

### Conservative editor cleanup

The built-in cleanup performs punctuation, spacing, capitalization, contraction, duplicate-word, and formatting fixes without intentionally rewriting the story. Asterisk emphasis markers are removed before every speech engine, so effects such as `*thud*` retain the word without speaking the stars.

### Local AI copy editor

The optional local AI editor starts the bundled llama.cpp runtime and uses the local GGUF model as a constrained copy editor. It can improve awkward translated prose, but it adds substantial processing time and can still make mistakes.

Kiskadee rejects model output that is empty, implausibly short or long, contains model commentary, or loses detected character names. When validation fails, narration continues with the non-AI cleaned text.

Use **Check AI files** to see whether the runtime and model are installed correctly.

## Resume, Pause, And Stop

- **Pause** waits between processing steps without discarding progress.
- **Stop** cancels active work. Finished files and queued source text remain available for Resume.
- **Resume saved progress** uses the progress and audio manifest in the novel folder.
- If a manifest entry has disappeared from both the output folder and transfer backup, Resume returns to the first missing chapter.
- **Repair Missing Audio** lists missing manifest entries and regenerates only the checked chapters.

Kiskadee writes speech and MP3 data to temporary locations, then publishes completed files. A partial conversion should not replace a previously completed chapter.

## Character Context

Every processed chapter updates a persistent character directory in the novel folder:

- `editor_character_directory_<novel>.md` is a readable occurrence-ranked list.
- `editor_character_directory_<novel>.json` stores aliases, counts, chapter observations, descriptions, explicit gender evidence, confidence, and conflicts.

The directory stays loaded during the current novel session and is updated rather than reloaded for every chapter. Recurring characters appear above single-appearance names. The local AI editor receives a bounded excerpt prioritizing names present in the current chapter and frequent established characters.

Pronouns are corrected only when the referent is unambiguous and saved evidence has high confidence. Unknown or conflicting cases are left unchanged. Use **Character list** to open the readable file. Stop Kiskadee before setting `manualGender` or `manualDescription` overrides in JSON.

## Phone Transfer

![Phone Transfer window](screenshots/phone-transfer.png)

Phone Transfer sends finished audio to another device on the same trusted private network.

1. Choose a novel from **Title**.
2. Check individual files or use **First 50**, **First 100**, or **Select All**.
3. Choose **Create Secure Link** and confirm the selected scope.
4. Open the displayed address or scan the QR code from the phone.
5. Download the prepared ZIP.

The link is a bearer secret served over plain HTTP. It expires after 60 minutes without activity. Archive preparation and an active download do not expire, and byte-range requests allow an interrupted download to resume while the link remains available.

Kiskadee does not upload the archive to a cloud host. Windows Firewall may ask whether the app may accept private-network connections; public-network access is not required. Stop sharing after the transfer finishes.

After a successful ZIP download, selected originals move into `_phone_transfer_backup` instead of being permanently deleted.

## Transfer Backups

Phone Transfer shows backup batches with title, saved date, file count, and size.

- **Restore Selected** returns checked batches to their original relative paths. Existing destination files are preserved with numbered suffixes.
- **Delete Selected** permanently removes only the checked batches after two default-No confirmations.
- **Open Folder** opens the backup root in Explorer.

Do not close Phone Transfer during a restore or backup deletion. Kiskadee disables conflicting work and reports when the backup workflow is busy.

## Novel Library

![Novel Library window](screenshots/novel-library.png)

Choose **Manage Novels** to review recognized novel folders. The list shows title, folder, last modification time, audio count, size, and safety status. Total file counts appear in selection and deletion-scope summaries.

Whole-novel deletion is permanent and includes every file inside the recognized novel folder plus exact-name copies under transfer-backup batches. Safeguards include:

- only direct recognized Kiskadee novel folders are eligible
- real symbolic links and junctions are refused
- similarly prefixed novels are not included
- mixed backup batches preserve unrelated novels
- the exact novel currently being generated or repaired remains protected
- the complete file and byte scope is calculated again before deletion
- two confirmations use **No** as the default choice

Phone Transfer also provides **Delete Entire Novel...** for the currently selected title. It opens the same guarded Novel Library with that exact novel checked and focused. An inactive novel can be reviewed while another novel is processing; the active novel cannot be deleted.

## Files And Settings

Kiskadee stores user settings and URL history under:

```text
%APPDATA%\Kiskadee\
```

The selected output root contains one folder per novel. Typical novel files include:

```text
.kiskadee-novel.json
chapter_tts_progress_<novel>.json
chapter_audio_manifest_<novel>.json
tts-text-queue\
editor_character_directory_<novel>.json
editor_character_directory_<novel>.md
chapter_0001_....mp3
```

The root `Kiskadee.log` beside the executable records run activity. Novel-specific scrape errors are stored in the novel folder. Logs can include URLs, titles, and local paths; redact private information before sharing them.

## Upgrade Or Remove Kiskadee

### Upgrade

1. Stop active work and close Kiskadee.
2. Download and verify the new release.
3. Extract it to a new folder or replace the old application files.
4. Keep the existing audio output folder separate and unchanged.

Saved AppData settings and novel state continue across upgrades.

### Remove

Close Kiskadee, then remove the application folder. Generated audio stored outside that folder remains wherever you selected it; output stored inside the application folder is removed with it. Remove `%APPDATA%\Kiskadee` separately only if you also want to clear saved application settings and URL history.

For common problems, continue with [Troubleshooting](TROUBLESHOOTING.md).
