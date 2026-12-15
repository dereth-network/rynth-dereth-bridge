// ============================================================================
//  rynth-sidecar - Watchdog.cs
//  The sidecar ends with its host. Its run returns when the host closes the link, but a frame
//  stuck in a plugin's tick, or in a write the host never reads, never gets back to the link
//  to hear it. So a thread of its own watches: once the host's process is gone, or the link
//  has ended, or a stop was asked for (the stop file), the run has a grace period to end by
//  itself; then the process exits.
// ============================================================================

using System.Diagnostics;

namespace RynthSidecar;

public static class Watchdog
{
    /// <summary>How long the run has to end by itself once its host or link is gone.</summary>
    public const int GoneGraceMs = 10_000;
    /// <summary>How long the run has to end by itself once a stop was asked for (its end commands and the host's logout take seconds).</summary>
    public const int StopGraceMs = 45_000;

    /// <summary>Why the run should be over, and how long it may take, or null while nothing says so.</summary>
    public static (string Why, int GraceMs)? Due(bool hostGone, bool linkEnded, bool stopAsked)
    {
        if (hostGone) return ("the host's process is gone", GoneGraceMs);
        if (linkEnded) return ("the link to the host has ended", GoneGraceMs);
        if (stopAsked) return ("a stop was asked for", StopGraceMs);
        return null;
    }

    /// <summary>Watch on a background thread; <paramref name="exit"/> runs (once) when a due run hasn't ended in time.</summary>
    public static void Start(long? hostPid, Func<bool> linkEnded, string stopFile, Action<string> exit)
    {
        var thread = new Thread(() =>
        {
            Stopwatch? since = null;
            while (true)
            {
                Thread.Sleep(500);
                var due = Due(hostPid is long pid && !Alive(pid), linkEnded(), stopFile.Length > 0 && File.Exists(stopFile));
                if (due is not (string why, int grace)) { since = null; continue; }
                since ??= Stopwatch.StartNew();
                if (since.ElapsedMilliseconds < grace) continue;
                exit($"{why}, and the run didn't end within {grace / 1000} s");
                return;
            }
        })
        { IsBackground = true, Name = "sidecar watchdog" };
        thread.Start();
    }

    private static bool Alive(long pid)
    {
        try
        {
            using var p = Process.GetProcessById((int)pid);
            return !p.HasExited;
        }
        catch (ArgumentException) { return false; }
        catch (InvalidOperationException) { return false; }
    }
}
