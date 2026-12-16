// ============================================================================
//  rynth-sidecar - SharedLog.cs
//  A log file more than one bridge appends to: a player's second client starts a second bridge
//  with the same data folder. Each line is written at the file's end as it is then, under a lock
//  named for the file that every bridge on the machine takes, so neither writes over the other's
//  lines; and each line carries its writer's process id.
// ============================================================================

using System.Security.Cryptography;
using System.Text;

namespace RynthSidecar;

public static class SharedLog
{
    /// <summary>The log at <paramref name="path"/>, opened for appending alongside any other writer.</summary>
    public static TextWriter Open(string path) => new Writer(path);

    /// <summary>A line of the log: the time, this process's id, the text.</summary>
    public static string Line(string text) => $"{DateTime.Now:HH:mm:ss.fff} [{Environment.ProcessId}] {text}";

    private sealed class Writer : TextWriter
    {
        private static readonly Encoding Utf8 = new UTF8Encoding(false);
        private readonly FileStream _file;
        private readonly Mutex _lock;

        public Writer(string path)
        {
            string full = Path.GetFullPath(path);
            _file = new FileStream(full, FileMode.OpenOrCreate, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
            byte[] key = SHA256.HashData(Encoding.UTF8.GetBytes(full.ToUpperInvariant()));
            _lock = new Mutex(false, @"Local\rynth-dereth-bridge-log-" + Convert.ToHexString(key, 0, 12));
        }

        public override Encoding Encoding => Utf8;

        public override void Write(char value) => Append(value.ToString());

        public override void Write(string? value) => Append(value ?? "");

        public override void WriteLine(string? value) => Append((value ?? "") + Environment.NewLine);

        private void Append(string text)
        {
            byte[] bytes = Utf8.GetBytes(text);
            try { _lock.WaitOne(); }
            catch (AbandonedMutexException) { }
            try
            {
                _file.Seek(0, SeekOrigin.End);
                _file.Write(bytes);
                _file.Flush();
            }
            finally { _lock.ReleaseMutex(); }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _file.Dispose();
                _lock.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
