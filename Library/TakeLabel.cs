using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace VocalTuner.Library;

/// <summary>What one take is: which song, when, how long, and where it was exported. Stored next to a small picture.</summary>
public sealed class TakeLabel
{
    public string Id = "";
    public DateTime When;
    public string Title = Titles.None;
    public string TitleSource = "none";      // audio | window | file | manual | none
    public string App = "";
    public string Mode = "";
    public double Duration;
    public List<string> Exports = new();
    public bool HasPicture;
    /// <summary>Set when the owner deleted this take in the Library, so a later save (e.g. an export from the review window) does not bring it back.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public bool Removed;
}

/// <summary>Labels live as JSON (+ a JPEG) in %LOCALAPPDATA%\VocalTuner\library, like the Coach history.</summary>
public static class LabelStore
{
    static string? dir;
    /// <summary>Settable so the self-test can use a scratch folder.</summary>
    public static string Dir { get => dir ?? Path.Combine(AudioEngine.DataDir, "library"); set => dir = value; }

    static readonly JsonSerializerOptions Opt = new() { IncludeFields = true, WriteIndented = true };

    static string JsonPath(string id) => Path.Combine(Dir, id + ".json");
    public static string PicturePath(string id) => Path.Combine(Dir, id + ".jpg");

    /// <summary>Saves the label (assigning an id on first save). A null picture keeps the one already stored.</summary>
    public static void Save(TakeLabel l, byte[]? jpeg = null)
    {
        if (l.Removed) return;
        Directory.CreateDirectory(Dir);
        if (l.Id == "")
        {
            string id = l.When.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
            while (File.Exists(JsonPath(id))) id += "b";
            l.Id = id;
        }
        if (jpeg != null) File.WriteAllBytes(PicturePath(l.Id), jpeg);
        l.HasPicture = File.Exists(PicturePath(l.Id));
        string tmp = JsonPath(l.Id) + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(l, Opt));
        File.Move(tmp, JsonPath(l.Id), true);
    }

    public static TakeLabel? Load(string id)
    {
        try
        {
            var l = JsonSerializer.Deserialize<TakeLabel>(File.ReadAllText(JsonPath(id)), Opt);
            if (l == null) return null;
            l.Id = id;
            l.Exports ??= new();
            return l;
        }
        catch { return null; }
    }

    /// <summary>Every readable label, newest first. Unreadable files are skipped.</summary>
    public static List<TakeLabel> LoadAll()
    {
        var list = new List<TakeLabel>();
        if (!Directory.Exists(Dir)) return list;
        foreach (var f in Directory.EnumerateFiles(Dir, "*.json"))
            if (Load(Path.GetFileNameWithoutExtension(f)) is { } l) list.Add(l);
        return list.OrderByDescending(l => l.When).ThenByDescending(l => l.Id, StringComparer.Ordinal).ToList();
    }

    /// <summary>Labels whose title contains the text (case-insensitive); blank text keeps everything.</summary>
    public static List<TakeLabel> Filter(IEnumerable<TakeLabel> all, string query)
    {
        string q = (query ?? "").Trim();
        return q == "" ? all.ToList() : all.Where(l => l.Title.Contains(q, StringComparison.CurrentCultureIgnoreCase)).ToList();
    }

    public static void Delete(string id)
    {
        try { File.Delete(JsonPath(id)); } catch { }
        try { File.Delete(PicturePath(id)); } catch { }
    }
}

public static class Titles
{
    public const string None = "Untitled take";

    static readonly Regex Browser = new(@"\s+[-\u2013\u2014]\s+(Google Chrome|Microsoft\u200b? Edge|Mozilla Firefox|Brave|Opera)$", RegexOptions.IgnoreCase);
    static readonly Regex YouTube = new(@"\s+[-\u2013\u2014]\s+YouTube(\s+[-\u2013\u2014]\s+[^-\u2013\u2014]{1,30})?$", RegexOptions.IgnoreCase);
    static readonly Regex Count = new(@"^\(\d+\)\s*");

    /// <summary>Song title from a browser window title: drops the notification count, "- YouTube" and the browser name. "" if nothing usable is left.</summary>
    public static string Clean(string windowTitle)
    {
        string s = (windowTitle ?? "").Trim();
        s = Browser.Replace(s, "");
        s = YouTube.Replace(s, "");
        s = Count.Replace(s, "").Trim();
        return s.Equals("YouTube", StringComparison.OrdinalIgnoreCase) ? "" : s;
    }
}

public static class Names
{
    static readonly Regex Bad = new(@"[\\/:*?""<>|\x00-\x1f]+");
    static readonly Regex Spaces = new(@"\s{2,}");

    /// <summary>A title made safe for a Windows file name (forbidden characters become spaces, at most 80 characters).</summary>
    public static string Safe(string title)
    {
        string s = Spaces.Replace(Bad.Replace(title ?? "", " "), " ").Trim();
        if (s.Length > 80) s = s[..80];
        return s.Trim(' ', '.');
    }

    /// <summary>Default export file name without extension.</summary>
    public static string ExportName(DateTime when, string title)
    {
        string stamp = when.ToString("yyyy-MM-dd HH.mm", CultureInfo.InvariantCulture);
        string safe = title == Titles.None ? "" : Safe(title);
        return safe == "" ? "Vocal take " + stamp : stamp + " " + safe;
    }
}
