using System.Text.Json;
using System.Text.Json.Serialization;

namespace Isola.Core;

/// <summary>JSON load/save with atomic writes. Corrupt or missing files yield new T(); a file that
/// exists but can't be read is first copied to ".bad".</summary>
public static class JsonStore
{
    private static readonly object Gate = new();
    private static readonly HashSet<string> NotBackedUp = new(StringComparer.OrdinalIgnoreCase);

    public static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        Converters = { new JsonStringEnumConverter() },
    };

    public static T Load<T>(string path) where T : new()
    {
        try
        {
            lock (Gate)
            {
                if (!File.Exists(path)) return new T();
                var json = ReadWithRetry(path);
                return JsonSerializer.Deserialize<T>(json, Options) ?? throw new JsonException();
            }
        }
        catch (Exception ex)
        {
            Log.Warn($"Impostazioni illeggibili, uso i valori predefiniti: {Path.GetFileName(path)} ({ex.GetType().Name})");
            lock (Gate) { if (!TryBackup(path)) NotBackedUp.Add(path); }
            return new T();
        }
    }

    public static void Save<T>(string path, T value)
    {
        try
        {
            var json = JsonSerializer.Serialize(value, Options);
            lock (Gate)
            {
                if (NotBackedUp.Contains(path))
                {
                    if (!TryBackup(path)) throw new IOException("file illeggibile, non ancora copiato in .bad");
                    NotBackedUp.Remove(path);
                }
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                WriteAtomic(path, json);
            }
        }
        catch (Exception ex)
        {
            Log.Error($"Salvataggio non riuscito: {Path.GetFileName(path)}", ex);
        }
    }

    /// <summary>Reads a file, retrying for about 0.3 s if another process has it locked.</summary>
    internal static string ReadWithRetry(string path)
    {
        for (int attempt = 1; ; attempt++)
        {
            try { return File.ReadAllText(path); }
            catch (IOException) when (attempt < 4) { Thread.Sleep(100); }
        }
    }

    /// <summary>Keeps a copy of a file that couldn't be loaded, so that saving over it loses nothing.
    /// False if the copy couldn't be made (e.g. still locked).</summary>
    internal static bool TryBackup(string path)
    {
        try
        {
            if (!File.Exists(path)) return true;
            var data = File.ReadAllBytes(path);
            var copies = Directory.GetFiles(Path.GetDirectoryName(path)!, Path.GetFileName(path) + "*.bad");
            if (copies.Any(c => File.ReadAllBytes(c).AsSpan().SequenceEqual(data))) return true;
            var bad = path + ".bad";
            if (File.Exists(bad)) bad = $"{path}.{DateTime.Now:yyyyMMdd-HHmmssfff}.bad";
            File.WriteAllBytes(bad, data);
            return true;
        }
        catch { return false; }
    }

    /// <summary>Writes "path.tmp", flushes it to disk, then renames it over the file: a crash or a
    /// power cut leaves either the old file or the new one, never a truncated one.</summary>
    public static void WriteAtomic(string path, string text)
    {
        var tmp = path + ".tmp";
        using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
        using (var w = new StreamWriter(fs, new System.Text.UTF8Encoding(false)))
        {
            w.Write(text);
            w.Flush();
            fs.Flush(flushToDisk: true);
        }
        File.Move(tmp, path, overwrite: true);
    }
}
