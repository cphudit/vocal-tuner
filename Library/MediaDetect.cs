using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;

namespace VocalTuner.Library;

/// <param name="Title">raw window title (clean it with <see cref="Titles.Clean"/>)</param>
/// <param name="Source">"audio" (the window of the program that is playing sound) or "window" (a browser window titled "- YouTube")</param>
public sealed record MediaHit(string Title, string App, IntPtr Hwnd, string Source);

/// <summary>
/// Works out which song is playing. Looks at the program that is making sound right now (so it doesn't matter that Vocal Tuner
/// is in front when Record is pressed) and reads only that program's window title; takes a small picture of that one window.
/// Never captures the screen. Everything fails quietly to "nothing found".
/// </summary>
public static class MediaDetect
{
    static readonly string[] Browsers = ["chrome", "msedge", "firefox", "brave", "opera"];
    // Programs whose window title is a song. Anything else that happens to be loud (chat, games, meetings) is never read.
    static readonly string[] Players = ["spotify", "vlc", "wmplayer", "microsoft.media.player", "music.ui", "itunes", "applemusic", "tidal",
        "foobar2000", "musicbee", "aimp", "winamp", "potplayer", "potplayermini64", "mpc-hc", "mpc-hc64", "mpc-be", "mpc-be64", "deezer"];

    /// <summary>May this window's title (and a picture of it) be used as the song? A browser window only if it is a YouTube page; otherwise only known music/video players.</summary>
    internal static bool IsMediaWindow(string proc, string title) =>
        Browsers.Contains(proc) ? title.Contains("YouTube", StringComparison.OrdinalIgnoreCase) : Players.Contains(proc);

    /// <summary>A window can be "the song's window" only if it is a real, shown, normal-sized one (not a tool/popup or cloaked UWP shell).</summary>
    internal static bool Usable(bool toolWindow, bool cloaked, int w, int h) => !toolWindow && !cloaked && w >= 200 && h >= 120;

    sealed record Win(IntPtr Hwnd, uint Pid, string Proc, string Title, long Area);

    public static MediaHit? Find(string? outDeviceId)
    {
        // each way gets its own try, so an unplugged output device doesn't also switch off the window scan
        MediaHit? hit = null;
        try { hit = FromAudioSessions(outDeviceId); } catch { }
        if (hit != null) return hit;
        try { return FromBrowserWindows(); } catch { return null; }
    }

    // ------------------------------------------------------------------ who is making sound

    static MediaHit? FromAudioSessions(string? outDeviceId)
    {
        using var en = new MMDeviceEnumerator();
        using var dev = !string.IsNullOrEmpty(outDeviceId) ? en.GetDevice(outDeviceId) : en.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
        var mgr = dev.AudioSessionManager;
        uint self = (uint)Environment.ProcessId;
        var peak = new Dictionary<uint, float>();
        for (int round = 0; round < 6; round++)
        {
            mgr.RefreshSessions();
            var sessions = mgr.Sessions;
            for (int i = 0; i < sessions.Count; i++)
            {
                try
                {
                    var s = sessions[i];
                    uint pid = s.GetProcessID;
                    if (pid == 0 || pid == self || s.State != AudioSessionState.AudioSessionStateActive) continue;
                    float pk = s.AudioMeterInformation.MasterPeakValue;
                    peak[pid] = Math.Max(peak.GetValueOrDefault(pid), pk);
                }
                catch { }
            }
            Thread.Sleep(50);
        }
        var wins = TopWindows();
        foreach (var pid in peak.Where(kv => kv.Value >= 0.001f).OrderByDescending(kv => kv.Value).Select(kv => kv.Key))
        {
            string proc = ProcName(pid);
            if (proc == "") continue;
            var pick = Pick(wins.Where(w => w.Proc == proc && IsMediaWindow(w.Proc, w.Title)));
            if (pick != null) return new MediaHit(pick.Title, proc, pick.Hwnd, "audio");
        }
        return null;
    }

    static MediaHit? FromBrowserWindows()
    {
        var pick = Pick(TopWindows().Where(w => Browsers.Contains(w.Proc) && IsMediaWindow(w.Proc, w.Title)));
        return pick == null ? null : new MediaHit(pick.Title, pick.Proc, pick.Hwnd, "window");
    }

    /// <summary>Among one program's windows: a YouTube one first, otherwise the biggest. Only windows with a usable title count.</summary>
    static Win? Pick(IEnumerable<Win> candidates)
    {
        var ok = candidates.Where(w => Titles.Clean(w.Title) != "").ToList();
        return ok.Where(w => w.Title.Contains("YouTube", StringComparison.OrdinalIgnoreCase)).OrderByDescending(w => w.Area).FirstOrDefault()
            ?? ok.OrderByDescending(w => w.Area).FirstOrDefault();
    }

    static string ProcName(uint pid)
    {
        try { using var p = Process.GetProcessById((int)pid); return p.ProcessName.ToLowerInvariant(); }
        catch { return ""; }
    }

    static List<Win> TopWindows()
    {
        var list = new List<Win>();
        uint self = (uint)Environment.ProcessId;
        var names = new Dictionary<uint, string>();
        EnumWindows((h, _) =>
        {
            try
            {
                if (!IsWindowVisible(h)) return true;
                int len = GetWindowTextLengthW(h);
                if (len <= 0) return true;
                GetWindowThreadProcessId(h, out uint pid);
                if (pid == self) return true;
                var sb = new StringBuilder(len + 1);
                GetWindowTextW(h, sb, sb.Capacity);
                if (!GetWindowRect(h, out var r)) return true;
                bool tool = (GetWindowLongW(h, -20 /* GWL_EXSTYLE */) & 0x80 /* WS_EX_TOOLWINDOW */) != 0;
                int cloak = 0;
                DwmGetWindowAttribute(h, 14 /* DWMWA_CLOAKED */, out cloak, sizeof(int));
                if (!Usable(tool, cloak != 0, r.Right - r.Left, r.Bottom - r.Top)) return true;
                if (!names.TryGetValue(pid, out var proc)) names[pid] = proc = ProcName(pid);
                list.Add(new Win(h, pid, proc, sb.ToString(), (long)Math.Max(0, r.Right - r.Left) * Math.Max(0, r.Bottom - r.Top)));
            }
            catch { }
            return true;
        }, IntPtr.Zero);
        return list;
    }

    // ------------------------------------------------------------------ picture of that one window

    /// <summary>JPEG of the window's contents scaled to at most <paramref name="maxWidth"/> wide. Null if minimised, tiny, protected or all black.</summary>
    public static byte[]? CaptureJpeg(IntPtr hwnd, int maxWidth = 480)
    {
        IntPtr screen = IntPtr.Zero, dc = IntPtr.Zero, bmp = IntPtr.Zero, old = IntPtr.Zero;
        try
        {
            if (hwnd == IntPtr.Zero || !IsWindow(hwnd) || IsIconic(hwnd) || !GetWindowRect(hwnd, out var r)) return null;
            int w = r.Right - r.Left, h = r.Bottom - r.Top;
            if (w < 50 || h < 50 || w > 8000 || h > 8000) return null;

            screen = GetDC(IntPtr.Zero);
            dc = CreateCompatibleDC(screen);
            bmp = CreateCompatibleBitmap(screen, w, h);
            old = SelectObject(dc, bmp);
            if (!PrintWindow(hwnd, dc, 2 /* PW_RENDERFULLCONTENT */)) return null;

            var bi = new BITMAPINFOHEADER { biSize = 40, biWidth = w, biHeight = -h, biPlanes = 1, biBitCount = 32 };
            var px = new byte[w * h * 4];
            SelectObject(dc, old); old = IntPtr.Zero;
            if (GetDIBits(dc, bmp, 0, (uint)h, px, ref bi, 0) == 0) return null;

            bool anyLight = false;
            for (int i = 0; i < px.Length && !anyLight; i += 4 * 211)
                anyLight = px[i] > 8 || px[i + 1] > 8 || px[i + 2] > 8;
            if (!anyLight) return null;

            BitmapSource src = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgr32, null, px, w * 4);
            if (w > maxWidth) src = new TransformedBitmap(src, new ScaleTransform((double)maxWidth / w, (double)maxWidth / w));
            var enc = new JpegBitmapEncoder { QualityLevel = 70 };
            enc.Frames.Add(BitmapFrame.Create(src));
            using var ms = new MemoryStream();
            enc.Save(ms);
            return ms.ToArray();
        }
        catch { return null; }
        finally
        {
            if (old != IntPtr.Zero) SelectObject(dc, old);
            if (bmp != IntPtr.Zero) DeleteObject(bmp);
            if (dc != IntPtr.Zero) DeleteDC(dc);
            if (screen != IntPtr.Zero) ReleaseDC(IntPtr.Zero, screen);
        }
    }

    // ------------------------------------------------------------------ Win32

    delegate bool EnumProc(IntPtr h, IntPtr l);
    [StructLayout(LayoutKind.Sequential)] struct RECT { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)]
    struct BITMAPINFOHEADER
    {
        public uint biSize; public int biWidth, biHeight; public ushort biPlanes, biBitCount;
        public uint biCompression, biSizeImage; public int biXPelsPerMeter, biYPelsPerMeter; public uint biClrUsed, biClrImportant;
    }

    [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc cb, IntPtr l);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] static extern bool IsWindow(IntPtr h);
    [DllImport("user32.dll")] static extern bool IsIconic(IntPtr h);
    [DllImport("user32.dll")] static extern int GetWindowTextLengthW(IntPtr h);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowTextW(IntPtr h, StringBuilder sb, int max);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] static extern int GetWindowLongW(IntPtr h, int index);
    [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr h, int attr, out int value, int size);
    [DllImport("user32.dll")] static extern bool PrintWindow(IntPtr h, IntPtr dc, uint flags);
    [DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr h);
    [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr h, IntPtr dc);
    [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleBitmap(IntPtr dc, int w, int h);
    [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr dc, IntPtr o);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr o);
    [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr dc);
    [DllImport("gdi32.dll")] static extern int GetDIBits(IntPtr dc, IntPtr bmp, uint start, uint lines, byte[] bits, ref BITMAPINFOHEADER bi, uint usage);
}
