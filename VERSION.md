# Version

Current version: 1.29.1

Version numbering continues from the original Python-script lineage.

## Version Policy

Use semantic versioning:

- Patch: bug fixes, parser updates, small UI adjustments.
- Minor: new user-facing features or new supported sites.
- Major: breaking workflow, state-file, or output-format changes.

When program behavior changes, update:

- `Kiskadee/Kiskadee.csproj`
- this file's current version and changelog

## Changelog

### 1.29.1 - 2026-08-01

- Fixed `Delete Entire Novel...` silently ignoring clicks while another novel was processing or Phone Transfer was rescanning audio. Existing legacy novels with progress, manifest, or scrape-state files remain supported.
- Phone Transfer now opens the guarded deletion review for an inactive selected novel during generation or Missing Audio repair, while the exact active novel remains protected at every deletion validation stage. Active transfers and backup actions show an explicit busy message instead of an unresponsive button.
- Added immediate request logging, legacy-state preflight feedback, and visible handoff failure messages so the deletion flow cannot fail silently.
- Kept the backup-deletion workflow busy from its initial scope scan through confirmation and completion, preventing another deletion handoff or form close during that review.

### 1.29.0 - 2026-08-01

- Added `Delete Entire Novel...` directly to Phone Transfer's `Choose audio` section. It hands the exact selected title to the guarded Novel Library with that novel pre-checked and focused.
- Preserved the two default-No confirmations, final scope revalidation, ownership/link guards, exact transfer-backup cleanup, and prefix-similar novel protection. The request stays bound to Phone Transfer's original exact output root/path and is disabled for loose root audio and while scanning, sharing, backup work, scraping, or repair is active.

### 1.28.1 - 2026-08-01

- Removed asterisk formatting markers from the final text sent to every speech engine, so effects such as `*thud*`, `**BAM**`, and `***CRASH!***` are spoken without audible star/asterisk characters while retaining the effect words.

### 1.28.0 - 2026-08-01

- Added a persistent per-novel character directory with idempotent chapter observations, aliases, occurrence and chapter counts, explicit gender/description evidence, conflict handling, legacy glossary import, and occurrence-ranked JSON and Markdown files.
- Kept each novel's character directory loaded for the processing session and supplied a bounded, relevance-ranked context to every local AI editor chunk; pronouns are corrected only when the referent is clear and saved evidence is high-confidence.
- Added the visible `Character list` action for opening the current novel's readable, occurrence-ranked directory.
- Added a `Manage Novels` library with checked selection, exact file/size previews, two default-No confirmations, scope revalidation, OneDrive-aware link protection, and permanent whole-novel deletion.
- Whole-novel deletion also removes exact-name phone-transfer backup subtrees across every batch, while preserving similarly named novels, mixed batches, and the backup root.
- Added `.kiskadee-novel.json` ownership markers and refused to claim populated, unrelated output folders so the deletion library only manages recognized Kiskadee novels.

### 1.27.0 - 2026-07-29

- Added a smooth activity-log transition that promotes the live log to the top of the workflow when generation or Missing Audio repair starts, then returns it to the bottom on Stop, completion, or failure.
- Replaced backup folder-selection dialogs with a visible, multi-select transfer-backup manager showing title, saved date, file count, and size.
- Added direct `Restore Selected` and confirmed `Delete Selected` actions with collision-safe restore names, OneDrive-aware link and path-containment checks, exact deletion scope, and transfer/backup concurrency guards.

### 1.26.0 - 2026-07-29

- Added fast built-in Windows TTS as the recommended default speech engine, with installed Windows voice discovery, saved engine/voice/rate settings, direct WAV generation, and the existing MP3 pipeline.
- Kept Piper available as an optional neural speech engine while moving normal runs and Missing Audio repair onto one shared speech-engine abstraction.
- Completely redesigned the main window around the source, narration, chapter-processing, activity, and library workflows, and made Phone Transfer modeless so run controls remain accessible.
- Redesigned Phone Transfer into clear selection, secure-download, and backup steps with copy-link, archive preparation, transfer progress, and more useful status messaging.
- Replaced the fixed 15-minute transfer cutoff with a 60-minute inactivity window that pauses throughout archive preparation and active downloads.
- Added one-time prepared ZIP reuse, guarded downloads, HTTP byte-range resume support, and safe large-file response lengths for interrupted multi-gigabyte transfers.
- Fixed Missing Audio repair acquiring the same output-file lock twice.

### 1.25.0 - 2026-07-07

- Added managed local AI editor support using a bundled `tools\ai-editor` llama.cpp runtime and GGUF model.
- Added a `Local AI editor before TTS` run option, AI bundle status check, strict copy-editor prompt, chapter chunking, output validation, and fallback to the offline editor cleanup.
- Updated release packaging guidance for full bundles that include the app, Piper tools, and the local AI editor bundle without committing binaries to Git.

### 1.24.0 - 2026-07-07

- Added optional editor cleanup before TTS to improve line-by-line translated text with conservative spacing, punctuation, capitalization, duplicate-word, and common contraction fixes.
- Editor cleanup detects likely recurring character names and maintains an `editor_name_glossary_<novel>.txt` file in the novel output folder for review.

### 1.23.1 - 2026-07-07

- Moved the default output folder controls from the Preferences menu into an App Settings section in the main window.
- Removed the Preferences menu so output-folder settings are managed from the visible settings panel.

### 1.23.0 - 2026-07-07

- Removed the OneDrive-specific hardcoded audio output folder default.
- Added a Preferences menu for setting, saving, or clearing the default audio output folder.
- Kiskadee now prompts for a default output folder when no saved output folder preference exists.

### 1.22.0 - 2026-07-07

- Phone Transfer backup batch folders now include the selected novel title before the timestamp so backups are easier to identify in Explorer.
- Older timestamp-only backup batch folders are renamed with inferred novel titles during backup scans, while restore and purge still recognize both naming formats.

### 1.21.0 - 2026-07-07

- Added NovelArrow chapter parsing for Next.js serialized chapter payloads, including chapter title/content extraction and next-chapter URL reconstruction.
- NovelArrow `/chapter/{novel}/{chapter}` URLs now use the novel slug for the output folder instead of the generic `novel` fallback.

### 1.20.1 - 2026-06-04

- Reduced the default Piper speed and capped the fastest synthesis scale to avoid slurred or babbled speech from overly aggressive speed settings.
- Cleaned TTS input more defensively by normalizing punctuation, stripping invisible characters, removing URLs, and collapsing noisy symbol runs before sending text to Piper.
- Piper WAV output is now checked for matching completion output, stable file size, and a valid RIFF/WAVE header before MP3 conversion starts; failed checks restart Piper and retry the chapter once.

### 1.20.0 - 2026-05-19

- Reworked conversion into a two-stage queue with exactly one persistent Piper process for normal runs.
- Piper now processes text chapters one at a time into temporary WAV files, then separate MP3 workers convert and publish those WAV files.
- The UI worker setting now controls MP3 conversion workers, while Piper remains a single shared process.

### 1.19.0 - 2026-05-19

- Changed audio workers to keep persistent Piper processes alive and feed them queued JSON jobs instead of launching Piper once per chapter.
- Piper voice models are now loaded once per active worker session and reused across multiple chapters.
- Reduced Auto audio-worker selection to a safer maximum of `4` persistent Piper workers to avoid CPU/RAM contention.

### 1.18.8 - 2026-05-19

- Added a persistent root `Kiskadee.log` file beside the executable for later analysis.
- The root log appends every in-app log line, including verbose conversion timing.
- Root logging is diagnostic-only and will not interrupt scraping if the log file is temporarily unavailable.

### 1.18.7 - 2026-05-19

- Added verbose per-chapter timing logs for queued text loading, Piper, ffmpeg, audio publishing, manifest/state updates, and total worker time.
- Logs active speech job count and estimated output size when TTS starts.
- Logs temporary and final audio file sizes so conversion bottlenecks are easier to identify.

### 1.18.6 - 2026-05-19

- End-of-content scraping now explicitly wakes all audio workers and waits for queued audio to finish.
- Added logs showing that the final chapter was reached and the run will stop automatically.
- The UI returns to Idle after queued audio work drains, without requiring the Stop button.

### 1.18.5 - 2026-05-19

- Resume now reads queued text metadata and advances the fetch pointer past contiguous saved text chapters.
- Restarted runs no longer refetch chapters that already have queued text files.
- Audio progress tracking still starts from the saved incomplete chapter, so queued chapters can finish converting normally.

### 1.18.4 - 2026-05-19

- Increased file-access retries around output publishing, queued text, manifest/state, wait-state, debug HTML, and scrape error logs.
- Path-access failures on individual queued chapters are now logged and skipped without crashing the run.
- Queued text is kept when file access blocks completion, so Resume can retry the chapter later.

### 1.18.3 - 2026-05-19

- Conversion now writes Piper/ffmpeg output in unique temporary folders before publishing completed audio files.
- Stop/cancel now kills active Piper and ffmpeg child processes so they do not keep chapter files locked.
- Added per-output-file locking and short retries for transient file-access conflicts.

### 1.18.2 - 2026-05-19

- Added a writable-folder check before starting runs or missing-audio repair.
- Replaced raw path-access failures with a clearer prompt that shows the blocked path and Windows error.
- Settings and URL-history save failures are now logged instead of stopping a scrape.

### 1.18.1 - 2026-05-19

- Raised the Auto and manual audio-worker cap to `20`.
- Auto worker count now uses the full logical CPU count instead of half the logical CPU count.

### 1.18.0 - 2026-05-19

- Made queued fetched text restart-safe by writing metadata sidecars beside `tts-text-queue` files.
- Resume now requeues saved text files before fetching new chapters, so stopped runs do not waste already fetched text.
- Raised the Auto audio-worker cap from `6` to `12`.

### 1.17.0 - 2026-05-19

- Changed the scrape/TTS pipeline so fetching can continue while text-to-speech conversion catches up.
- Fetched chapter text is now spooled to `tts-text-queue` files before conversion.
- The in-memory TTS channel now carries lightweight job metadata instead of full chapter text.
- Worker scaling still uses `3` pending chapters as the pressure trigger, but that trigger no longer blocks new chapter fetching.

### 1.16.2 - 2026-05-19

- Reworked audio conversion scheduling to keep the TTS queue capped at `3` queued chapters.
- Audio workers now activate progressively as the TTS queue fills, up to the selected auto/manual worker limit.
- Removed the larger `workerCount * 4` queue cap from `1.16.1`.

### 1.16.1 - 2026-05-19

- Increased the bounded TTS queue capacity from `workerCount * 2` to a larger calculated cap.
- The TTS queue now allows at least `12` queued chapters, normally `workerCount * 4`, capped at `64`.
- Added startup logging for the active TTS queue cap.

### 1.16.0 - 2026-05-19

- Replaced the fixed `3` audio-worker limit with an `Auto` worker mode and manual worker-count override.
- `Auto` now chooses a conservative worker count from the computer's logical CPU count.
- Saved the selected audio-worker mode/count between runs.
- Kept the audio queue bounded to the active worker count and added current-run worker reduction for likely system-pressure failures.

### 1.15.1 - 2026-05-19

- Replaced the generic document/audio logo with a stylized Kiskadee bird mark in the app header and executable icon.

### 1.15.0 - 2026-05-19

- Renamed the app and executable to `Kiskadee`, using the standard spelling for the bird.

### 1.14.0 - 2026-05-19

- Renamed the app from the old site-specific name to a neutral portable app name.
- Removed installer scripts and switched current distribution back to a portable executable plus the local `tools` folder.
- Rebuilt the root executable for portable use.

### 1.13.0 - 2026-05-19

- Added three concurrent audio workers so multiple queued chapters can be converted at the same time.
- Kept resume progress ordered when parallel audio workers finish chapters out of order.
- Tracked active speech generation together so the progress indicator stays visible until all active conversions finish.

### 1.12.2 - 2026-05-18

- Fixed right-side dashboard clipping by folding run option checkboxes into `Run Settings`.
- Reduced command button spacing so all action buttons remain visible at the normal window size.
- Added scroll protection to the right rail for smaller window heights.

### 1.12.1 - 2026-05-18

- Reworked the main window into a cleaner two-column dashboard layout.
- Increased header height and changed header label sizing so title, subtitle, status, and storage text are not clipped.
- Moved run settings and actions into a compact command panel to reduce full-width clutter.
- Kept source and logs in the main workspace for easier scanning.

### 1.12.0 - 2026-05-18

- Refreshed the main GUI with a branded header, storage status, cleaner sections, stronger action hierarchy, and dark log panel.
- Refreshed Phone Transfer with matching header, polished panels, and styled primary/secondary actions.
- Added release publishing and per-user installer/uninstaller PowerShell scripts.
- Installer creates Start Menu/Desktop shortcuts and a current-user uninstall entry.

### 1.11.0 - 2026-05-18

- Added Phone Transfer quick selection buttons for first `50`, first `100`, and all visible audio files for the selected title.
- Added next-batch auto-selection after successful `50` or `100` file transfers.
- Replaced frequent Phone Transfer polling with a `FileSystemWatcher` refresh path plus fallback polling.
- Added a `20 GB` storage budget guard for generated audio, parser debug HTML, and temporary transfer ZIP containers.
- Removed the unused `System.Speech` package reference.
- Added generated app/window icon assets and an SVG logo asset.
- Moved URL history and storage-budget logic into focused helper classes.
- Updated ZIP wording to describe it as a single-download container rather than a compression feature.

### 1.10.0 - 2026-05-18

- Added Phone Transfer backup status showing backed-up file count, size, and batch count.
- Added `Restore Backup` to move files from transfer backup batches back into their original output folders without overwriting existing files.
- Added `Purge Old Backups` to delete transfer backup batches older than 30 days after confirmation.
- Added a `Missing Audio` view that lists manifest entries missing from both output and transfer backup.
- Added selected missing-chapter regeneration from the manifest repair view.

### 1.9.0 - 2026-05-18

- Phone Transfer now moves originals to `_phone_transfer_backup` after a successful ZIP download instead of permanently deleting them.
- Added an `Open Backup` button in Phone Transfer.
- Phone Transfer excludes `_phone_transfer_backup` from future transfer scans.
- Added a generated-audio manifest for resume safety.
- Resume now checks whether expected audio still exists in the output folder or transfer backup before trusting saved progress.
- If expected audio is missing, resume restarts from the missing chapter URL and regenerates it.

### 1.8.2 - 2026-05-17

- Moved Phone Transfer file scanning off the UI thread.
- Phone Transfer now patches changed title and file-list rows instead of clearing and rebuilding the controls.
- Preserves checked file state while applying incremental list updates.

### 1.8.1 - 2026-05-17

- Fixed Phone Transfer flicker by checking whether the completed audio file set changed before rebuilding the title and file lists.

### 1.8.0 - 2026-05-17

- Changed Phone Transfer to send selected audio files as one ZIP archive.
- Removed the playlist download flow from Phone Transfer.
- Original selected files are deleted from the computer only after the ZIP archive response finishes successfully.

### 1.7.0 - 2026-05-17

- Phone Transfer can now be opened while scraping/TTS is running.
- Phone Transfer auto-refreshes completed audio files and excludes files that are still being written or recently modified.
- Added a one-tap `Download All` phone page action that starts all selected audio downloads and then downloads the playlist.
- Updated generated playlists to include the playlist title and same-folder relative audio paths.
- Added structured scrape interruption logging to `scrape_errors_<novel>.jsonl`.
- Added retry/resume behavior for retryable HTTP, rate-limit, timeout, and network failures.
- Added manual retry prompting for 403 responses and debug HTML capture for parser failures.

### 1.6.0 - 2026-05-17

- Added start chapter URL history.
- The URL field is now an editable dropdown populated from recent start URLs.
- URL history is saved locally under the user's AppData folder.

### 1.5.1 - 2026-05-17

- Hardened Phone Transfer by binding the temporary server only to the selected private/local IP address instead of all network interfaces.
- Added a 15-minute auto-expiry for active phone transfer links.
- Added conservative security headers to transfer responses.

### 1.5.0 - 2026-05-17

- Added an M3U playlist download to Phone Transfer.
- The playlist file is named from the selected book/title and references the selected audio filenames.
- The phone page now prompts downloading the playlist first, then the individual audio files.

### 1.4.1 - 2026-05-17

- Fixed Phone Transfer layout so the QR panel stays inside the visible right column and the QR code is centered without clipping.

### 1.4.0 - 2026-05-17

- Added a title selector to Phone Transfer so audio files are grouped by novel/title folder before selecting files.
- Sorted titles alphabetically and sorted files by name inside the selected title.

### 1.3.1 - 2026-05-17

- Fixed Phone Transfer QR code display so the full QR image is centered and scannable.

### 1.3.0 - 2026-05-17

- Changed Phone Transfer to download selected audio files one by one instead of bundling multiple files into a ZIP.
- Each original file is deleted from the computer only after that file's individual download finishes successfully.
- Phone transfer page now lists one download button per selected audio file.
- Rebased the C# app version number to continue from the original Python-script lineage.

### 0.2.0 - 2026-05-17

- Added Phone Transfer for local Wi-Fi downloads.
- Selected files are deleted from the computer only after the phone download finishes successfully.
- Multiple selected files are bundled into one temporary ZIP download.
- Added QR-code sharing for the temporary transfer link.

### 0.1.0 - 2026-05-17

- Added initial version metadata.
- Shows the app version in the window title.
- Includes the current C# GUI scraper/TTS app with NovelBin support.
