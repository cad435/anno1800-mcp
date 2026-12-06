namespace Anno1800Mcp.Core;

public sealed record LogEntry(DateTime Time, string Source, string Message)
{
    public override string ToString() => $"{Time:HH:mm:ss}  [{Source}]  {Message}";
}

/// <summary>Thread-sicheres Protokoll (MCP-Aufrufe, Bridge-Ereignisse) für die GUI.</summary>
public sealed class ActivityLog
{
    private const int MaxEntries = 500;
    private readonly object _lock = new();
    private readonly List<LogEntry> _entries = [];

    public event Action<LogEntry>? EntryAdded;

    /// <summary>Protokolldatei: %LOCALAPPDATA%\Anno1800Mcp\app.log (wird beim Start neu angelegt).</summary>
    public string FilePath { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Anno1800Mcp", "app.log");

    public ActivityLog()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, $"Anno1800Mcp gestartet {DateTime.Now:yyyy-MM-dd HH:mm:ss}{Environment.NewLine}");
        }
        catch { /* Protokolldatei ist optional */ }
    }

    public void Add(string source, string message)
    {
        var entry = new LogEntry(DateTime.Now, source, message);
        lock (_lock)
        {
            _entries.Add(entry);
            if (_entries.Count > MaxEntries) _entries.RemoveAt(0);
            try { File.AppendAllText(FilePath, entry + Environment.NewLine); } catch { }
        }
        EntryAdded?.Invoke(entry);
    }

    public IReadOnlyList<LogEntry> Snapshot()
    {
        lock (_lock) return [.. _entries];
    }
}
