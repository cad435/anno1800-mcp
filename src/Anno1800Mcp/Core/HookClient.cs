using System.IO.Pipes;
using System.Text;

namespace Anno1800Mcp.Core;

/// <summary>
/// Client für die Named Pipe der Proxy-DLL im Spiel (<c>\\.\pipe\anno1800mcp</c>, hook/proxy).
/// Die DLL hat nur eine Pipe-Instanz: ist sie gerade belegt (z. B. durch ein Python-Werkzeug), wird erneut versucht.
/// </summary>
public sealed class HookClient
{
    public const string PipeName = "anno1800mcp";
    private readonly SemaphoreSlim _gate = new(1, 1);

    /// <summary>Sendet eine Befehlszeile und liefert die Antwort ("ok …" oder "err …").</summary>
    public async Task<string> CallAsync(string command, TimeSpan replyTimeout, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var connectDeadline = DateTime.UtcNow + TimeSpan.FromSeconds(5);
            while (true)
            {
                await using var pipe = new NamedPipeClientStream(".", PipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
                try
                {
                    await pipe.ConnectAsync(500, ct);
                }
                catch (TimeoutException)
                {
                    if (DateTime.UtcNow > connectDeadline)
                        throw new InvalidOperationException(
                            "Hook-DLL nicht erreichbar (Pipe \\\\.\\pipe\\anno1800mcp). Läuft Anno 1800 mit der Proxy-python35.dll?");
                    continue;
                }
                pipe.ReadMode = PipeTransmissionMode.Message;
                await pipe.WriteAsync(Encoding.ASCII.GetBytes(command), ct);
                await pipe.FlushAsync(ct);

                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                cts.CancelAfter(replyTimeout);
                using var reply = new MemoryStream();
                var buffer = new byte[64 * 1024];
                do
                {
                    var n = await pipe.ReadAsync(buffer, cts.Token);
                    if (n == 0) break;
                    reply.Write(buffer, 0, n);
                } while (!pipe.IsMessageComplete);
                return Encoding.UTF8.GetString(reply.ToArray());
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Wert aus einer Antwort wie "ok version=0.5.0 pid=…" (null, wenn nicht vorhanden).</summary>
    public static string? Field(string reply, string key)
    {
        foreach (var part in reply.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            if (part.StartsWith(key + "=", StringComparison.Ordinal)) return part[(key.Length + 1)..];
        return null;
    }
}
