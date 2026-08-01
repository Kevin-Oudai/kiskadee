# Updates

## Completed In 1.29.1

- Fixed `Delete Entire Novel...` doing nothing when another novel was processing or a background Phone Transfer rescan was underway.
- Existing novels created by older Kiskadee versions are recognized from their exact progress, audio-manifest, scrape-wait, or scrape-error state files; the selected folder is checked before the deletion review opens.
- An inactive novel can now be reviewed and deleted while a different novel is processing. The exact active novel is marked in use and rechecked as protected before every destructive stage.
- Active transfers and backup actions now produce a clear busy message, and request/handoff failures are logged and shown instead of being silently discarded.
- Backup deletion now owns its busy state from the first scope scan through both confirmations and completion, so the window cannot close or hand off to whole-novel deletion midway through review.

## Completed In 1.29.0

- Added `Delete Entire Novel...` beside the file-selection controls in Phone Transfer's `Choose audio` section.
- The currently selected title is resolved as an exact direct novel folder, then opened pre-checked and focused in Novel Library for a clear review-and-delete flow.
- The selection remains bound to the immutable output root used by that Phone Transfer window, so editing the main output field cannot redirect a same-named novel deletion to another folder.
- The existing two default-No confirmations and final scope revalidation remain mandatory. Whole-novel deletion removes the marked novel folder and exact matching transfer backups while preserving other and similarly named novels.
- The action is unavailable for loose audio files and while file scanning, secure sharing, backup restore/deletion, scraping, or Missing Audio repair is active.

## Completed In 1.28.1

- The universal pre-speech cleanup now strips asterisk formatting from every narration path, including Windows TTS, Piper, normal generation, queued chapters, and Missing Audio repair.
- Sound effects such as `*thud*`, `**BAM**`, and `***CRASH!***` retain their words and punctuation but no longer send star/asterisk characters to the speech engine.

## Completed In 1.28.0

1. Persistent Novel Character Directory

Implemented behavior:

- Each novel now has durable JSON state and an occurrence-ranked Markdown character list.
- The directory records aliases, total occurrences, chapter counts, first/last appearances, descriptions, explicit gender evidence, confidence, conflicts, and per-chapter content hashes.
- The same unchanged chapter can be retried, resumed, or repaired without inflating counts; changed content replaces the old chapter contribution.
- Existing flat editor glossaries are imported as unknown legacy names.
- The directory is loaded once per novel-processing session, updated in memory chapter-by-chapter, and saved atomically with last-good recovery.
- `Character list` opens the readable document from the main window.

2. Character-Aware Local AI Editing

Implemented behavior:

- Every local AI editor chunk receives a bounded character-directory excerpt.
- Characters in the current chapter are prioritized, followed by the highest-occurrence characters.
- The prompt permits a gendered-pronoun correction only for an unambiguous referent with high-confidence explicit evidence.
- Unknown, conflicting, or ambiguous cases remain unchanged, and gender is never inferred from a name.

3. Whole-Novel Library And Deletion

Implemented behavior:

- `Manage Novels` displays recognized novels with title, folder, modified time, audio count, total files, size, and safety status.
- Checked novels require two default-No confirmations that include the complete scanned file and byte scope.
- Scope and contents are revalidated immediately before permanent deletion.
- Deletion removes the complete novel folder and exact-name copies beneath all phone-transfer backup batches.
- Prefix-similar novels, other data in mixed batches, and `_phone_transfer_backup` itself are preserved; empty individual batches are removed.
- Active work, paths outside the library, real symbolic links, and junctions are blocked. OneDrive Files On-Demand placeholders remain supported.
- New and continued novels receive a `.kiskadee-novel.json` ownership marker, and populated unrelated folders are not claimed.

## Completed In 1.27.0

1. Live Activity Focus

Implemented behavior:

- The Activity log moves smoothly to the top of the workflow when a normal run or Missing Audio repair begins.
- Pressing Stop starts the return animation immediately without re-enabling controls before cancellation finishes.
- Natural completion and errors also return the log to its normal position at the bottom.

2. Selectable Backup Manager

Implemented behavior:

- Phone Transfer now displays recoverable backup batches directly with title, saved date, file count, and size.
- Multiple batches can be selected and restored without opening a folder-selection dialog.
- `Delete Selected` permanently removes only the confirmed selected batches.
- Restore keeps destination collisions by adding a suffix and refreshes both the backup manager and completed-audio list.
- OneDrive Files On-Demand backups remain usable while real symbolic links and junctions are rejected from restore and deletion paths.
- Transfers and backup mutations cannot start over one another.

## Completed In 1.26.0

1. Fast And Reliable Windows Speech

Implemented behavior:

- Added Windows TTS using the free voices installed with Windows.
- Windows TTS is the recommended default because it generates speech quickly and avoids neural-model babbling or repeated phrases.
- Piper remains available as an optional neural engine.
- Speech engine, voice, speaking rate, and MP3 volume are saved in app settings.
- Normal chapter generation and Missing Audio repair now use the same speech-engine pipeline.

2. Complete Workflow UI Redesign

Implemented behavior:

- Rebuilt the main window around source and destination, narration, chapter processing, activity, and library actions.
- Added clearer hierarchy, persistent run controls, responsive scrolling, runtime engine guidance, and improved accessibility labels.
- Made Phone Transfer modeless so Pause and Stop remain accessible during a transfer.
- Rebuilt Phone Transfer into choose-audio, secure-download, and backup-management steps.

3. Large Phone Transfer Reliability

Implemented behavior:

- Transfer links now expire after `60` minutes of inactivity instead of `15` minutes from link creation.
- Expiry is suspended for the entire ZIP preparation and active download, regardless of file size.
- Prepared ZIP files are reused for retry instead of rebuilding for every request.
- Added HTTP byte-range responses so interrupted phone downloads can resume.
- Added preparation/download progress, copy-link support, guarded concurrent downloads, and single completion handling.

4. Missing Audio Repair Lock Fix

Implemented behavior:

- Removed a duplicate non-reentrant output lock that could prevent selected missing chapters from completing repair.

## Completed In 1.20.1

1. TTS Audio Clarity Safeguards

Implemented behavior:

- Reduced the default Piper speed and capped the fastest synthesis scale to avoid slurred or babbled speech from overly aggressive speed settings.
- Cleaned TTS input more defensively by normalizing punctuation, stripping invisible characters, removing URLs, and collapsing noisy symbol runs before sending text to Piper.
- Piper WAV output is now checked for matching completion output, stable file size, and a valid RIFF/WAVE header before MP3 conversion starts; failed checks restart Piper and retry the chapter once.

## Completed In 1.20.0

1. Single Piper Queue With MP3 Workers

Implemented behavior:

- Reworked conversion into a two-stage queue with exactly one persistent Piper process for normal runs.
- Piper processes text chapters one at a time into temporary WAV files.
- Separate MP3 workers convert and publish completed WAV files, so ffmpeg can run behind Piper without loading extra Piper instances.
- The UI worker setting now controls MP3 conversion workers while Piper remains a single shared process.

## Completed In 1.19.0

1. Persistent Piper Worker Sessions

Implemented behavior:

- Audio workers now keep Piper processes alive and feed them queued JSON jobs instead of launching Piper once per chapter.
- Piper voice models are loaded once per active worker session and reused across multiple chapters.
- Auto audio-worker selection is capped at `4` persistent Piper workers to avoid CPU/RAM contention.

## Completed In 1.18.8

1. Persistent Root Diagnostic Log

Implemented behavior:

- Added a persistent root `Kiskadee.log` file beside the executable for later analysis.
- The root log appends every in-app log line, including verbose conversion timing.
- Root logging is diagnostic-only and will not interrupt scraping if the log file is temporarily unavailable.

## Completed In 1.18.7

1. Verbose Conversion Timing Logs

Implemented behavior:

- Added per-chapter timing logs for queued text loading, Piper, ffmpeg, audio publishing, manifest/state updates, and total worker time.
- Logs active speech job count and estimated output size when TTS starts.
- Logs temporary and final audio file sizes so conversion bottlenecks are easier to identify.

## Completed In 1.18.6

1. Automatic Stop At Final Chapter

Implemented behavior:

- End-of-content scraping now explicitly wakes all audio workers and waits for queued audio to finish.
- Logs that the final chapter was reached and the run will stop automatically.
- Returns the UI to Idle after queued audio work drains, without requiring the Stop button.

## Completed In 1.18.5

1. Resume Past Queued Text

Implemented behavior:

- Resume now reads queued text metadata and advances the fetch pointer past contiguous saved text chapters.
- Restarted runs no longer refetch chapters that already have queued text files.
- Audio progress tracking still starts from the saved incomplete chapter, so queued chapters can finish converting normally.

## Completed In 1.18.4

1. Non-Crashing Path Access Retries

Implemented behavior:

- Increased file-access retries around output publishing, queued text, manifest/state, wait-state, debug HTML, and scrape error logs.
- Path-access failures on individual queued chapters are logged and skipped without crashing the run.
- Queued text is kept when file access blocks completion, so Resume can retry the chapter later.

## Completed In 1.18.3

1. Safer Audio Conversion Writes

Implemented behavior:

- Conversion now writes Piper/ffmpeg output in unique temporary folders before publishing completed audio files.
- Stop/cancel now kills active Piper and ffmpeg child processes so they do not keep chapter files locked.
- Added per-output-file locking and short retries for transient file-access conflicts.

## Completed In 1.18.2

1. Clearer Path Access Errors

Implemented behavior:

- Added a writable-folder check before starting a run or missing-audio repair.
- Shows the exact blocked path and Windows error when the selected output folder cannot be accessed.
- Logs settings and URL-history save failures without stopping the scrape.

## Completed In 1.18.1

1. Higher Audio Worker Cap

Implemented behavior:

- Raised the Auto and manual audio-worker cap to `20`.
- Auto worker count now uses the full logical CPU count instead of half the logical CPU count.

## Completed In 1.18.0

1. Resume Queued Text And Higher Auto Cap

Implemented behavior:

- Made queued fetched text restart-safe by writing metadata sidecars beside `tts-text-queue` files.
- Resume now requeues saved text files before fetching new chapters, so stopped runs do not waste already fetched text.
- Raised the Auto audio-worker cap from `6` to `12`.

## Completed In 1.17.0

1. Non-Blocking Text Fetch Pipeline

Implemented behavior:

- Changed the scrape/TTS pipeline so chapter fetching can continue while text-to-speech conversion catches up.
- Fetched chapter text is spooled to `tts-text-queue` files before conversion.
- The in-memory TTS channel now carries lightweight job metadata instead of full chapter text.
- Worker scaling still uses `3` pending chapters as the pressure trigger, but this no longer blocks new chapter fetching.

## Completed In 1.16.2

1. Queue-Pressure Worker Scaling

Implemented behavior:

- Reworked audio conversion scheduling so the text-to-speech queue is capped at `3` queued chapters.
- Audio workers now activate progressively as the queue fills, up to the selected auto/manual worker limit.
- Removed the larger `workerCount * 4` queue cap from `1.16.1` because it allowed too much backlog.

## Completed In 1.16.1

1. Larger TTS Queue Cap

Implemented behavior:

- Increased the bounded text-to-speech queue cap from `workerCount * 2` to a larger calculated cap.
- The queue now allows at least `12` queued chapters, normally `workerCount * 4`, capped at `64`.
- Logs the active TTS queue cap at run start.
- Superseded by `1.16.2`, which keeps the queue capped at `3` and scales workers from queue pressure.

## Completed In 1.16.0

1. Configurable Audio Worker Limit

Implemented behavior:

- Replaced the fixed `3` audio-worker limit with an `Auto` setting plus a manual worker-count control.
- Use `Auto` as the default so the app can choose a safe worker count from the computer's CPU capacity.
- In `Auto`, calculates the worker count from `Environment.ProcessorCount`, with a conservative range of `3` to `6` workers.
- Allows manual override from `1` to `12` workers.
- Saves the selected worker mode/count so repeat runs do not need reconfiguration.
- Shows the active worker count in the log at run start.
- Keeps the bounded audio queue tied to the worker count.
- If likely system-pressure failures appear, reduces the worker count automatically for the current run and logs why.

## Completed In 1.15.1

1. Kiskadee Logo

Implemented behavior:

- Replaced the generic logo with a stylized Kiskadee bird mark.
- Updated the SVG asset, executable icon, and runtime-drawn header/window icon.

## Completed In 1.15.0

1. Kiskadee Rename

Implemented behavior:

- Renamed the app and root executable to `Kiskadee`.

## Completed In 1.14.0

1. App Rename And Portable Layout

Implemented behavior:

- Renamed the app away from the old site-specific name.
- Removed the installer scripts because the current distribution is portable.
- Rebuilt the root executable for portable use.

## Completed In 1.12.2

1. Dashboard Button Clipping Fix

Implemented behavior:

- Moved the resume, MP3, and translator-note options into `Run Settings`.
- Removed the separate options card that consumed right-side vertical space.
- Tightened command button heights and spacing so `Missing Audio` remains visible.
- Added right-rail scroll protection for smaller window heights.

## Completed In 1.12.1

1. Dashboard Layout Refinement

Implemented behavior:

- Increased the main header height and label sizing so header text is not cut off.
- Reworked the main screen from stacked full-width panels into a two-column dashboard.
- Kept source and logs in the main workspace.
- Moved run settings, options, and command buttons into a compact right-side panel.
- Reduced horizontal clutter on wide screens.

## Completed In 1.12.0

1. Professional GUI Refresh

Implemented behavior:

- Added a branded main-window header with logo, app name, versioned title, status, and storage usage.
- Reworked the main window into cleaner `Source`, `Run Settings`, options, actions, and log areas.
- Updated action buttons with primary, secondary, and danger visual hierarchy.
- Switched the log panel to a darker professional console style.
- Refreshed Phone Transfer with the same color language, branded header, cleaner panels, and styled actions.

2. Distributable Package And Installer

Implemented behavior:

- Added `installer/Publish-Release.ps1` to create a Windows release package.
- Added `installer/Install-Kiskadee.ps1` for per-user installation.
- Added `installer/Uninstall-Kiskadee.ps1` for cleanup.
- Installer creates Start Menu and Desktop shortcuts.
- Installer registers a current-user uninstall entry.
- Publish script copies local `tools` and `ffmpeg` folders when present.

## Completed In 1.11.0

1. Phone Transfer Bulk Selection Buttons

Implemented behavior:

- Added `First 50`, `First 100`, and `All` selection buttons for the currently selected title.
- Batch selection respects the visible title file order and excludes `_phone_transfer_backup`.
- The selected count updates immediately after quick selection or manual checkbox changes.
- After a successful `50` or `100` file transfer, the next same-size batch for that title is selected automatically.

2. Remove Unused Speech Dependency

Implemented behavior:

- Removed the unused `System.Speech` package reference.
- Confirmed `dotnet build` passes without the package.

3. Event-Based Phone Transfer Refresh

Implemented behavior:

- Replaced frequent 5-second transfer-list polling with `FileSystemWatcher`.
- Added debounce so bursts of file changes trigger one refresh.
- Kept a slower fallback refresh if the watcher is unavailable.
- Kept ready-file checks so files still being written do not appear too early.

4. Program Storage Limit

Implemented behavior:

- Added a `20 GB` budget guard under the configured output base folder.
- Checks run before audio generation, parser debug HTML saves, and temporary phone-transfer ZIP container creation.
- Storage warnings show current usage, operation estimate, and the program limit.
- Backup purge remains available because it frees space.

5. Code Organization Cleanup

Implemented behavior:

- Moved URL history into `UrlHistoryStore`.
- Moved storage-budget calculations into `ProgramStorageBudget`.
- Added `AppLogo` as a focused icon generator instead of embedding drawing logic in the forms.

6. ZIP Purpose And Efficiency

Implemented behavior:

- Kept ZIP transfer as a single-download container.
- Kept no-compression ZIP entries for already-compressed audio.
- Updated UI wording so ZIP is described as a container, not a space-saving feature.

7. Program Logo

Implemented behavior:

- Added `Assets/app-logo.svg` and `Assets/app-logo.ico`.
- Added the generated icon to the app/window and project metadata.
- The logo adds no runtime package dependency.

## Completed In 1.7.0

1. Allow Phone Transfer While Scraping

Implemented behavior:

- `Phone Transfer` remains enabled while scraping/TTS is running.
- Files currently being written or recently modified are excluded from the transfer list.
- The transfer list auto-refreshes as completed audio files appear.
- Delete-after-download only applies to the selected completed audio file after its transfer response finishes.
- Scraping and phone-transfer logic remain independent and thread-safe.

2. Structured Scrape Error Logging And Resume Rules

Implemented behavior:

- Scrape interruptions are written to `scrape_errors_<novel>.jsonl` in the novel output folder.
- Log entries include URL, chapter index, timestamp, HTTP status code, exception type, retry attempt, retryability, action, message, and debug path when available.
- Retryable HTTP, timeout, rate-limit, and network errors wait and resume automatically.
- `403` responses prompt for manual action and retry confirmation.
- `404` and parser failures stop safely; parser failures save debug HTML under `scrape-debug`.
- Long waits save a separate `scrape_wait_<novel>.json` wait-state file.

## Completed In 1.8.0

1. ZIP-Only Phone Transfer

Implemented behavior:

- Phone Transfer now serves one ZIP archive for the selected completed audio files.
- The playlist download flow was removed.
- Selected originals are deleted only after the ZIP response finishes successfully.

## Completed In 1.9.0

1. Transfer Backup Instead Of Permanent Delete

Implemented behavior:

- After a successful ZIP download, selected originals are moved to `_phone_transfer_backup`.
- The backup folder is excluded from future Phone Transfer scans.
- Resume treats audio inside `_phone_transfer_backup` as still available.

## Completed In 1.10.0

1. Recover / Restore Transfer Backup

Implemented behavior:

- Phone Transfer shows backup file count, size, and batch count.
- `Restore Backup` restores selected backup batches to their original output paths without overwriting existing files.
- `Purge Old Backups` deletes backup batches older than 30 days after confirmation.

2. Missing Chapters View

Implemented behavior:

- `Missing Audio` reads the generated-audio manifest.
- The view lists chapters missing from both output and transfer backup.
- Checked missing chapters can be regenerated without restarting the whole novel.

## Original Notes

### 1. Allow Phone Transfer While Scraping

Phone Transfer should be available while scraping/TTS is running, but only for completed audio files.

Required behavior:

- Keep `Phone Transfer` enabled during scraping.
- Exclude files currently being written or converted.
- Refresh the transfer list as new completed files appear.
- Prevent deleting files that are still in the TTS or MP3 encoding pipeline.
- Keep scraper state and phone-transfer deletion logic independent.
- Ensure all UI updates remain thread-safe.

### 2. Structured Scrape Error Logging And Resume Rules

Scraping failures should be logged with enough detail to diagnose and resume safely.

Required behavior:

- Log URL, chapter index, timestamp, HTTP status code, exception type, retry count, and retryability.
- Save failure details to a persistent log file.
- Classify errors by likely action:
  - `429`: wait longer, then retry.
  - `500`, `502`, `503`, `504`: retry with backoff.
  - timeout or temporary network failure: wait for network recovery, then retry.
  - `403`: pause for manual action unless a known fix is available.
  - `404`: stop or mark as terminal unless user chooses to continue.
  - parser failure: save debug context and stop or skip based on settings.
- Save progress state before long waits.
- Support resume after a wait, after network recovery, or after user confirmation.
