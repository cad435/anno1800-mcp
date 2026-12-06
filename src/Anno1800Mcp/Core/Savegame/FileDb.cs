using System.IO.Compression;
using System.Text;

namespace Anno1800Mcp.Core.Savegame;

/// <summary>
/// Spielstand-Container (.a7s, RDA "Resource File V2.2", nur lesend): Inhalt einer Datei (meta/header/gamesetup/data.a7s).
/// In Spielständen sind die Archiv-Einträge unkomprimiert, die Datei selbst ist ein zlib-Strom.
/// </summary>
public static class SaveArchive
{
    public static byte[] ReadInner(string path, string inner = "data.a7s")
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var br = new BinaryReader(fs);
        var head = br.ReadBytes(792);
        if (head.Length < 792 || Encoding.ASCII.GetString(head, 0, 18) != "Resource File V2.2")
            throw new InvalidDataException($"{Path.GetFileName(path)}: kein RDA-Spielstand");
        var offset = BitConverter.ToInt64(head, 784);
        while (offset > 0 && offset < fs.Length)
        {
            fs.Position = offset;
            var flags = br.ReadUInt32();
            var count = br.ReadUInt32();
            var dirComp = br.ReadInt64();
            br.ReadInt64();                       // Verzeichnis entpackt
            var next = br.ReadInt64();
            if ((flags & 2) != 0) throw new InvalidDataException("verschlüsselter RDA-Block");
            if ((flags & 4) != 0) throw new InvalidDataException("speicherresidenter RDA-Block (in Spielständen unerwartet)");
            fs.Position = offset - dirComp;
            var dir = br.ReadBytes((int)dirComp);
            if ((flags & 1) != 0) dir = Inflate(dir);
            for (var k = 0; k < count; k++)
            {
                var e = k * 560;
                var len = 0;
                while (len < 520 && (dir[e + len] != 0 || dir[e + len + 1] != 0)) len += 2;
                var name = Encoding.Unicode.GetString(dir, e, len);
                if (!name.Equals(inner, StringComparison.OrdinalIgnoreCase)) continue;
                var off = BitConverter.ToInt64(dir, e + 520);
                var comp = BitConverter.ToInt64(dir, e + 528);
                fs.Position = off;
                var data = br.ReadBytes((int)comp);
                if ((flags & 1) != 0) data = Inflate(data);
                return data.Length > 0 && data[0] == 0x78 ? Inflate(data) : data;
            }
            offset = next;
        }
        throw new InvalidDataException($"{inner} nicht im Spielstand");
    }

    /// <summary>zlib entpacken: erst Länge zählen, dann genau so groß anlegen (data.a7s hat > 200 MB, kein Verdoppeln).</summary>
    private static byte[] Inflate(byte[] raw)
    {
        long total = 0;
        var buf = new byte[1 << 20];
        using (var z = new ZLibStream(new MemoryStream(raw), CompressionMode.Decompress))
            for (int n; (n = z.Read(buf, 0, buf.Length)) > 0;) total += n;
        var outBuf = new byte[total];
        using (var z = new ZLibStream(new MemoryStream(raw), CompressionMode.Decompress))
            z.ReadExactly(outBuf);
        return outBuf;
    }
}

/// <summary>
/// FileDB (Version 2/3) – Baum aus Tags und Attributen; Namen über Wörterbücher am Ende. Knoten = (int32 Größe, int32 ID):
/// ID 0 = Tag-Ende, 1..32767 = Tag, ≥ 32768 = Attribut (Inhalt auf 8 Byte aufgefüllt). Attribut 32768 ohne Namen ist der
/// Schlüssel eines Map-Eintrags (steht direkt vor dessen Tag). Liest auf dem Puffer ohne Kopie (verschachtelte Dokumente
/// sind Ausschnitte desselben Arrays).
/// </summary>
public sealed class FileDb
{
    private static readonly byte[][] Magics =
    [
        [0x08, 0, 0, 0, 0xFE, 0xFF, 0xFF, 0xFF],   // Version 2
        [0x08, 0, 0, 0, 0xFD, 0xFF, 0xFF, 0xFF],   // Version 3
    ];

    public byte[] Data { get; }
    private readonly int _start, _end;
    private readonly Dictionary<int, string> _tags, _attrs;

    public FileDb(byte[] data, int start = 0, int length = -1)
    {
        Data = data;
        _start = start;
        if (length < 0) length = data.Length - start;
        if (length < 16 || !Magics.Any(m => data.AsSpan(start + length - 8, 8).SequenceEqual(m)))
            throw new InvalidDataException("kein FileDB-Dokument (Version 2/3)");
        var tagsOff = BitConverter.ToInt32(data, start + length - 16);
        var attrsOff = BitConverter.ToInt32(data, start + length - 12);
        _tags = Dict(start + tagsOff);
        _attrs = Dict(start + attrsOff);
        _end = start + tagsOff;
    }

    private Dictionary<int, string> Dict(int off)
    {
        var count = BitConverter.ToInt32(Data, off);
        var pos = off + 4 + 2 * count;
        var d = new Dictionary<int, string>(count);
        for (var i = 0; i < count; i++)
        {
            var id = BitConverter.ToUInt16(Data, off + 4 + 2 * i);
            var e = Array.IndexOf(Data, (byte)0, pos);
            d[id] = Encoding.UTF8.GetString(Data, pos, e - pos);
            pos = e + 1;
        }
        return d;
    }

    public FileDbReader Reader() => new(this, _start, _end);

    internal string TagName(int id) => _tags.TryGetValue(id, out var n) ? n : "#" + id;
    internal string? AttrName(int id) => _attrs.TryGetValue(id, out var n) ? n : null;
}

public enum FileDbNode { Open, Close, Attr }

/// <summary>Zieh-Leser: Read() geht zum nächsten Knoten; Path = offene Tags (Map-/Listen-Einträge heißen "#1").</summary>
public sealed class FileDbReader(FileDb db, int start, int end)
{
    private int _pos = start;
    private readonly List<string> _path = [];

    public FileDbNode Kind { get; private set; }
    /// <summary>Name des Tags bzw. Attributs (null = Map-Schlüssel ohne Namen).</summary>
    public string? Name { get; private set; }
    public IReadOnlyList<string> Path => _path;
    public int Depth => _path.Count;
    public int ValueOffset { get; private set; }
    public int ValueLength { get; private set; }
    public byte[] Data => db.Data;

    public bool Read()
    {
        if (Kind == FileDbNode.Close && _path.Count > 0 && _closePending) { _path.RemoveAt(_path.Count - 1); _closePending = false; }
        if (_pos + 8 > end) return false;
        var size = BitConverter.ToInt32(db.Data, _pos);
        var id = BitConverter.ToInt32(db.Data, _pos + 4);
        _pos += 8;
        if (id == 0)
        {
            if (_path.Count == 0) return false;
            Kind = FileDbNode.Close;
            Name = _path[^1];
            _closePending = true;      // Pfad enthält das Tag noch, bis zum nächsten Read()
            return true;
        }
        if (id < 32768)
        {
            Kind = FileDbNode.Open;
            Name = db.TagName(id);
            _path.Add(Name);
            return true;
        }
        Kind = FileDbNode.Attr;
        Name = db.AttrName(id);
        ValueOffset = _pos;
        ValueLength = size;
        _pos += (size + 7) & ~7;
        return true;
    }

    private bool _closePending;

    public ReadOnlySpan<byte> Value => db.Data.AsSpan(ValueOffset, ValueLength);
    public int Int32 => ValueLength >= 4 ? BitConverter.ToInt32(db.Data, ValueOffset) : ValueLength switch { 1 => db.Data[ValueOffset], 2 => BitConverter.ToInt16(db.Data, ValueOffset), _ => 0 };
    public long Int64 => ValueLength >= 8 ? BitConverter.ToInt64(db.Data, ValueOffset) : Int32;
    public float Single => ValueLength >= 4 ? BitConverter.ToSingle(db.Data, ValueOffset) : 0;
    public string Utf16 => Encoding.Unicode.GetString(db.Data, ValueOffset, ValueLength);

    /// <summary>Pfad ab Index from gleich den Teilen? (z. B. PathIs(0, "MetaGameManager", "SessionTradeRouteManager")).</summary>
    public bool PathIs(params string[] parts)
    {
        if (_path.Count != parts.Length) return false;
        for (var i = 0; i < parts.Length; i++) if (_path[i] != parts[i]) return false;
        return true;
    }

    public bool PathStartsWith(params string[] parts)
    {
        if (_path.Count < parts.Length) return false;
        for (var i = 0; i < parts.Length; i++) if (_path[i] != parts[i]) return false;
        return true;
    }
}
