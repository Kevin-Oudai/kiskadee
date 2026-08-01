# Kiskadee 1.29.1

Kiskadee 1.29.1 is the first public release containing the redesigned workflow, fast Windows narration, resilient large phone downloads, character-aware local editing, visible backup management, and guarded whole-novel deletion introduced after 1.25.0.

## Highlights

- **Fast Windows TTS:** installed Windows voices are now the recommended default; Piper remains optional.
- **Redesigned desktop workflow:** clearer source, narration, chapter-processing, activity, and library sections.
- **Large download reliability:** transfer links use a 60-minute inactivity window, stay alive during preparation and download, reuse prepared archives, and support byte ranges.
- **Backup management:** transfer batches can be selected, restored, opened, or permanently deleted with visible scope and confirmation.
- **Character continuity:** each novel keeps a persistent occurrence-ranked character directory used as bounded local AI context.
- **Pronoun safeguards:** corrections require clear referents and high-confidence explicit evidence; uncertain cases are left alone.
- **Narration cleanup:** asterisk formatting is removed before speech while enclosed effect words remain.
- **Novel Library:** recognized novels and exact matching transfer backups can be reviewed and permanently removed through guarded checked-only deletion.
- **Phone Transfer deletion flow:** the selected novel opens checked and focused in Novel Library, including older novels with matching legacy state files.

## 1.29.1 Fixes

- The whole-novel action no longer silently ignores clicks while another novel processes or Phone Transfer rescans audio.
- An inactive novel can be reviewed during another novel's run; the exact active novel remains protected at every destructive validation stage.
- Active transfer and backup conflicts show visible feedback.
- The backup-deletion busy state now covers its initial scan, both confirmations, deletion, cancellation, and errors.

## Install Or Upgrade

New users should download `Kiskadee-v1.29.1-win-x64-full.zip`, extract it, and run `Kiskadee.exe`. Existing users can close Kiskadee and replace their application files. Output libraries and AppData settings remain separate.

The standalone EXE requires FFmpeg beside the app or on `PATH` for MP3 output. Piper and the local AI editor also require their optional files under `tools`.

See the [User Guide](USER_GUIDE.md) and [Troubleshooting](TROUBLESHOOTING.md) for details.
