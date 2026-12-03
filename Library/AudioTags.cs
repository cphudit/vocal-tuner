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

    public static void Write(string mp3Path, string title, DateTime when, string comment, byte[]? jpegCover)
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

    public static void Write(string wavPath, string title, DateTime when, string comment)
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
            if (!oldInfo)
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

        var outBytes = o.ToArray();
        BitConverter.GetBytes((uint)(outBytes.Length - 8)).CopyTo(outBytes, 4);
        string tmp = wavPath + ".tag.tmp";
        File.WriteAllBytes(tmp, outBytes);
        File.Move(tmp, wavPath, true);
    }
}
