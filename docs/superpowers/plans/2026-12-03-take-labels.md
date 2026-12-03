# Take Labels and Library Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Every recorded take gets an automatic label (song title, date/time, small picture of the media window) that follows it into the export file, the Coach history and a new Library tab.

**Architecture:** A `VocalTuner.Library` namespace (folder `Library/`) holds the label model and JSON store, pure helpers (title clean-up, file names, ID3/RIFF tag writers) that are unit-tested headlessly, and the Windows-specific detection. `MainWindow` builds a label in the background at record start; `ReviewWindow`, `CoachView` and a new `LibraryView` consume it. Mirrors how `Coach/` is organised.

**Tech Stack:** .NET 10 WPF, NAudio 2.2.1 (CoreAudio `AudioSessionManager`), Win32 P/Invoke. No new NuGet packages.

**Spec:** `docs/superpowers/specs/2026-12-03-take-labels-design.md`

## Global Constraints
- No new dependencies; works offline (README promises no internet).
- Picture = the detected media window only. Never capture the full screen. Never store titles of unrelated windows.
- Detection must never delay or break recording; every failure degrades to title "Untitled take" and no picture.
- Storage: `%LOCALAPPDATA%\VocalTuner\library\<yyyyMMdd-HHmmss>.json` + `.jpg` (`AudioEngine.DataDir` + `library`).
- Title clean-up strips only: a leading `(N) `, a trailing ` - YouTube` (with an optional following ` - <profile>` up to 30 chars), and the trailing browser name ` - Google Chrome`, ` - Microsoft Edge` (also with U+200B before "Edge"), ` - Mozilla Firefox`, ` - Brave`, ` - Opera`.
- Default export name: `<yyyy-MM-dd HH.mm> <Title>.<ext>`; title "Untitled take" keeps the old `Vocal take <yyyy-MM-dd HH.mm>`.
- UI text English by default, Thai when `S.CoachLang == "th"` (same switch as Coach, via `Feedback.L(lang, th, en)`).
- Do not commit or push anything; the owner must approve every GitHub upload. Do not close or overwrite `dist\VocalTuner` (the owner's app may be running): build to `bin\Release` only.
- Build/test commands (run from `E:\Project\VocalTunerApp`): `dotnet build -c Release`, then `bin\Release\net10.0-windows\win-x64\VocalTuner.exe --labeltest <dir>` (exit code 0 = pass; results in `<dir>\labeltest.txt`, UTF-8 with BOM like `coachtest.txt`). If the exe path differs, find it with `dir bin\Release /s /b VocalTuner.exe`.

## Review Focus
- Title with characters Windows forbids in file names, or very long, or empty after clean-up: export name must stay valid.
- Corrupt or half-written label JSON, or a library folder that doesn't exist yet: Library tab must load the rest and not crash.
- Two takes started in the same second: ids must not collide.
- Karaoke browser has several windows/tabs, or nothing is playing, or the window is minimised: label falls back cleanly, recording unaffected.
- Export to a path whose file already exists (overwrite): tags are written once, not appended twice.

## File structure
- Create `Library/TakeLabel.cs`: `TakeLabel` model, `LabelStore` (JSON + picture storage), `Titles.Clean`, `Names.Safe/ExportName`.
- Create `Library/AudioTags.cs`: `Id3.Write` (MP3), `RiffInfo.Write` (WAV).
- Create `Library/MediaDetect.cs`: audio-session detection, window scan, window picture grab.
- Create `Library/LabelTests.cs`: `--labeltest`.
- Create `LibraryView.xaml` / `LibraryView.xaml.cs`: the Library tab.
- Modify `Program.cs`, `AudioEngine.cs`, `MainWindow.xaml(.cs)`, `ReviewWindow.xaml(.cs)`, `CoachView.xaml.cs`, `.github/workflows/build.yml`, `.github/workflows/release.yml`, `README.md`.

---

### Task 1: Label model, store and pure helpers (+ test harness)

**Files:**
- Create: `Library/TakeLabel.cs`, `Library/LabelTests.cs`
- Modify: `Program.cs` (dispatch `--labeltest`), `.github/workflows/build.yml`, `.github/workflows/release.yml` (run it after the coach checks, same pattern)

**Interfaces:**
- Produces (namespace `VocalTuner.Library`):
  - `public sealed class TakeLabel { public string Id = ""; public DateTime When; public string Title = "Untitled take"; public string TitleSource = "none"; /* audio|window|file|manual|none */ public string App = ""; public string Mode = ""; public double Duration; public List<string> Exports = new(); public bool HasPicture; }` (public fields, serialised with `IncludeFields = true`)
  - `public static class LabelStore { public static string Dir { get; set; }  /* default AudioEngine.DataDir\library; settable for tests */ ; public static void Save(TakeLabel l, byte[]? jpeg = null); public static TakeLabel? Load(string id); public static List<TakeLabel> LoadAll(); public static void Delete(string id); public static string PicturePath(string id); }`
  - `public static class Titles { public const string None = "Untitled take"; public static string Clean(string windowTitle); /* "" when nothing usable is left */ }`
  - `public static class Names { public static string Safe(string title); public static string ExportName(DateTime when, string title); /* no extension */ }`

- [ ] **Step 1: Write the failing tests** in `LabelTests.cs` as `public static int Run(string dir)` mirroring `CoachTests.Run` (a `Check(name, ok, detail)` local, log lines `PASS/FAIL  name: detail`, write `labeltest.txt` UTF-8 BOM, return `fails == 0 ? 0 : 1`). Wire `--labeltest` in `Program.cs` next to `--coachtest`. Tests (exact expectations):
  - `Titles.Clean("(3) Let It Go (Karaoke) - YouTube - Google Chrome") == "Let It Go (Karaoke)"`
  - `Titles.Clean("Perfect - Ed Sheeran - YouTube - Personal - Microsoft\u200b Edge") == "Perfect - Ed Sheeran"`
  - `Titles.Clean("Song - YouTube - Microsoft Edge") == "Song"`
  - `Titles.Clean("YouTube - Google Chrome") == ""` and `Titles.Clean("   ") == ""`
  - `Titles.Clean("Do-Re-Mi - Mozilla Firefox") == "Do-Re-Mi"`
  - `Names.Safe("AC/DC: Back In Black?") == "AC DC Back In Black"` (forbidden chars `\ / : * ? " < > |` become spaces, runs of spaces collapse, trimmed)
  - `Names.Safe(new string('x', 200)).Length == 80`; `Names.Safe("...") == ""`
  - `Names.ExportName(new DateTime(2026,12,3,21,40,0), "Let It Go") == "2026-12-03 21.40 Let It Go"`; with `"Untitled take"` or `""` → `"Vocal take 2026-12-03 21.40"`
  - Store round-trip with `LabelStore.Dir = <dir>\lib`: `Save` a label with Thai title `"เพลงทดสอบ"`, `Exports` of two paths and a 3-byte fake jpeg → `Load(id)` equals fields, `HasPicture` true, `File.Exists(PicturePath(id))`; `Delete(id)` removes both files.
  - `LoadAll()` skips a file containing `{not json` and returns the valid ones newest first.
  - `Save(label, null)` on a label that already has a picture keeps the existing `.jpg` and `HasPicture` stays true.
  - Id collision: saving two labels with the same `When` yields two different ids (second gets suffix `b`, like `History.Save`).

- [ ] **Step 2: Run to verify failure** — `dotnet build -c Release` fails to compile (types missing). Expected: compile errors naming `Titles`, `Names`, `LabelStore`, `TakeLabel`.

- [ ] **Step 3: Implement** `Library/TakeLabel.cs` per the interfaces. `LabelStore` follows `Coach/History.cs` (JSON options with `IncludeFields`, `File.WriteAllText`, ids `yyyyMMdd-HHmmss` + `b` suffix while a file exists, `Save` assigns `Id` when empty and sets `HasPicture` from `jpeg != null`, writes the picture to `<id>.jpg`). `Titles.Clean` uses the rules in Global Constraints (apply in this order: browser suffix, then YouTube suffix, then leading `(N) `, then trim; if the remainder equals `YouTube` or is empty return `""`). `Names.Safe` caps at 80 characters then trims trailing dots/spaces.

- [ ] **Step 4: Run tests** — `dotnet build -c Release` then `bin\Release\net10.0-windows\win-x64\VocalTuner.exe --labeltest "%TEMP%\labeltest"`; read `labeltest.txt`. Expected: every line `PASS`, exit code 0.

- [ ] **Step 5: CI** — in both workflow files add a step after the coach step: run `--labeltest` with `"$env:RUNNER_TEMP\labeltest"`, print `labeltest.txt`, throw on non-zero exit (copy the coach step; in `release.yml` the exe is `dist\VocalTuner\VocalTuner.exe`, in `build.yml` `out\VocalTuner.exe`).

---

### Task 2: Audio tag writers (ID3v2.3 for MP3, RIFF INFO for WAV)

**Files:**
- Create: `Library/AudioTags.cs`
- Test: add cases to `Library/LabelTests.cs`

**Interfaces:**
- Consumes: nothing from Task 1 except the test harness.
- Produces:
  - `public static class Id3 { public static void Write(string mp3Path, string title, DateTime when, string comment, byte[]? jpegCover); }` — replaces an existing leading ID3v2 tag if present, otherwise prepends; audio bytes after the tag stay byte-identical.
  - `public static class RiffInfo { public static void Write(string wavPath, string title, DateTime when, string comment); }` — appends a `LIST`/`INFO` chunk (`INAM` title, `ICRD` `yyyy-MM-dd`, `ICMT` comment) after the existing chunks and fixes the RIFF size; replaces an existing LIST INFO written by this method.

- [ ] **Step 1: Write the failing tests** (add to `LabelTests.Run`):
  - ID3: file of 1000 bytes `0xFF 0xFB …` + `Id3.Write(p, "เพลง Test", when, "Vocal Tuner", fakeJpeg)` → bytes start with `ID3`, byte 3 == 3 (v2.3), syncsafe size at bytes 6–9 equals tagLength−10, file length == 10 + size + 1000, the last 1000 bytes equal the original audio, the tag contains frame ids `TIT2`, `TYER`, `COMM`, `APIC`, the fake jpeg bytes appear inside the tag, and the title decodes back from the TIT2 frame (encoding byte 1 = UTF-16 with BOM).
  - ID3 twice on the same file: still exactly one tag (`file length` equal to the first run) and audio intact.
  - ID3 with `jpegCover == null`: no `APIC` frame.
  - RIFF: write a 0.1 s mono 24-bit WAV with `NAudio.Wave.WaveFileWriter`, call `RiffInfo.Write`; assert `BitConverter.ToUInt32(bytes, 4) == bytes.Length - 8`, the file still opens with `WaveFileReader` and reports the same `TotalTime`, and the bytes contain `LIST`, `INFO`, `INAM`, the title in UTF-8, `ICRD2026-12-03`-style date text; every chunk is even-length padded.
  - RIFF twice: still one LIST chunk, RIFF size still consistent.

- [ ] **Step 2: Run to verify failure** — build fails (`Id3`, `RiffInfo` undefined).

- [ ] **Step 3: Implement** both writers by hand. ID3: header `ID3`,`03 00`, flags `00`, syncsafe size; frames `TIT2` (title), `TYER` (`yyyy`), `COMM` (language `eng`, empty short description, text = comment), `APIC` (mime `image/jpeg`, picture type 3, empty description) only when a cover is given; text frames use encoding byte 1 + `FF FE` BOM + UTF-16LE; frame sizes are plain big-endian in v2.3. To replace an old tag, read its syncsafe size from bytes 6–9. Write to a temp file in the same folder then `File.Move(tmp, path, true)`. RIFF: parse chunks from byte 12, drop an existing `LIST` whose form type is `INFO`, append the new chunk, rewrite the RIFF size at bytes 4–8; strings are UTF-8, NUL-terminated, padded to even length.

- [ ] **Step 4: Run tests** — as Task 1 Step 4. Expected: all `PASS`.

---

### Task 3: Export integration and the Song box

**Files:**
- Modify: `AudioEngine.cs:671` (`Export`), `ReviewWindow.xaml`, `ReviewWindow.xaml.cs:210-260`, `ReviewWindow.xaml.cs:12-19` (`TakeSession`)

**Interfaces:**
- Consumes: Task 1 (`TakeLabel`, `LabelStore`, `Names.ExportName`, `Titles.None`), Task 2 (`Id3.Write`, `RiffInfo.Write`).
- Produces:
  - `TakeSession.Label` — `public Library.TakeLabel Label = new() { When = DateTime.Now };` (replaced by MainWindow in Task 4).
  - `AudioEngine.Export(string path, string format, float voiceGain, float backGain, double offsetMs, bool normalize, bool alsoVoice, Library.TakeLabel? label = null, byte[]? cover = null)` — after each file is written, tag it: `mp3` → `Id3.Write(file, label.Title, label.When, "Vocal Tuner", cover)`, any `wav*` → `RiffInfo.Write(file, label.Title, label.When, "Vocal Tuner")`; the "(voice only)" file gets the title + `" (voice only)"`. Tagging failures are swallowed (a failed tag must never fail an export).

- [ ] **Step 1: Test what is testable.** The tag writers are already covered in Task 2. Add to `LabelTests` a check that `Names.ExportName` with the Thai title from Task 1 is valid as a file name (`Path.GetInvalidFileNameChars()` not contained).

- [ ] **Step 2: ReviewWindow UI.** In `ReviewWindow.xaml` add above the export border a row: label `Song` (use `Label` style, like "Voice level") + `<TextBox x:Name="SongBox" Style="{StaticResource Field}"/>` stretching. In code: on construct, `SongBox.Text = T.Label.Title == Titles.None ? "" : T.Label.Title` with placeholder hint text "Song title (optional)" (Hint-styled TextBlock under it or a tooltip; pick the simplest that matches `SettingsWindow`). On `LostFocus` / Enter: set `T.Label.Title = text.Trim()` (empty → `Titles.None`), `TitleSource = "manual"` when changed by the user, then `LabelStore.Save(T.Label)` (picture file is kept: `Save` with `jpeg == null` must not delete an existing picture; ensure this in Task 1 if not already — add a test `Save without picture keeps existing .jpg`).

- [ ] **Step 3: ExportTake.** Default `FileName = Names.ExportName(T.Label.When, T.Label.Title) + ext`. Load the cover once: `File.Exists(LabelStore.PicturePath(id)) ? File.ReadAllBytes(...) : null` and pass label + cover to `Engine.Export`. After success: add every file in `r.Files` to `T.Label.Exports` (skip duplicates) and `LabelStore.Save(T.Label)`.

- [ ] **Step 4: Verify.** `dotnet build -c Release` succeeds; run `--labeltest` (all PASS). Manual: launch `bin\Release\...\VocalTuner.exe`, record 5 s in "None" mode, open Review, type a title, Export MP3 and WAV; confirm the default file name contains the title, and in Windows Explorer → Properties → Details the MP3 shows Title, Year, Comments (and a cover in the thumbnail only if a picture exists) and the WAV shows Title. Expected: as described.

---

### Task 4: Song detection, picture grab and record-time labelling

**Files:**
- Create: `Library/MediaDetect.cs`
- Modify: `MainWindow.xaml.cs` (`StartRecording` ~422, `StopRecording` ~446-470), `CoachView.xaml.cs:100-108` (`AnalyzeTake`)

**Interfaces:**
- Consumes: Task 1 (`TakeLabel`, `LabelStore`, `Titles`), Task 3 (`TakeSession.Label`).
- Produces:
  - `public sealed record MediaHit(string Title, string App, IntPtr Hwnd);`
  - `public static class MediaDetect { public static MediaHit? Find(string? outDeviceId); public static byte[]? CaptureJpeg(IntPtr hwnd, int maxWidth = 480); }`
  - `Find`: (1) open the render device (`outDeviceId` empty → default multimedia render endpoint; same device lookup style as `AudioEngine.Device`), enumerate `AudioSessionManager.Sessions`, sample each session's `AudioMeterInformation.MasterPeakValue` about 6 times over ~300 ms, ignore this process's own pid and sessions whose max peak < 0.001, take the loudest; (2) list visible top-level windows whose owning process has the same exe name as that session's process (Chrome's audio service has no window, so match by exe name, not pid); prefer a window whose title ends with `YouTube` (before the browser suffix), else the one with the largest area; (3) if no session qualifies, fall back to visible windows of known browsers (`chrome`, `msedge`, `firefox`, `brave`, `opera`) whose title ends with ` - YouTube...` as in Global Constraints; (4) return `null` when `Titles.Clean(title)` is empty. Only the matched windows' titles are ever read into memory beyond the exe-name check. Wrap everything in try/catch → `null`.
  - `CaptureJpeg`: `PrintWindow(hwnd, hdc, PW_RENDERFULLCONTENT = 2)` into a DIB the size of the window rect; return `null` if the window is minimised (`IsIconic`), the size is under 50×50, or the image is entirely black; scale to `maxWidth` keeping aspect, JPEG quality 70 (`JpegBitmapEncoder`).

- [ ] **Step 1: Unit-test what is pure.** None of this is headless-testable (needs a live audio session). Add one self-contained `LabelTests` check that `Find` and `CaptureJpeg` never throw when nothing is playing / `IntPtr.Zero` is passed (`Find(null)` returns null or a hit, `CaptureJpeg(IntPtr.Zero) == null`). Run to see it fail to compile, then implement.

- [ ] **Step 2: Implement `MediaDetect`** as specified, P/Invoke declarations private in the class (`EnumWindows`, `IsWindowVisible`, `GetWindowTextW`, `GetWindowThreadProcessId`, `GetWindowRect`, `IsIconic`, `PrintWindow`, `GetWindowDC`/`CreateCompatibleDC`/`CreateCompatibleBitmap`/`BitBlt` or `CreateDIBSection`, `DeleteObject`, `ReleaseDC`).

- [ ] **Step 3: Hook into recording.** In `StartRecording` after a successful `Engine.StartRecording`: create `label = new TakeLabel { When = DateTime.Now, Mode = S.RecMode }`; keep a field `Task? labelTask`. If `S.RecMode == "file"` → `Title = Path.GetFileNameWithoutExtension(S.BackFile.Name)`, `TitleSource = "file"`, no detection. Otherwise `labelTask = Task.Run(async () => { /* Find; if null await Task.Delay(3000) and Find again; if hit: Title = Titles.Clean(hit.Title), TitleSource = "audio"|"window", App = hit.App, jpeg = CaptureJpeg(hit.Hwnd) */ })` (keep the jpeg in a field `labelJpeg`). In `StopRecording` after `PrepareTake`: `await Task.WhenAny(labelTask ?? Task.CompletedTask, Task.Delay(4000))`, set `label.Duration = t.Duration`, `session.Label = label`, `LabelStore.Save(label, labelJpeg)`; any exception here is swallowed (log nothing, recording result must still open Review). Reset `labelTask/labelJpeg` at the start of each recording.

- [ ] **Step 4: Coach source.** In `CoachView.AnalyzeTake`, when `M.Session.Label.TitleSource != "none"` use `M.Session.Label.Title` as `source` instead of the `take:*` / backing-file name strings (keep the old values otherwise).

- [ ] **Step 5: Verify.** Build; `--labeltest` all PASS. Manual (owner's machine has Chrome): (a) YouTube karaoke playing in a background tab of a Chrome window, mode "System audio" → Record 5 s → Review "Song" box shows the clean title; `%LOCALAPPDATA%\VocalTuner\library` has `.json` + `.jpg`; (b) nothing playing → "Untitled take", no `.jpg`, Review opens normally; (c) file mode → title is the file name; (d) Coach tab history shows the title. Expected: as described. Report which cases could not be tried.

---

### Task 5: Library tab

**Files:**
- Create: `LibraryView.xaml`, `LibraryView.xaml.cs`
- Modify: `MainWindow.xaml` (tab + page), `MainWindow.xaml.cs` (`SetPage`, tab wiring, `startPage`, `UpdateLastTake`)

**Interfaces:**
- Consumes: Task 1 (`LabelStore.LoadAll/Save/Delete/PicturePath`, `TakeLabel`), `ConfirmDialog.Ask(Window, title, message, okText)`, `Feedback.L`, `Feedback.Time`.
- Produces: `public partial class LibraryView : UserControl { public void Init(MainWindow m); public void Refresh(); }`

- [ ] **Step 1: Tab and page.** In `MainWindow.xaml` add `<RadioButton x:Name="TabLibrary" Style="{StaticResource Tab}" GroupName="page" Content="Library" Margin="4,0,0,0"/>` after Coach and `<local:LibraryView x:Name="PageLibrary" Margin="0,30,0,0" Visibility="Collapsed"/>` after `PageCoach`. In `MainWindow.xaml.cs` mirror every `coach` line: `PageLibrary.Init(this)`, `TabLibrary.Checked += … SetPage("library")`, `startPage` accepts `"library"`, `SetPage` toggles visibility and calls `PageLibrary.Refresh()`, subtitle `"Every take, by song and date"`, and call `PageLibrary.Refresh()` next to `PageCoach.Refresh()` in `UpdateLastTake`.

- [ ] **Step 2: LibraryView.** Layout like `CoachView`: heading with count, a search `TextBox` (`Field` style) filtering `Title` case-insensitively on every text change, then a `StackPanel` of rows built in code (same style as `CoachView.BuildHistory`): thumbnail 96×54 (`BitmapImage` with `CacheOption.OnLoad`, `DecodePixelWidth = 192` so the file is never locked; a muted placeholder `Border` when `HasPicture` is false or the file is missing), title (click → inline `TextBox`; Enter or focus loss commits via `LabelStore.Save`, Esc cancels; empty → `Titles.None`, committed edits set `TitleSource = "manual"`), a second line `d MMM yyyy · HH:mm · <duration>` and, when `Exports` has an existing file, a "Show file" link (`explorer.exe /select,"path"`) and an "Exported" mark; a delete icon button using `ConfirmDialog.Ask` (copy the Coach history delete button). Empty state text: "No takes yet. Record one and it will appear here." Newest first. Language via `M.S.CoachLang`.

- [ ] **Step 3: Verify.** Build; `--labeltest` all PASS. Manual: with the labels from Task 4 present, open Library: rows show title/date/thumbnail; search narrows; rename persists after restarting the app; delete removes the json and jpg; "Show file" opens Explorer on an exported file and disappears when the file is deleted; start the app with a corrupt json dropped into the library folder: the rest still list. Check the header tab bar at the window minimum width (560 px) — the five tabs must not overlap the status dot; if they do, reduce tab padding or shorten the status text, not the label names.

---

### Task 6: Docs and final verification

**Files:**
- Modify: `README.md` (feature bullet; Privacy section: what the Library stores and that the picture is only the playing window; Diagnostics: `--labeltest`), `docs/release-notes/` (leave versioning to the owner: do **not** bump `<Version>` or add a release-notes file)

- [ ] **Step 1: README** edits as above, concise, in the existing tone (English section and the short Thai section).
- [ ] **Step 2: Full check.** `dotnet build -c Release` (0 errors), `--labeltest` and `--coachtest` both exit 0, `git status` shows only the intended files (nothing committed). Report any manual case that was not exercised.
