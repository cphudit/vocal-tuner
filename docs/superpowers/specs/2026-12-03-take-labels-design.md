# Take labels and Library: design

Status: waiting for the owner's approval. Nothing is built yet.

## Intent and why
The owner records many karaoke takes (a karaoke video playing on YouTube, singing along) to see their progress
over months: "how did I sing this 3 months ago, and how do I sing it now?". The takes are only useful later if
each one says **which song** and **which day**. Today a take is just a WAV/MP3 named "Vocal take <date>", and
the app keeps only the last take. The first idea was an MP4 screen recording with a note panel; the owner chose
the lighter route instead: every take gets a label (song title, date/time, small picture) automatically.

## Goals
- Every take is labelled automatically at record time: song title, date/time, duration, a small picture.
- The label follows the take everywhere it goes: the export file name and tags, the Coach history, and a new
  **Library** tab that lists every past take (newest first, searchable, title editable).
- The owner can correct the title in one click; nothing is ever blocked on detection.
- Costs almost no disk space (a few tens of KB per take).

## Non-goals
- No video, no MP4, no screen recording (a possible later add-on; it would reuse these labels).
- The Library does not store audio. A take that was never exported keeps only its label. (Audio is the
  existing 32-bit WAV, many MB per take; keeping all of it is a separate decision.)
- No cloud, no sync, no network. Everything stays in %LOCALAPPDATA%\VocalTuner.
- No scores or charts in the Library in v1 (the Coach tab already has those).

## Anti-goals (a failure even if it "works")
- Capturing anything outside the karaoke window (no full-screen screenshots: notifications, banking tabs and
  chats must never end up in the Library).
- Reading window titles of unrelated apps into storage.
- A wrong guess that the owner can't fix, or a label step that delays or breaks recording.

## Constraints
- WPF, .NET 10, no new NuGet dependencies, works offline (README promises no internet).
- When Record is pressed, Vocal Tuner itself is the foreground window, so "the active window" is useless.
- The README Privacy section must be updated to say what is stored (title, thumbnail of the media window).

## Approaches considered (how to find the song)
1. **Window that is playing sound (pick).** Ask Windows which processes have an active audio session on the
   output device (NAudio `AudioSessionManager`, already a dependency) and take the main-window title of the
   loudest one. Works for Chrome/Edge/Firefox with YouTube in any tab layout as long as it is the playing tab's
   window; independent of what is in front.
2. **Scan browser windows for "- YouTube".** Simple but breaks with several YouTube tabs and non-YouTube players.
3. **Ask the user every time.** Always correct, but defeats "automatic".

Pick: 1 first, 2 as fallback when no audio session has a title, and in "backing file" mode the file name is
the title. The title is always editable (Review window and Library). The owner chose automatic labelling; I
chose the detection method.

## Design
**Record start (MainWindow.StartRecording).** A background task builds a `TakeLabel` so the UI never waits:
- Title: backing file name (file mode), else detection as above, else "Untitled take".
- Title clean-up: strip a leading "(3) " notification count and trailing " - YouTube", " - Google Chrome",
  " - Microsoft Edge", " - Mozilla Firefox". Nothing else is removed (the owner edits the rest).
- Picture: only the window that was detected, never the screen. Grab it once, scale to ~480 px wide, JPEG ~70%.
  If it cannot be grabbed (minimised, protected content) the label has no picture; that is fine.
- If nothing was found at record start, try once more ~3 s into the take (the song may start late).

**Storage.** `%LOCALAPPDATA%\VocalTuner\library\<yyyyMMdd-HHmmss>.json` + `.jpg`:
`Id, When, Title, TitleSource (audio|window|file|manual|none), App, Mode, Duration, Exports[]`.
Written when the recording stops, updated on rename and on export. Same JSON style as Coach history.

**Review window.** A "Song" text box above Export, prefilled with the label; editing it updates the record.

**Export.**
- Default file name: `<yyyy-MM-dd HH.mm> <Title>.<ext>` (illegal characters removed, length capped).
- MP3: write ID3v2.3 tags by hand (title, date, comment "Vocal Tuner", cover = the picture); no tag library.
- WAV: write a RIFF `LIST INFO` chunk (title, date, comment). No picture in WAV.
- The export path is appended to the record's `Exports`.

**Coach.** `CoachResult.Source` uses the label title when the take comes from a recording, so Coach history
reads "Song name" instead of "Recorded take · system audio". Old entries keep working (existing fallback).

**Library tab** (new tab after Coach). Row: thumbnail 96x54 (placeholder if none), title (click to rename),
date, time, duration, "Exported" mark with "Show file" (only if the file still exists), delete (confirm
dialog, as Coach history does). Search box filters by title. Same English-first language setting as Coach.

## Testing
Headless tests (add `--labeltest`, run in CI like `--coachtest`): title clean-up, file-name sanitising,
ID3 and RIFF INFO writers (write, then parse the bytes back), label JSON round-trip, corrupt JSON ignored.
Manual (cannot be automated): detection with Chrome/YouTube playing, with a paused tab, with nothing playing,
file mode, minimised window; Library rename/delete/search; exported MP3 opened in Windows Explorer.

## Left to the builder
Exact audio-session/window-handle calls and how to grab a window's pixels (PrintWindow vs Windows.Graphics.Capture,
whichever works for Chrome); tab layout details; wording of UI text (English default, Thai optional).

## My calls (not discussed with the owner)
- Library is a new tab rather than a window; takes without export keep no audio.
- Picture is the media window only; no full-screen capture at all.
- Hand-written ID3/RIFF writers instead of a tag library; no new dependencies.
- Detection order: audio session, then "- YouTube" window scan; one retry at +3 s.
