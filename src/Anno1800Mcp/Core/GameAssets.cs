using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;
using BCnEncoder.Decoder;
using BCnEncoder.Shared;
using SkiaSharp;

namespace Anno1800Mcp.Core;

/// <summary>Eine Datei in einem RDA-Archiv (Anno 1800, "Resource File V2.2").</summary>
public sealed record RdaEntry(string Archive, long Offset, long Compressed, long Size, uint BlockFlags);

/// <summary>
/// Spiel-Assets aus der EIGENEN Installation (nicht mit dem Projekt ausgeliefert): RDA-Index über maindata\data*.rda,
/// Asset-Index aus assets.xml (GUID → Icon, Items mit Wirkungen und Zielen, Ziel-Pools), Umwandlung DDS (BC7) → PNG.
/// Ablage: %LOCALAPPDATA%\Anno1800Mcp\icons (Icons), \ui (Oberflächen-Texturen), asset_index.json (Cache).
/// RDA-Format: 792-Byte-Kopf (Magic, Offset erster Block bei 784); Block = u32 Flags, u32 Dateien, u64 Verzeichnis
/// komprimiert/entpackt, u64 nächster Block; Verzeichnis davor, 560 Byte je Datei (520 Byte UTF-16-Name, u64 Offset,
/// komprimiert, Größe, Zeit, ?). Flags: 1 zlib, 2 verschlüsselt (nicht unterstützt), 4 speicherresident, 8 gelöscht.
/// </summary>
public sealed class GameAssets(AnnoPaths paths, ActivityLog log, GameData gameData)
{
    private static readonly string BaseDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Anno1800Mcp");
    public string IconsDir { get; } = Path.Combine(BaseDir, "icons");
    public string UiDir { get; } = Path.Combine(BaseDir, "ui");
    private string AssetIndexFile => Path.Combine(BaseDir, "asset_index.json");

    private readonly object _lock = new();
    private Dictionary<string, RdaEntry> _index = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<int, string> _iconByGuid = [];
    private Dictionary<int, ItemInfo> _items = [];
    private Dictionary<int, List<(int Item, bool Direct)>> _itemsByBuilding = [];
    private readonly TaskCompletionSource _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public Task Ready => _ready.Task;
    public bool IsReady => _ready.Task.IsCompletedSuccessfully;
    public string State { get; private set; } = "nicht gestartet";

    /// <summary>Nach dem Start (Index + Icon-Zuordnung + UI-Texturen) – z. B. um Bilder neu zu zeichnen.</summary>
    public event Action? Updated;

    /// <summary>Im Hintergrund starten (beim App-Start).</summary>
    public void Start() => Task.Run(() =>
    {
        try
        {
            var t0 = DateTime.UtcNow;
            State = "lese Archive …";
            BuildIndex();
            State = "lese assets.xml (Icons, Items) …";
            BuildAssetIndex();
            State = "prüfe Spieldaten (gamedata.json) …";
            try
            {
                if (new GameDataBuilder(this, log).EnsureUpToDate(gameData.FilePath, AssetsKey)) gameData.Load();
            }
            catch (Exception ex) { log.Add("Spieldaten", "gamedata.json nicht erzeugt: " + ex.Message); }
            State = "entpacke Oberflächen-Texturen …";
            ExtractUiTextures();
            State = $"bereit: {_index.Count} Dateien, {_iconByGuid.Count} Icons, {_items.Count} Items ({(DateTime.UtcNow - t0).TotalSeconds:0.0} s)";
            log.Add("Assets", State);
            _ready.TrySetResult();
            Updated?.Invoke();
        }
        catch (Exception ex)
        {
            State = "Fehler: " + ex.Message;
            log.Add("Assets", "Fehler: " + ex);
            _ready.TrySetException(ex);
        }
    });

    // ---------------------------------------------------------------- RDA
    private void BuildIndex()
    {
        var dir = paths.InstallDir is null ? null : Path.Combine(paths.InstallDir, "maindata");
        if (dir is null || !Directory.Exists(dir)) throw new DirectoryNotFoundException("Anno-1800-Installation (maindata) nicht gefunden.");
        var archives = Directory.GetFiles(dir, "data*.rda")
            .Select(p => (Path: p, No: int.TryParse(Path.GetFileNameWithoutExtension(p)[4..], out var n) ? n : -1))
            .Where(a => a.No >= 0).OrderBy(a => a.No).Select(a => a.Path);
        var index = new Dictionary<string, RdaEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (var archive in archives)
            foreach (var (name, entry) in ReadDirectory(archive))
            {
                if ((entry.BlockFlags & 8) != 0) index.Remove(name);  // in späterem Archiv gelöscht
                else index[name] = entry;                              // spätere Archive überschreiben frühere
            }
        lock (_lock) _index = index;
    }

    private IEnumerable<(string Name, RdaEntry Entry)> ReadDirectory(string archive)
    {
        using var fs = File.OpenRead(archive);
        using var br = new BinaryReader(fs);
        var magic = Encoding.ASCII.GetString(br.ReadBytes(18));
        if (magic != "Resource File V2.2") { log.Add("Assets", $"{Path.GetFileName(archive)}: unbekanntes Format '{magic}'"); yield break; }
        fs.Position = 784;
        var offset = br.ReadInt64();
        var result = new List<(string, RdaEntry)>();
        while (offset > 0 && offset < fs.Length)
        {
            fs.Position = offset;
            uint flags = br.ReadUInt32(), count = br.ReadUInt32();
            long dirComp = br.ReadInt64(), dirSize = br.ReadInt64(), next = br.ReadInt64();
            if ((flags & 2) != 0) { log.Add("Assets", $"{Path.GetFileName(archive)}: verschlüsselter Block übersprungen"); offset = next; continue; }
            // Speicherresident (Flag 4): [Blob][Verzeichnis][u64 Blob komprimiert, u64 Blob entpackt][Blockkopf];
            // Datei-Offsets zählen ab Blob-Anfang (am Spiel geprüft, data8.rda: .cfg/.ifo der Gebäude).
            var resident = (flags & 4) != 0;
            long blobStart = 0;
            if (resident)
            {
                fs.Position = offset - 16;
                long blobComp = br.ReadInt64(), blobSize = br.ReadInt64();
                blobStart = offset - 16 - dirComp - blobComp;
                if ((flags & 1) != 0 || blobComp != blobSize)
                {
                    log.Add("Assets", $"{Path.GetFileName(archive)}: komprimierter speicherresidenter Block ({count} Dateien) übersprungen");
                    offset = next;
                    continue;
                }
            }
            fs.Position = offset - dirComp - (resident ? 16 : 0);
            var dirBytes = br.ReadBytes((int)dirComp);
            if ((flags & 1) != 0) dirBytes = Inflate(dirBytes, dirSize);
            for (var i = 0; i < count && (i + 1) * 560 <= dirBytes.Length; i++)
            {
                var e = dirBytes.AsSpan(i * 560, 560);
                var len = 0;
                while (len < 520 && (e[len] != 0 || e[len + 1] != 0)) len += 2;
                var name = Encoding.Unicode.GetString(e[..len]);
                long fOff = BitConverter.ToInt64(e[520..]), fComp = BitConverter.ToInt64(e[528..]), fSize = BitConverter.ToInt64(e[536..]);
                result.Add(resident
                    ? (name, new RdaEntry(archive, blobStart + fOff, fSize, fSize, flags & ~4u))
                    : (name, new RdaEntry(archive, fOff, fComp, fSize, flags)));
            }
            offset = next;
        }
        foreach (var r in result) yield return r;
    }

    private static byte[] Inflate(byte[] data, long size)
    {
        using var z = new ZLibStream(new MemoryStream(data), CompressionMode.Decompress);
        var buf = new byte[size];
        z.ReadExactly(buf);
        return buf;
    }

    public RdaEntry? Find(string path)
    {
        lock (_lock) return _index.TryGetValue(path.Replace('\\', '/'), out var e) ? e : null;
    }

    /// <summary>Kennung der Spielversion (Archiv/Lage/Größe von assets.xml) – für Caches.</summary>
    public string AssetsKey { get; private set; } = "";

    /// <summary>Datei im Archiv als Stream (entpackt), null wenn nicht vorhanden.</summary>
    public Stream? OpenFile(string path)
    {
        var e = Find(path);
        if (e is null) return null;
        var fs = File.OpenRead(e.Archive);
        fs.Position = e.Offset;
        return (e.BlockFlags & 1) != 0 && e.Compressed != e.Size
            ? new ZLibStream(new BoundedStream(fs, e.Compressed, fs), CompressionMode.Decompress)
            : new BoundedStream(fs, e.Size, fs);
    }

    public byte[]? ReadFile(string path)
    {
        var e = Find(path);
        if (e is null) return null;
        using var fs = File.OpenRead(e.Archive);
        fs.Position = e.Offset;
        var buf = new byte[e.Compressed];
        fs.ReadExactly(buf);
        return (e.BlockFlags & 1) != 0 && e.Compressed != e.Size ? Inflate(buf, e.Size) : buf;
    }

    // ---------------------------------------------------------------- Asset-Index (Icons, Items, Ziel-Pools)
    private void BuildAssetIndex()
    {
        var assets = Find("data/config/export/main/asset/assets.xml") ?? throw new FileNotFoundException("assets.xml nicht im Archiv");
        var key = $"v2:{Path.GetFileName(assets.Archive)}:{assets.Offset}:{assets.Size}";
        AssetsKey = key;
        try
        {
            if (File.Exists(AssetIndexFile))
            {
                var cached = JsonSerializer.Deserialize<AssetIndexCache>(File.ReadAllText(AssetIndexFile));
                if (cached?.Key == key) { ApplyIndex(cached); return; }
            }
        }
        catch { /* Cache neu bauen */ }

        // assets.xml (≈ 290 MB) gestreamt: jedes <Asset> als kleiner XML-Baum
        var icons = new Dictionary<int, string>();
        var bases = new Dictionary<int, int>();
        var items = new Dictionary<int, ItemInfo>();
        var pools = new Dictionary<int, List<int>>();
        using (var fs = File.OpenRead(assets.Archive))
        {
            fs.Position = assets.Offset;
            Stream src = (assets.BlockFlags & 1) != 0 && assets.Compressed != assets.Size
                ? new ZLibStream(new BoundedStream(fs, assets.Compressed), CompressionMode.Decompress)
                : new BoundedStream(fs, assets.Size);
            using var xr = XmlReader.Create(src, new XmlReaderSettings { IgnoreComments = true, IgnoreWhitespace = true, DtdProcessing = DtdProcessing.Ignore });
            // Nach XNode.ReadFrom steht der Reader schon auf dem nächsten Knoten (oft das nächste <Asset>) –
            // deshalb nicht ReadToFollowing (würde dieses überspringen), sondern selbst weiterlesen.
            xr.MoveToContent();
            while (!xr.EOF)
            {
                if (xr.NodeType != XmlNodeType.Element || xr.Name != "Asset" || xr.IsEmptyElement) { xr.Read(); continue; }
                if (XNode.ReadFrom(xr) is not XElement asset) continue;
                var values = asset.Element("Values");
                if (!int.TryParse(values?.Element("Standard")?.Element("GUID")?.Value, out var guid)) continue;
                var icon = values!.Element("Standard")?.Element("IconFilename")?.Value;
                if (icon is not null && !icon.Contains("wwise_icons", StringComparison.Ordinal)) icons[guid] = icon;
                if (int.TryParse(asset.Element("BaseAssetGUID")?.Value, out var baseGuid)) bases[guid] = baseGuid;

                if (values.Element("ItemEffectTargetPool")?.Element("EffectTargetGUIDs") is { } poolTargets)
                    pools[guid] = Guids(poolTargets);
                var targets = values.Element("ItemEffect")?.Element("EffectTargets");
                var effects = Effects(values);
                if (targets is not null || effects.Count > 0)
                    items[guid] = new ItemInfo(asset.Element("Template")?.Value, targets is null ? null : Guids(targets), effects);
            }
        }
        // Vererbung über BaseAssetGUID: Icon, Ziele und Wirkungen des Basis-Assets übernehmen, wo eigene fehlen
        foreach (var (guid, baseGuid) in bases)
        {
            var b = baseGuid;
            for (var depth = 0; depth < 10 && !icons.ContainsKey(b) && bases.TryGetValue(b, out var bb); depth++) b = bb;
            if (icons.TryGetValue(b, out var icon)) icons.TryAdd(guid, icon);
            if (items.TryGetValue(baseGuid, out var baseItem))
            {
                items.TryGetValue(guid, out var own);
                items[guid] = new ItemInfo(own?.Template ?? baseItem.Template, own?.Targets ?? baseItem.Targets,
                    own is { Effects.Count: > 0 } ? own.Effects : baseItem.Effects);
            }
        }
        var index = new AssetIndexCache(key, icons, items, pools);
        ApplyIndex(index);
        Directory.CreateDirectory(BaseDir);
        File.WriteAllText(AssetIndexFile, JsonSerializer.Serialize(index));
    }

    private static List<int> Guids(XElement list) =>
        list.Elements("Item").Select(i => int.TryParse(i.Element("GUID")?.Value, out var g) ? g : 0).Where(g => g != 0).ToList();

    /// <summary>Wirkungen eines Items (FactoryUpgrade, BuildingUpgrade) in strukturierter Form.</summary>
    private static List<ItemEffect> Effects(XElement values)
    {
        var list = new List<ItemEffect>();
        static double? D(XElement? e) => double.TryParse(e?.Value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var v) ? v : null;
        static int? I(XElement? e) => int.TryParse(e?.Value, out var v) ? v : null;
        static bool Pct(XElement? e) => e?.Element("Percental")?.Value == "1";
        if (values.Element("FactoryUpgrade") is { } f)
        {
            if (f.Element("ProductivityUpgrade") is { } p && D(p.Element("Value")) is { } pv) list.Add(new("productivity", pv, Pct(p), null, null));
            if (I(f.Element("AddedFertility")) is { } fert) list.Add(new("fertility", null, false, fert, null));
            foreach (var o in f.Element("AdditionalOutput")?.Elements("Item") ?? [])
                if (I(o.Element("Product")) is { } prod) list.Add(new("extraOutput", D(o.Element("AdditionalOutputCycle")), false, prod, I(o.Element("Amount"))));
            foreach (var r in f.Element("ReplaceInputs")?.Elements("Item") ?? [])
                if (I(r.Element("OldInput")) is { } oldIn) list.Add(new("replaceInput", null, false, oldIn, I(r.Element("NewInput"))));
            foreach (var a in f.Element("InputAmountUpgrade")?.Elements("Item") ?? [])
                if (I(a.Element("Product")) is { } prod) list.Add(new("inputAmount", D(a.Element("Amount")), false, prod, null));
            if (f.Element("NeededAreaPercentUpgrade") is { } area && D(area.Element("Value") ?? area) is { } av) list.Add(new("area", av, true, null, null));
        }
        if (values.Element("BuildingUpgrade") is { } bu)
        {
            if (bu.Element("WorkforceAmountUpgrade") is { } w && D(w.Element("Value")) is { } wv) list.Add(new("workforce", wv, Pct(w), null, null));
            if (bu.Element("MaintenanceUpgrade") is { } m && D(m.Element("Value")) is { } mv) list.Add(new("maintenance", mv, Pct(m), null, null));
            if (I(bu.Element("ReplacingWorkforce")) is { } rw) list.Add(new("replaceWorkforce", null, false, rw, null));
        }
        return list;
    }

    private void ApplyIndex(AssetIndexCache index)
    {
        // Rückwärtsindex Gebäude → Items (Ziel-Pools rekursiv aufgelöst)
        var byBuilding = new Dictionary<int, List<(int Item, bool Direct)>>();
        void Add(int target, int item, bool direct, int depth)
        {
            if (index.Pools.TryGetValue(target, out var members) && depth < 6)
            {
                foreach (var m in members) Add(m, item, false, depth + 1);
                return;
            }
            if (!byBuilding.TryGetValue(target, out var l)) byBuilding[target] = l = [];
            if (!l.Any(x => x.Item == item)) l.Add((item, direct));
        }
        foreach (var (item, info) in index.Items)
            if (info.Effects.Count > 0)
                foreach (var t in info.Targets ?? []) Add(t, item, true, 0);
        lock (_lock)
        {
            _iconByGuid = index.Icons;
            _items = index.Items;
            _itemsByBuilding = byBuilding;
        }
    }

    public sealed record ItemEffect(string Kind, double? Value, bool Percent, int? A, int? B);
    public sealed record ItemInfo(string? Template, List<int>? Targets, List<ItemEffect> Effects);
    private sealed record AssetIndexCache(string Key, Dictionary<int, string> Icons, Dictionary<int, ItemInfo> Items, Dictionary<int, List<int>> Pools);

    /// <summary>Items (Spezialisten, Handelskammer-/Rathaus-/Hafenmeisterei-Items …), die auf das Gebäude wirken.
    /// Direct = Gebäude steht selbst in den Zielen (sonst über einen Ziel-Pool).</summary>
    public IReadOnlyList<(int Item, bool Direct, ItemInfo Info)> ItemsAffecting(int building)
    {
        lock (_lock)
            return _itemsByBuilding.TryGetValue(building, out var l)
                ? l.Where(x => _items.ContainsKey(x.Item)).Select(x => (x.Item, x.Direct, _items[x.Item])).ToList()
                : [];
    }

    /// <summary>Icon-Pfad im Spiel (…png) zur GUID, null wenn keins.</summary>
    public string? IconPathOf(int guid)
    {
        lock (_lock) return _iconByGuid.TryGetValue(guid, out var p) ? p : null;
    }

    /// <summary>PNG des Icons zur GUID (wird beim ersten Mal aus dem Archiv entpackt), null wenn nicht verfügbar.</summary>
    public string? IconPng(int guid)
    {
        if (!IsReady || IconPathOf(guid) is not { } texture) return null;
        return TexturePng(texture, IconsDir);
    }

    /// <summary>Textur (Spielpfad …png, im Archiv als …_0.dds) als PNG in dir ablegen; Pfad zurück, null bei Fehler.</summary>
    public string? TexturePng(string texture, string dir)
    {
        var name = Path.GetFileNameWithoutExtension(texture);
        var target = Path.Combine(dir, name + ".png");
        if (File.Exists(target)) return target;
        try
        {
            var ddsPath = texture[..^Path.GetExtension(texture).Length] + "_0.dds";
            var dds = ReadFile(ddsPath);
            if (dds is null) return null;
            using var bmp = DecodeDds(dds);
            if (bmp is null) return null;
            Directory.CreateDirectory(dir);
            using var img = SKImage.FromBitmap(bmp);
            using var png = img.Encode(SKEncodedImageFormat.Png, 100);
            File.WriteAllBytes(target, png.ToArray());
            return target;
        }
        catch (Exception ex)
        {
            log.Add("Assets", $"{texture}: {ex.Message}");
            return null;
        }
    }

    /// <summary>DDS (DX10-Kopf, BC7/BC3/BC1 …) → Bitmap der größten Mip-Stufe.</summary>
    private static SKBitmap? DecodeDds(byte[] dds)
    {
        if (dds.Length < 128 || Encoding.ASCII.GetString(dds, 0, 4) != "DDS ") return null;
        int height = BitConverter.ToInt32(dds, 12), width = BitConverter.ToInt32(dds, 16);
        var fourCc = Encoding.ASCII.GetString(dds, 84, 4);
        var dataStart = 128;
        CompressionFormat format;
        if (fourCc == "DX10")
        {
            dataStart = 148;
            format = BitConverter.ToInt32(dds, 128) switch
            {
                98 or 99 => CompressionFormat.Bc7,
                71 or 72 => CompressionFormat.Bc1,
                74 or 75 => CompressionFormat.Bc2,
                77 or 78 => CompressionFormat.Bc3,
                80 => CompressionFormat.Bc4,
                83 => CompressionFormat.Bc5,
                _ => throw new NotSupportedException($"DXGI-Format {BitConverter.ToInt32(dds, 128)}"),
            };
        }
        else
        {
            format = fourCc switch
            {
                "DXT1" => CompressionFormat.Bc1,
                "DXT3" => CompressionFormat.Bc2,
                "DXT5" => CompressionFormat.Bc3,
                _ => throw new NotSupportedException($"DDS-Format {fourCc}"),
            };
        }
        var blockBytes = format is CompressionFormat.Bc1 or CompressionFormat.Bc4 ? 8 : 16;
        var mip0 = ((width + 3) / 4) * ((height + 3) / 4) * blockBytes;
        var pixels = new BcDecoder().DecodeRaw(dds.AsSpan(dataStart, Math.Min(mip0, dds.Length - dataStart)).ToArray(), width, height, format);
        var bmp = new SKBitmap(width, height, SKColorType.Rgba8888, SKAlphaType.Unpremul);
        var bytes = new byte[width * height * 4];
        for (var i = 0; i < pixels.Length; i++)
        {
            bytes[i * 4] = pixels[i].r; bytes[i * 4 + 1] = pixels[i].g; bytes[i * 4 + 2] = pixels[i].b; bytes[i * 4 + 3] = pixels[i].a;
        }
        System.Runtime.InteropServices.Marshal.Copy(bytes, 0, bmp.GetPixels(), bytes.Length);
        return bmp;
    }

    // ---------------------------------------------------------------- Oberfläche
    /// <summary>Texturen für den Anno-Stil der App (Pergament, Knöpfe, Kopfbanner).</summary>
    public static readonly (string Name, string Texture)[] UiTextures =
    [
        ("background", "data/ui/2kimages/main/assets16/bgr_advanced_difficulties.png"),
        ("button_purple", "data/ui/2kimages/main/assets/button_bg/btn_bar72_purple.png"),
        ("header_pattern", "data/ui/2kimages/main/assets/bg_header_pattern.png"),
        ("button_base", "data/ui/2kimages/main/assets/button_bg/btn_base_rounded.png"),
        ("tab_normal", "data/ui/2kimages/main/assets/button_bg/tab_cutedge_normal.png"),
        ("tab_hover", "data/ui/2kimages/main/assets/button_bg/tab_cutedge_hover.png"),
        ("tab_selected", "data/ui/2kimages/main/assets/button_bg/tab_cutedge_selected.png"),
        ("card", "data/ui/2kimages/main/assets/btn_card.png"),
        ("ribbon", "data/ui/2kimages/main/assets/bgr_flat_header_center.png"),
        ("infotip_header", "data/ui/2kimages/main/assets/bgr_infotip_header.png"),
        ("frame", "data/ui/2kimages/main/assets/bgr_chat_window_frame.png"),
    ];

    private void ExtractUiTextures()
    {
        foreach (var (name, texture) in UiTextures)
        {
            var target = Path.Combine(UiDir, name + ".png");
            if (File.Exists(target)) continue;
            var png = TexturePng(texture, UiDir);
            if (png is not null && png != target) File.Move(png, target, true);
        }
    }

    public string? UiTexture(string name)
    {
        var p = Path.Combine(UiDir, name + ".png");
        return File.Exists(p) ? p : null;
    }

    /// <summary>Lesender Ausschnitt eines Streams (für Dateien innerhalb eines Archivs).</summary>
    private sealed class BoundedStream(Stream inner, long length, Stream? owned = null) : Stream
    {
        protected override void Dispose(bool disposing)
        {
            if (disposing) owned?.Dispose();
            base.Dispose(disposing);
        }

        private long _left = length;
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => length;
        public override long Position { get => length - _left; set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count)
        {
            if (_left <= 0) return 0;
            var n = inner.Read(buffer, offset, (int)Math.Min(count, _left));
            _left -= n;
            return n;
        }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
