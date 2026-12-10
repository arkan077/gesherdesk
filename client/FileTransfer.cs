using System.Text.Json;

namespace GesherDesk;

/// <summary>
/// File transfer over the session's relay connection, in either direction.
/// Wire format (JSON text, so the relay forwards it both ways):
///   {t:"fs", id, name, size}   start
///   {t:"fc", id, data}         chunk (base64)
///   {t:"fe", id}               end
///   {t:"fx", id}               cancelled by the sender
/// Received files go to Desktop\קבצים שהתקבלו, never overwriting an existing file.
/// </summary>
static class FileTransfer
{
    public const int ChunkSize = 256 * 1024;
    public const long MaxSize = 4L * 1024 * 1024 * 1024;

    public static string ReceivedFolder => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "קבצים שהתקבלו");

    /// <summary>Sends one file. Reports progress 0..100.</summary>
    public static async Task SendAsync(RelayConnection relay, string path, Action<int>? progress, CancellationToken ct = default)
    {
        var info = new FileInfo(path);
        if (info.Length > MaxSize) throw new IOException("הקובץ גדול מדי (מעל 4GB).");
        var id = Guid.NewGuid().ToString("N");
        await relay.SendJsonAsync(new { t = "fs", id, name = info.Name, size = info.Length });
        var buffer = new byte[ChunkSize];
        long sent = 0;
        try
        {
            await using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, ChunkSize, useAsync: true);
            int n;
            while ((n = await fs.ReadAsync(buffer, ct)) > 0)
            {
                if (!relay.IsOpen) throw new IOException("החיבור נסגר.");
                await relay.SendJsonAsync(new { t = "fc", id, data = Convert.ToBase64String(buffer, 0, n) });
                sent += n;
                progress?.Invoke(info.Length == 0 ? 100 : (int)(sent * 100 / info.Length));
            }
            await relay.SendJsonAsync(new { t = "fe", id });
            progress?.Invoke(100);
        }
        catch
        {
            _ = relay.SendJsonAsync(new { t = "fx", id });
            throw;
        }
    }
}

/// <summary>Writes incoming files to disk. Events fire on the relay's background thread.</summary>
sealed class FileReceiver : IDisposable
{
    sealed class Incoming
    {
        public required string Name, TempPath;
        public required FileStream Stream;
        public long Size, Received;
    }

    readonly Dictionary<string, Incoming> _files = new();

    public event Action<string, int>? Progress;          // file name, percent
    public event Action<string, string>? Completed;      // file name, full path
    public event Action<string, string>? Failed;         // file name, reason

    /// <summary>Returns true when the message was part of a file transfer.</summary>
    public bool Handle(JsonElement m)
    {
        var t = m.Str("t");
        if (t is not ("fs" or "fc" or "fe" or "fx")) return false;
        var id = m.Str("id");
        if (id == null) return true;

        lock (_files)
        {
            try
            {
                switch (t)
                {
                    case "fs":
                    {
                        var name = SafeName(m.Str("name"));
                        var size = (long)m.Num("size");
                        if (size > FileTransfer.MaxSize) { Failed?.Invoke(name, "הקובץ גדול מדי"); return true; }
                        Directory.CreateDirectory(FileTransfer.ReceivedFolder);
                        var temp = Path.Combine(FileTransfer.ReceivedFolder, $".{id}.part");
                        _files[id] = new Incoming
                        {
                            Name = name, TempPath = temp, Size = size,
                            Stream = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None),
                        };
                        Progress?.Invoke(name, 0);
                        break;
                    }
                    case "fc":
                    {
                        if (!_files.TryGetValue(id, out var f)) return true;
                        var data = Convert.FromBase64String(m.Str("data") ?? "");
                        f.Received += data.Length;
                        if (f.Received > FileTransfer.MaxSize) { Abort(id, "הקובץ גדול מדי"); return true; }
                        f.Stream.Write(data);
                        Progress?.Invoke(f.Name, f.Size == 0 ? 100 : (int)Math.Min(100, f.Received * 100 / f.Size));
                        break;
                    }
                    case "fe":
                    {
                        if (!_files.Remove(id, out var f)) return true;
                        f.Stream.Dispose();
                        var final = UniquePath(f.Name);
                        File.Move(f.TempPath, final);
                        Completed?.Invoke(f.Name, final);
                        break;
                    }
                    case "fx":
                        Abort(id, "השליחה בוטלה");
                        break;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FormatException)
            {
                Abort(id, ex.Message);
            }
        }
        return true;
    }

    void Abort(string id, string reason)
    {
        if (!_files.Remove(id, out var f)) return;
        try { f.Stream.Dispose(); File.Delete(f.TempPath); } catch { }
        Failed?.Invoke(f.Name, reason);
    }

    static string SafeName(string? name)
    {
        name = Path.GetFileName(name ?? "");
        foreach (var c in Path.GetInvalidFileNameChars()) name = name.Replace(c, '_');
        name = name.Trim().TrimStart('.');
        return string.IsNullOrEmpty(name) ? "file" : (name.Length > 150 ? name[^150..] : name);
    }

    static string UniquePath(string name)
    {
        var path = Path.Combine(FileTransfer.ReceivedFolder, name);
        var stem = Path.GetFileNameWithoutExtension(name);
        var ext = Path.GetExtension(name);
        for (int i = 1; File.Exists(path); i++)
            path = Path.Combine(FileTransfer.ReceivedFolder, $"{stem} ({i}){ext}");
        return path;
    }

    public void Dispose()
    {
        lock (_files)
        {
            foreach (var id in _files.Keys.ToArray()) Abort(id, "החיבור נסגר");
        }
    }
}
