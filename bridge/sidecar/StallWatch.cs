// ============================================================================
//  rynth-sidecar - StallWatch.cs
//  Which step of a frame the sidecar is in, and a line when it stays there (or no frame comes) for
//  more than a few seconds: for a sidecar that stops without a word.
// ============================================================================

using System.Diagnostics;

namespace RynthSidecar;

public sealed class StallWatch : IDisposable
{
    private readonly Action<string> _log;
    private readonly Thread _thread;
    private volatile string _stage = "waiting for a frame";
    private long _since = Stopwatch.GetTimestamp(), _frames, _lastN;
    private volatile bool _done;

    public StallWatch(Action<string> log)
    {
        _log = log;
        _thread = new Thread(Watch) { IsBackground = true, Name = "stall watch" };
        _thread.Start();
    }

    /// <summary>The frame's next step.</summary>
    public void Stage(string stage)
    {
        _stage = stage;
        Interlocked.Exchange(ref _since, Stopwatch.GetTimestamp());
    }

    /// <summary>The frame is done.</summary>
    public void Done(long n)
    {
        Interlocked.Increment(ref _frames);
        Interlocked.Exchange(ref _lastN, n);
        Stage("waiting for a frame");
    }

    private void Watch()
    {
        long reported = 0;
        while (!_done)
        {
            Thread.Sleep(1000);
            double secs = Stopwatch.GetElapsedTime(Interlocked.Read(ref _since)).TotalSeconds;
            if (secs < 5) { reported = 0; continue; }
            long bucket = (long)(secs / 10) + 1;
            if (bucket == reported) continue;
            reported = bucket;
            _log($"[stall] {_stage} for {secs:F0} s; {Interlocked.Read(ref _frames)} frames done, the last n {Interlocked.Read(ref _lastN)}");
        }
    }

    public void Dispose() => _done = true;
}
