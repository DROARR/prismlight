namespace PrismLight;

/// <summary>A small troubleshooting log (Documents\PrismLight\prismlight.log, capped at 1 MB). Repeated identical
/// messages are counted instead of written again, so an error that happens every frame can't flood the disk.</summary>
public static class Diag
{
    static readonly object Lock = new();
    static string _last = "";
    static int _repeats;
    static DateTime _lastWritten = DateTime.MinValue;
    public static string? PathOverride;

    static string FilePath => PathOverride ?? Path.Combine(Settings.Folder, "prismlight.log");

    public static void Log(string msg)
    {
        lock (Lock)
        {
            try
            {
                if (msg == _last && (DateTime.Now - _lastWritten).TotalSeconds < 60) { _repeats++; return; }
                var f = FilePath;
                Directory.CreateDirectory(Path.GetDirectoryName(f)!);
                if (File.Exists(f) && new FileInfo(f).Length > 1_000_000) File.Move(f, f + ".old", overwrite: true);
                var text = (_repeats > 0 ? $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}  (previous message repeated {_repeats} more times)\n" : "")
                           + $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}  {msg}\n";
                File.AppendAllText(f, text);
                _last = msg; _repeats = 0; _lastWritten = DateTime.Now;
            }
            catch { /* logging must never break lighting */ }
        }
    }
}
