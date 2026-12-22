using System.IO;
using System.Text;

namespace VocalTuner.Library;

/// <summary>
/// Headless checks for the take labels: title clean-up, file names, the label store and the tag writers.
/// Run with: VocalTuner.exe --labeltest &lt;dir&gt;
/// </summary>
public static class LabelTests
{
    public static int Run(string dir)
    {
        Directory.CreateDirectory(dir);
        var log = new StringBuilder();
        int fails = 0;
        void Check(string name, bool ok, string detail)
        {
            log.AppendLine($"{(ok ? "PASS" : "FAIL")}  {name}: {detail}");
            if (!ok) fails++;
        }
        void Try(string name, Action a)
        {
            try { a(); }
            catch (Exception ex) { Check(name, false, "threw " + ex.Message); }
        }
        void Eq(string name, string got, string want) => Check(name, got == want, $"got \"{got}\", want \"{want}\"");

        Try("titles", () =>
        {
            Eq("clean · count, YouTube and Chrome", Titles.Clean("(3) Let It Go (Karaoke) - YouTube - Google Chrome"), "Let It Go (Karaoke)");
            Eq("clean · Edge with profile", Titles.Clean("Perfect - Ed Sheeran - YouTube - Personal - Microsoft\u200b Edge"), "Perfect - Ed Sheeran");
            Eq("clean · Edge without profile", Titles.Clean("Song - YouTube - Microsoft Edge"), "Song");
            Eq("clean · only the site name", Titles.Clean("YouTube - Google Chrome"), "");
            Eq("clean · blank", Titles.Clean("   "), "");
            Eq("clean · Firefox uses an em dash (seen on a real run)", Titles.Clean("(638) 林俊杰 JJ Lin 《可惜没如果》 Karaoke KTV 4k - YouTube — Mozilla Firefox"), "林俊杰 JJ Lin 《可惜没如果》 Karaoke KTV 4k");
            Eq("clean · hyphens inside the title stay", Titles.Clean("Do-Re-Mi - Mozilla Firefox"), "Do-Re-Mi");
        });

        Try("names", () =>
        {
            Eq("safe · forbidden characters", Names.Safe("AC/DC: Back In Black?"), "AC DC Back In Black");
            Eq("safe · backslash (review finding)", Names.Safe(@"AC\DC - Back in Black"), "AC DC - Back in Black");
            Check("export name · no path separator", !Names.ExportName(new DateTime(2026, 12, 3, 21, 40, 0), @"¯\_(ツ)_/¯".Replace("¯", "x")).Contains((char)92), "");
            Check("safe · capped at 80", Names.Safe(new string('x', 200)).Length == 80, Names.Safe(new string('x', 200)).Length.ToString());
            Eq("safe · only dots", Names.Safe("..."), "");
            var when = new DateTime(2026, 12, 3, 21, 40, 0);
            Eq("export name · with title", Names.ExportName(when, "Let It Go"), "2026-12-03 21.40 Let It Go");
            Eq("export name · untitled", Names.ExportName(when, Titles.None), "Vocal take 2026-12-03 21.40");
            Eq("export name · empty", Names.ExportName(when, ""), "Vocal take 2026-12-03 21.40");
            string thai = Names.ExportName(when, "เพลงทดสอบ?");
            Check("export name · valid file name", thai.IndexOfAny(Path.GetInvalidFileNameChars()) < 0 && thai.Contains("เพลงทดสอบ"), thai);
        });

        Try("store", () =>
        {
            LabelStore.Dir = Path.Combine(dir, "lib");
            if (Directory.Exists(LabelStore.Dir)) Directory.Delete(LabelStore.Dir, true);
            var when = new DateTime(2026, 12, 3, 21, 40, 5);
            var l = new TakeLabel { When = when, Title = "เพลงทดสอบ", TitleSource = "audio", App = "chrome", Mode = "system", Duration = 12.5, Exports = ["C:\a.mp3", "C:\b.wav"] };
            LabelStore.Save(l, [1, 2, 3]);
            var back = LabelStore.Load(l.Id);
            Check("store · round trip", back != null && back.Title == "เพลงทดสอบ" && back.TitleSource == "audio" && back.Exports.Count == 2 && back.When == when && back.Duration == 12.5,
                back == null ? "not found" : $"{back.Title} {back.Exports.Count} exports");
            Check("store · picture saved", back is { HasPicture: true } && File.Exists(LabelStore.PicturePath(l.Id)), l.Id);
            LabelStore.Save(l, null);
            Check("store · saving without a picture keeps the old one", LabelStore.Load(l.Id) is { HasPicture: true } && File.Exists(LabelStore.PicturePath(l.Id)), "");
            var l2 = new TakeLabel { When = when, Title = "second" };
            LabelStore.Save(l2);
            Check("store · same second gets another id", l2.Id != l.Id && l2.Id.EndsWith("b"), $"{l.Id} / {l2.Id}");
            File.WriteAllText(Path.Combine(LabelStore.Dir, "20990101-000000.json"), "{not json");
            var all = LabelStore.LoadAll();
            Check("store · corrupt file skipped, newest first", all.Count == 2 && all[0].Id == l2.Id, string.Join(", ", all.Select(x => x.Id)));
            LabelStore.Delete(l.Id);
            Check("store · delete removes json and picture", !File.Exists(Path.Combine(LabelStore.Dir, l.Id + ".json")) && !File.Exists(LabelStore.PicturePath(l.Id)), "");
            Check("store · empty folder", Directory.Exists(LabelStore.Dir) && LabelStore.Load("nope") == null, "");
        });

        static int Be32(byte[] b, int o) => (b[o] << 24) | (b[o + 1] << 16) | (b[o + 2] << 8) | b[o + 3];
        static Dictionary<string, byte[]> Frames(byte[] b, out int tagEnd)
        {
            var d = new Dictionary<string, byte[]>();
            int size = (b[6] << 21) | (b[7] << 14) | (b[8] << 7) | b[9];
            tagEnd = 10 + size;
            int pos = 10;
            while (pos + 10 <= tagEnd && b[pos] != 0)
            {
                string id = Encoding.ASCII.GetString(b, pos, 4);
                int len = Be32(b, pos + 4);
                d[id] = b[(pos + 10)..(pos + 10 + len)];
                pos += 10 + len;
            }
            return d;
        }
        static int IndexOf(byte[] hay, byte[] needle)
        {
            for (int i = 0; i + needle.Length <= hay.Length; i++)
            {
                int j = 0;
                while (j < needle.Length && hay[i + j] == needle[j]) j++;
                if (j == needle.Length) return i;
            }
            return -1;
        }

        Try("id3", () =>
        {
            string p = Path.Combine(dir, "t.mp3");
            var audio = new byte[1000];
            for (int i = 0; i < audio.Length; i++) audio[i] = (byte)(i % 2 == 0 ? 0xFF : 0xFB);
            File.WriteAllBytes(p, audio);
            var jpeg = new byte[] { 0xFF, 0xD8, 0xFF, 0xE0, 1, 2, 3, 4 };
            var when = new DateTime(2026, 12, 3, 21, 40, 0);
            Id3.Write(p, "เพลง Test", when, "Vocal Tuner", jpeg);
            var b = File.ReadAllBytes(p);
            var f = Frames(b, out int end);
            Check("id3 · header and audio untouched", b[0] == 'I' && b[1] == 'D' && b[2] == '3' && b[3] == 3 && b.Length == end + 1000 && b[end..].SequenceEqual(audio),
                $"len {b.Length}, tag end {end}");
            Check("id3 · frames", f.ContainsKey("TIT2") && f.ContainsKey("TYER") && f.ContainsKey("COMM") && f.ContainsKey("APIC"), string.Join(",", f.Keys));
            string title = f.TryGetValue("TIT2", out var t) && t.Length > 3 ? Encoding.Unicode.GetString(t, 3, t.Length - 3).TrimEnd('\0') : "";
            Check("id3 · title round trip (UTF-16)", title == "เพลง Test" && t![0] == 1, title);
            Check("id3 · year", f.TryGetValue("TYER", out var y) && Encoding.Unicode.GetString(y, 3, y.Length - 3).TrimEnd('\0') == "2026", "");
            Check("id3 · cover bytes inside APIC", f.TryGetValue("APIC", out var a) && IndexOf(a, jpeg) > 0 && IndexOf(a, Encoding.ASCII.GetBytes("image/jpeg")) > 0, "");
            int len1 = b.Length;
            Id3.Write(p, "เพลง Test", when, "Vocal Tuner", jpeg);
            var b2 = File.ReadAllBytes(p);
            Check("id3 · writing twice leaves one tag", b2.Length == len1 && b2[^1000..].SequenceEqual(audio), $"{b2.Length} vs {len1}");
            File.WriteAllBytes(p, audio);
            Id3.Write(p, "x", when, "c", null);
            Check("id3 · no cover, no APIC", !Frames(File.ReadAllBytes(p), out _).ContainsKey("APIC"), "");
        });

        Try("riff", () =>
        {
            string p = Path.Combine(dir, "t.wav");
            using (var w = new NAudio.Wave.WaveFileWriter(p, new NAudio.Wave.WaveFormat(22050, 24, 1))) w.WriteSamples(new float[2205], 0, 2205);
            TimeSpan before;
            using (var r = new NAudio.Wave.WaveFileReader(p)) before = r.TotalTime;
            var when = new DateTime(2026, 12, 3, 21, 40, 0);
            RiffInfo.Write(p, "Let It Go", when, "Vocal Tuner");
            RiffInfo.Write(p, "Let It Go", when, "Vocal Tuner");
            var b = File.ReadAllBytes(p);
            Check("riff · size field matches file", BitConverter.ToUInt32(b, 4) == b.Length - 8, $"{BitConverter.ToUInt32(b, 4)} vs {b.Length - 8}");
            TimeSpan after;
            using (var r = new NAudio.Wave.WaveFileReader(p)) after = r.TotalTime;
            Check("riff · audio still readable, same length", before == after, $"{before} / {after}");
            int pos = 12, lists = 0; bool even = true;
            while (pos + 8 <= b.Length)
            {
                string id = Encoding.ASCII.GetString(b, pos, 4);
                int size = BitConverter.ToInt32(b, pos + 4);
                if (id == "LIST") lists++;
                pos += 8 + size + (size & 1);
                if ((size & 1) == 1 && pos > b.Length) even = false;
            }
            Check("riff · chunks well formed, one LIST", pos == b.Length && lists == 1 && even, $"end {pos}/{b.Length}, {lists} LIST");
            Check("riff · INFO fields", IndexOf(b, Encoding.ASCII.GetBytes("INFO")) > 0 && IndexOf(b, Encoding.ASCII.GetBytes("INAM")) > 0
                && IndexOf(b, Encoding.UTF8.GetBytes("Let It Go")) > 0 && IndexOf(b, Encoding.ASCII.GetBytes("2026-12-03")) > 0, "");
        });

        Try("notes in the file", () =>
        {
            float[] midi = [float.NaN, 57.31f, 69f, float.NaN, 80.004f];
            var when = new DateTime(2026, 12, 3, 21, 40, 0);
            static bool Same((double Hop, float[] Midi)? got, float[] want) => got is { } g && g.Hop == 0.01 && g.Midi.Length == want.Length
                && g.Midi.Zip(want).All(p => float.IsNaN(p.First) ? float.IsNaN(p.Second) : Math.Abs(p.First - p.Second) <= 0.006);
            string mp3 = Path.Combine(dir, "n.mp3"), wav = Path.Combine(dir, "n.wav");
            File.WriteAllBytes(mp3, new byte[1000]);
            Check("notes · untagged mp3 has none", NoteTag.Read(mp3) == null, "");
            Id3.Write(mp3, "x", when, "c", [1, 2, 3], NoteTag.Pack(0.01, midi));
            Check("notes · mp3 round trip", Same(NoteTag.Read(mp3), midi), "");
            Id3.Write(mp3, "x", when, "c", null);
            Check("notes · retagging without notes removes them", NoteTag.Read(mp3) == null, "");

            // one second of A4
            using (var w = new NAudio.Wave.WaveFileWriter(wav, new NAudio.Wave.WaveFormat(48000, 24, 2)))
                for (int i = 0; i < 96000; i++) w.WriteSample(0.3f * (float)Math.Sin(2 * Math.PI * 440 * (i / 2) / 48000.0));
            var est = AudioEngine.OpenFile(wav, 0.018, 0.72);
            Check("open file · no saved notes: estimated from the sound", !est.NotesSaved && est.Pitch.Count(m => Math.Abs(m - 69) < 0.1) > est.Pitch.Length * 0.9, $"{est.Pitch.Length} steps");
            RiffInfo.Write(wav, "x", when, "c", NoteTag.Pack(0.01, midi));
            RiffInfo.Write(wav, "x", when, "c", NoteTag.Pack(0.01, midi));
            var b = File.ReadAllBytes(wav);
            int at = IndexOf(b, Encoding.ASCII.GetBytes(NoteTag.Chunk));
            Check("notes · wav round trip, one chunk after writing twice", Same(NoteTag.Read(wav), midi) && at + 8 + 12 + midi.Length * 2 == b.Length && BitConverter.ToUInt32(b, 4) == b.Length - 8, "");
            var t = AudioEngine.OpenFile(wav, 0.018, 0.72);
            Check("open file · saved notes used, audio complete", t.NotesSaved && t.Pitch.Length == midi.Length && Math.Abs(t.Duration - 1) < 0.001 && t.VoicePeaks.Max() is > 0.29f and < 0.31f, $"{t.Duration:0.000} s");
            File.WriteAllBytes(wav, b[..^6]);
            Check("notes · cut-off file gives none, no crash", NoteTag.Read(wav) == null, "");
        });

        Try("detect", () =>
        {
            // Needs a live audio session to find anything, so this only proves it degrades quietly (also on a build server with no sound card).
            var hit = MediaDetect.Find(null);
            Check("detect · Find does not throw", hit == null || Titles.Clean(hit.Title) != "", hit == null ? "nothing playing" : $"{hit.Source} · {hit.App}: {hit.Title}");
            Check("detect · picture of no window is null", MediaDetect.CaptureJpeg(IntPtr.Zero) == null, "");
            Check("detect · picture of a dead window is null", MediaDetect.CaptureJpeg(new IntPtr(0x7FFFFFF1)) == null, "");
        });

        Try("windows", () =>
        {
            // a real run found a hidden "PopupHost" of a media player and used it as the song title: such windows must not count
            Check("window filter · normal window counts", MediaDetect.Usable(false, false, 1200, 800), "");
            Check("window filter · tool window ignored", !MediaDetect.Usable(true, false, 1200, 800), "");
            Check("window filter · cloaked (hidden UWP) window ignored", !MediaDetect.Usable(false, true, 1200, 800), "");
            Check("window filter · tiny window ignored", !MediaDetect.Usable(false, false, 120, 60), "");
        });

        Try("search", () =>
        {
            var all = new List<TakeLabel> { new() { Title = "Let It Go" }, new() { Title = "เพลงรัก" }, new() { Title = "Perfect" } };
            Check("search · case-insensitive", LabelStore.Filter(all, "  LET it ").Count == 1, "");
            Check("search · Thai", LabelStore.Filter(all, "รัก").Count == 1, "");
            Check("search · empty shows everything", LabelStore.Filter(all, "").Count == 3 && LabelStore.Filter(all, "   ").Count == 3, "");
            Check("search · no match", LabelStore.Filter(all, "zzz").Count == 0, "");
        });

        Try("privacy", () =>
        {
            // review finding: a loud browser/chat window must never lend its title or picture to a take
            Check("media window · YouTube tab in a browser", MediaDetect.IsMediaWindow("chrome", "Song - YouTube - Google Chrome"), "");
            Check("media window · Gmail in a browser is not", !MediaDetect.IsMediaWindow("chrome", "Inbox (12) - me@example.com - Gmail - Google Chrome"), "");
            Check("media window · bank tab in Firefox is not", !MediaDetect.IsMediaWindow("firefox", "My Bank — Mozilla Firefox"), "");
            Check("media window · a music player counts", MediaDetect.IsMediaWindow("spotify", "Artist - Song") && MediaDetect.IsMediaWindow("microsoft.media.player", "Song"), "");
            Check("media window · chat or game is not", !MediaDetect.IsMediaWindow("discord", "#general | Friends") && !MediaDetect.IsMediaWindow("teams", "Meeting with HR"), "");
            LabelStore.Dir = Path.Combine(dir, "lib2");
            var l = new TakeLabel { When = new DateTime(2026, 1, 1, 1, 1, 1), Title = "x" };
            LabelStore.Save(l);
            l.Removed = true;
            LabelStore.Delete(l.Id);
            LabelStore.Save(l);
            Check("store · a removed label is not written back (deleted take must not reappear)", LabelStore.Load(l.Id) == null, "");
        });

        log.Insert(0, $"Vocal Tuner label self-test · {DateTime.Now:s} · {(fails == 0 ? "ALL PASSED" : fails + " FAILED")}\n\n");
        File.WriteAllText(Path.Combine(dir, "labeltest.txt"), log.ToString(), new UTF8Encoding(true));
        return fails == 0 ? 0 : 1;
    }
}
