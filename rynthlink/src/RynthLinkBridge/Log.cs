// The bridge's log: a file of its own. Dereth shows what a plugin's program writes on its standard error in the
// plugin's console, in the player's chat, so the log goes there only when it has no file to go to.

using System;
using System.IO;

namespace RynthLinkBridge;

public sealed class Log : IDisposable
{
    private readonly StreamWriter? _file;
    private readonly object _lock = new();

    public Log(string? path)
    {
        if (path == null) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
            _file = new StreamWriter(new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete)) { AutoFlush = true };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"rynthlink-bridge: no log file at {path}: {ex.Message}");
        }
    }

    public void Line(string text)
    {
        lock (_lock)
        {
            if (_file != null)
            {
                _file.WriteLine($"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} {text}");
                return;
            }
            try { Console.Error.WriteLine("rynthlink-bridge: " + text); }
            catch (IOException) { }
        }
    }

    public void Dispose()
    {
        lock (_lock) _file?.Dispose();
    }
}
