# Kiskadee

Windows Forms app that walks web chapter pages, extracts readable text, follows the next chapter link, and saves each chapter as audio.

## Run

```powershell
dotnet run --project .\Kiskadee\Kiskadee.csproj
```

## Build Portable Exe

Create a self-contained Windows executable:

```powershell
dotnet publish .\Kiskadee\Kiskadee.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true
```

For sharing, put the published `Kiskadee.exe` beside the `tools` folder and bundled `ffmpeg` folder so Piper voices, MP3 conversion, and the local AI editor bundle are available.

## Usage

1. Paste a supported chapter URL, or choose one from the saved URL dropdown.
2. Choose an output base folder. If no default is saved, Kiskadee prompts you to choose one on startup.
3. Set the starting chapter number and delay range.
4. Choose a Piper voice.
5. Click `Start`.

The app creates a subfolder named after the novel slug in the URL. Progress is saved in that novel folder as `chapter_tts_progress_<novel-slug>.json`.

## Audio Format

Piper writes WAV files, then `ffmpeg` converts each chapter to MP3 when `MP3 via ffmpeg` is checked. The app enforces a `20 GB` budget under the configured output base folder.

## Controls

- `Pause` waits between steps without losing progress.
- `Stop` requests cancellation. If speech synthesis is actively writing a chapter, it may finish that chapter before stopping.
- `App Settings` lets you set, save, or clear the default output folder used on future launches.
- `Max chapters, 0 = all` is useful for testing one or two chapters before running a full novel.
- `Editor cleanup before TTS` applies conservative punctuation, spacing, capitalization, duplicate-word, and common contraction fixes before audio generation. It also writes likely recurring character names to `editor_name_glossary_<novel>.txt` in the novel output folder for review.
- `Local AI editor before TTS` starts the bundled `tools\ai-editor` llama.cpp runtime and uses the local GGUF model as a strict copy editor. Kiskadee validates AI output and falls back to non-AI cleanup if the model output looks unsafe.
- `AI Bundle` in `App Settings` checks whether the local AI editor runtime and model are installed beside the app.
- `Auto audio workers` chooses a safe MP3 worker count from the computer's CPU, up to `4`. Turn it off to set a manual MP3 worker count from `1` to `20`.
- Fetched chapter text is spooled to restart-safe `tts-text-queue` files so scraping can continue while text-to-speech conversion catches up.
- On resume, queued text metadata is used to continue new fetching after the last contiguous queued chapter instead of refetching saved text.
- Kiskadee uses one persistent Piper process for normal runs. Text chapters are fed to that single Piper queue one at a time.
- MP3 workers convert Piper's completed temporary WAV files with ffmpeg and publish the final audio.
- Audio conversion uses temporary working files and publishes completed audio at the end, which reduces conflicts from Stop/cancel, OneDrive sync, and parallel workers.
- When the scraper reaches a page with no next link, it finishes queued audio work and then stops automatically.
- The log shows per-chapter timing for queued text loading, Piper, ffmpeg, audio publishing, manifest/state updates, and total worker time.
- The same log output is appended to root `Kiskadee.log` beside the executable for later analysis.
- If Windows locks an individual chapter file, the run logs the problem, keeps that chapter's queued text, and continues. Resume can retry it later.
- `Phone Transfer` can be opened while scraping is running. It uses file-system change events plus fallback refresh, patches only changed title/file-list rows, excludes files still being written, and shows a QR code for a temporary same-Wi-Fi download page.
- `First 50`, `First 100`, and `All` select batches for the currently selected title. After a successful 50/100 transfer, the next same-size batch is selected automatically.
- The phone page downloads one ZIP container containing all selected audio files. After the ZIP finishes downloading successfully, selected originals are moved to titled batch folders under `_phone_transfer_backup` instead of being permanently deleted. Older timestamp-only backup folders are renamed with inferred titles during backup scans.
- `Open Backup` opens the transfer backup folder. `Restore Backup` moves backed-up audio files back into their original output folders without overwriting existing files.
- `Purge Old Backups` deletes transfer backup batches older than 30 days after confirmation.
- Phone Transfer shows backup file count, size, and batch count so storage buildup is visible.
- `Missing Audio` lists manifest entries whose audio is missing from both the output folder and transfer backup, then regenerates only the checked chapters.
- Resume saves a generated-audio manifest and checks that expected audio exists in either the output folder or transfer backup. If a file is missing from both, the app resumes from that missing chapter and regenerates it.
- Scrape interruptions are logged in the novel output folder as `scrape_errors_<novel>.jsonl`; parser failures also save debug HTML under `scrape-debug`.
- If Windows denies access to the output folder, choose a normal folder you own, such as `Documents\Kiskadee Audio`, and avoid protected or currently syncing OneDrive folders.
