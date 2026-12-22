using System.IO;
using System.Text;

namespace VocalTuner.Library;

/// <summary>Writes title / year / comment (and a cover picture) into an MP3 as an ID3v2.3 tag, by hand, no tag library.</summary>
public static class Id3
{
    static readonly byte[] Bom = [0xFF, 0xFE];

    static byte[] Utf16(string s) => [.. Bom, .. Encoding.Unicode.GetBytes(s), 0, 0];

    static byte[] Frame(string id, byte[] body)
    {
        var f = new byte[10 + body.Length];
        Encoding.ASCII.GetBytes(id).CopyTo(f, 0);
        f[4] = (byte)(body.Length >> 24); f[5] = (byte)(body.Length >> 16); f[6] = (byte)(body.Length >> 8); f[7] = (byte)body.Length;
        body.CopyTo(f, 10);
        return f;
    }

    public static void Write(string mp3Path, string title, DateTime when, string comment, byte[]? jpegCover, byte[]? notes = null)
    {
        var file = File.ReadAllBytes(mp3Path);
        int start = 0;
        if (file.Length >= 10 && file[0] == 'I' && file[1] == 'D' && file[2] == '3')
        {
            int old = (file[6] << 21) | (file[7] << 14) | (file[8] << 7) | file[9];
            start = Math.Min(file.Length, 10 + old + ((file[5] & 0x10) != 0 ? 10 : 0));
        }

        var frames = new List<byte[]>
        {
            Frame("TIT2", [1, .. Utf16(title)]),
            Frame("TYER", [1, .. Utf16(when.ToString("yyyy", System.Globalization.CultureInfo.InvariantCulture))]),
            Frame("COMM", [1, (byte)'e', (byte)'n', (byte)'g', .. Bom, 0, 0, .. Utf16(comment)]),
        };
        if (jpegCover != null)
            frames.Add(Frame("APIC", [0, .. Encoding.ASCII.GetBytes("image/jpeg"), 0, 3, 0, .. jpegCover]));

        if (notes != null) frames.Add(Frame("PRIV", [.. Encoding.ASCII.GetBytes(NoteTag.Owner), 0, .. notes]));

        int size = frames.Sum(f => f.Length);
        var header = new byte[] { (byte)'I', (byte)'D', (byte)'3', 3, 0, 0,
            (byte)((size >> 21) & 0x7F), (byte)((size >> 14) & 0x7F), (byte)((size >> 7) & 0x7F), (byte)(size & 0x7F) };

        string tmp = mp3Path + ".tag.tmp";
        using (var o = File.Create(tmp))
        {
            o.Write(header);
            foreach (var f in frames) o.Write(f);
            o.Write(file, start, file.Length - start);
        }
        File.Move(tmp, mp3Path, true);
    }
}

/// <summary>Writes title / date / comment into a WAV as a RIFF LIST INFO chunk after the audio.</summary>
public static class RiffInfo
{
    static void Sub(MemoryStream m, string id, string text)
    {
        var data = Encoding.UTF8.GetBytes(text);
        int size = data.Length + 1;
        m.Write(Encoding.ASCII.GetBytes(id));
        m.Write(BitConverter.GetBytes(size));
        m.Write(data); m.WriteByte(0);
        if ((size & 1) == 1) m.WriteByte(0);
    }

    public static void Write(string wavPath, string title, DateTime when, string comment, byte[]? notes = null)
    {
        var b = File.ReadAllBytes(wavPath);
        if (b.Length < 12 || Encoding.ASCII.GetString(b, 0, 4) != "RIFF" || Encoding.ASCII.GetString(b, 8, 4) != "WAVE")
            throw new InvalidDataException("Not a WAV file.");

        using var o = new MemoryStream();
        o.Write(b, 0, 12);
        int pos = 12;
        while (pos + 8 <= b.Length)
        {
            string id = Encoding.ASCII.GetString(b, pos, 4);
            int size = BitConverter.ToInt32(b, pos + 4);
            int bodyLen = Math.Max(0, Math.Min(size, b.Length - pos - 8));
            bool oldInfo = id == "LIST" && bodyLen >= 4 && Encoding.ASCII.GetString(b, pos + 8, 4) == "INFO";
            if (!oldInfo && id != NoteTag.Chunk)
            {
                o.Write(b, pos, 8 + bodyLen);
                if ((bodyLen & 1) == 1) o.WriteByte(0);
            }
            pos += 8 + size + (size & 1);
        }

        using var info = new MemoryStream();
        info.Write(Encoding.ASCII.GetBytes("INFO"));
        Sub(info, "INAM", title);
        Sub(info, "ICRD", when.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture));
        Sub(info, "ICMT", comment);
        o.Write(Encoding.ASCII.GetBytes("LIST"));
        o.Write(BitConverter.GetBytes((int)info.Length));
        o.Write(info.ToArray());
        if (notes != null)
        {
            o.Write(Encoding.ASCII.GetBytes(NoteTag.Chunk));
            o.Write(BitConverter.GetBytes(notes.Length));     // always even, so no pad byte
            o.Write(notes);
        }

        var outBytes = o.ToArray();
        BitConverter.GetBytes((uint)(outBytes.Length - 8)).CopyTo(outBytes, 4);
        string tmp = wavPath + ".tag.tmp";
        File.WriteAllBytes(tmp, outBytes);
        File.Move(tmp, wavPath, true);
    }
}

/// <summary>
/// The sung notes of a take, kept inside the exported file (an ID3 PRIV frame or a private RIFF chunk, which other players
/// ignore) so the app can show them when the file is played later. Layout: int version, double seconds per step, then one
/// short per step = MIDI note x 100 (0 = no pitch).
/// </summary>
public static class NoteTag
{
    public const string Owner = "VocalTuner.Notes", Chunk = "vtnt";
    const int Version = 1, Head = 12;

    public static byte[] Pack(double hop, float[] midi)
    {
        var b = new byte[Head + midi.Length * 2];
        BitConverter.TryWriteBytes(b, Version);
        BitConverter.TryWriteBytes(b.AsSpan(4), hop);
        for (int i = 0; i < midi.Length; i++)
            BitConverter.TryWriteBytes(b.AsSpan(Head + i * 2), (short)(float.IsNaN(midi[i]) ? 0 : Math.Round(midi[i] * 100)));
        return b;
    }

    static (double Hop, float[] Midi)? Unpack(ReadOnlySpan<byte> b)
    {
        if (b.Length < Head || BitConverter.ToInt32(b) != Version) return null;
        double hop = BitConverter.ToDouble(b[4..]);
        if (!(hop >= 0.001 && hop <= 1)) return null;
        var midi = new float[(b.Length - Head) / 2];
        for (int i = 0; i < midi.Length; i++)
        {
            short v = BitConverter.ToInt16(b[(Head + i * 2)..]);
            midi[i] = v is > 0 and <= 12700 ? v / 100f : float.NaN;
        }
        return (hop, midi);
    }

    /// <summary>The notes saved in an MP3 or WAV file, or null when it has none (or they are damaged).</summary>
    public static (double Hop, float[] Midi)? Read(string path)
    {
        try
        {
            using var r = new BinaryReader(File.OpenRead(path));
            var h = r.ReadBytes(12);
            if (h.Length < 12) return null;
            string magic = Encoding.ASCII.GetString(h, 0, 4);
            if (magic.StartsWith("ID3"))
            {
                r.BaseStream.Position = 10;
                var tag = r.ReadBytes(Synchsafe(h, 6));
                var owner = Encoding.ASCII.GetBytes(Owner + "\0");
                for (int pos = 0; pos + 10 <= tag.Length && tag[pos] != 0;)
                {
                    // ID3v2.4 (a tag editor may have rewritten the file) stores frame sizes in 7-bit bytes
                    int len = h[3] >= 4 ? Synchsafe(tag, pos + 4) : (tag[pos + 4] << 24) | (tag[pos + 5] << 16) | (tag[pos + 6] << 8) | tag[pos + 7];
                    if (len < 0 || len > tag.Length - pos - 10) return null;
                    var body = tag.AsSpan(pos + 10, len);
                    if (Encoding.ASCII.GetString(tag, pos, 4) == "PRIV" && body.StartsWith(owner)) return Unpack(body[owner.Length..]);
                    pos += 10 + len;
                }
            }
            else if (magic == "RIFF")
                while (r.BaseStream.Position + 8 <= r.BaseStream.Length)
                {
                    string id = Encoding.ASCII.GetString(r.ReadBytes(4));
                    uint size = r.ReadUInt32();
                    if (id == Chunk) return size <= r.BaseStream.Length - r.BaseStream.Position ? Unpack(r.ReadBytes((int)size)) : null;
                    r.BaseStream.Position += size + (size & 1);
                }
        }
        catch { }
        return null;
    }

    static int Synchsafe(byte[] b, int o) => (b[o] << 21) | (b[o + 1] << 14) | (b[o + 2] << 7) | b[o + 3];
}
