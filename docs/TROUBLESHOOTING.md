# Kiskadee Troubleshooting

Use this guide with Kiskadee 1.29.1. Start by closing old Kiskadee windows and confirming the title bar shows the expected version.

## Installation And Startup

### Windows blocks the downloaded app

Download only from the project's GitHub Releases page and verify the file against `Kiskadee-v1.29.1-sha256.txt`. A newly published unsigned executable may trigger a Windows reputation warning. Do not run a file whose checksum does not match.

### Kiskadee opens but MP3 generation fails

Use the full release bundle, keep `ffmpeg\ffmpeg.exe` beside `Kiskadee.exe`, or install FFmpeg on `PATH`. The standalone EXE does not include FFmpeg.

### The output folder is not accessible

Choose a normal folder owned by your Windows account, such as `Documents\Kiskadee Audio`. Avoid protected system directories. If OneDrive is synchronizing, locked, or downloading placeholders, use a local non-OneDrive folder.

## Speech

### No Windows voices are listed

Install a Windows speech voice for the required language, then restart Kiskadee. Windows display-language packs and speech voices are managed in Windows Settings.

### Piper is missing or does not start

Piper is not included in the public full bundle. If you install it yourself, preserve its runtime licenses and voice model card, and keep these files together:

```text
tools\piper\piper\piper.exe
tools\piper\voices\<voice>.onnx
tools\piper\voices\<voice>.onnx.json
```

Choose Windows TTS if Piper repeats, babbles, produces unclear speech, or is too slow.

### The narration says “asterisk” or formatting characters

Version 1.28.1 and later remove asterisk emphasis markers in the final speech cleanup. Confirm the title bar shows 1.29.1 and regenerate the affected chapter.

## Local AI Editor

### AI editing is very slow

The local model runs on the computer and can take much longer than Windows speech. Turn off **Local AI copy editor (slow)** when speed matters. **Conservative editor cleanup** can remain enabled.

### “AI files missing” appears

Use **Check AI files**. The full bundle should contain:

```text
tools\ai-editor\runtime\llama-server.exe
tools\ai-editor\runtime\*.dll
tools\ai-editor\models\qwen2.5-1.5b-instruct-q4_k_m.gguf
```

When the optional bundle is missing, Kiskadee logs the problem and continues without local AI editing.

### Character gender or pronouns are still wrong

The editor deliberately avoids guessing gender from a name. Use **Character list** to inspect occurrence counts and evidence. Stop Kiskadee before adding `manualGender` or `manualDescription` overrides to the character-directory JSON. Ambiguous referents are left unchanged even when a character has known gender.

## Scraping And Resume

### No chapter content or next link is found

The website layout may have changed or may not be supported. Test with a chapter limit of one. Check the Activity log and the novel's `scrape_errors_*.jsonl` or `scrape-debug` folder. Do not rapidly retry a failing page.

### The website returns 403 or blocks requests

Stop the run and wait. Do not attempt to bypass access controls. Confirm that the page is available in a normal browser, respect the site's terms and rate limits, and use Kiskadee's request delay controls.

### Resume starts earlier than expected

Kiskadee checks whether each expected audio file exists in the novel output or transfer backup. If one is missing from both places, Resume returns to the first missing manifest entry.

### A chapter remains in `tts-text-queue`

Queued text is restart-safe. Resume the same novel to retry speech and MP3 generation. A file that repeatedly fails may be locked by antivirus, OneDrive, a media player, or another Kiskadee process.

## Phone Transfer

### The phone cannot open the link

- Put the computer and phone on the same trusted Wi-Fi network.
- Allow Kiskadee on private networks in Windows Firewall.
- Disable guest-network client isolation or a VPN that separates the devices.
- Keep Phone Transfer open while using the link.
- Use the exact current address; a stopped or expired link cannot be reused.

The link and QR code are bearer secrets transmitted over plain HTTP. Do not publish screenshots of an active transfer or use the feature on untrusted Wi-Fi.

### A large download was interrupted

Retry while the same link remains active. Kiskadee supports byte-range resume and does not expire a link during archive preparation or an active response. A link closes after 60 minutes without activity.

### Downloaded files disappeared from the output folder

After a successful ZIP download, originals move into `_phone_transfer_backup`. Check the backup list and use **Restore Selected** if they should return to the output library.

## Novel And Backup Deletion

### “Delete Entire Novel” does not open the review

Confirm the selected title is stored in its own recognized novel folder. Active transfer, restore, or backup-deletion work must finish first and will produce a busy message. The exact novel currently being generated or repaired is protected, but another inactive novel can be reviewed.

### An older novel is not listed

Legacy novels are recognized when their folder contains a matching Kiskadee progress, audio-manifest, scrape-wait, scrape-error, or ownership file. Audio-only folders are intentionally not treated as owned novels because permanent deletion must not claim unrelated files.

### A symbolic-link or junction warning appears

Move the novel into a normal direct folder beneath the configured output root. Kiskadee refuses linked deletion scopes. OneDrive Files On-Demand attributes are accepted when the folder is not an actual filesystem link.

### What does whole-novel deletion remove?

It removes every file placed inside the checked recognized novel folder and exact-name copies beneath transfer-backup batches. Keep unrelated files outside novel folders. Review both default-No confirmations carefully; deletion cannot be undone.

## Logs And Issue Reports

Useful diagnostics include:

- `Kiskadee.log` beside the executable
- `scrape_errors_<novel>.jsonl` inside the novel folder
- files under the novel's `scrape-debug` folder
- the exact Kiskadee version from the title bar

Before posting a GitHub issue, remove private URLs, access tokens, local usernames, novel text, and other personal material. Include the shortest sequence that reproduces the problem and the exact error message.

[Open a GitHub issue](https://github.com/Kevin-Oudai/kiskadee/issues)
