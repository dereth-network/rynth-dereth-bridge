// What the bridge counted, for its log and the end-of-run summary.

using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace RynthLinkBridge;

public sealed class Stats
{
    public long Frames, Received, Sent, Kills, Deaths, Replays, OwnActions, OursSeen, Poses, Cameras, Commands, Inputs,
        Textures, UiFrames, FramesDrawn, ShapeBatches, Completed, Unwrapped;

    /// <summary>Rynth's game actions by type; contract calls made by action or operation; their errors; actions failed by reason; refusals.</summary>
    public readonly SortedDictionary<string, long> Requested = new(), Calls = new(), CallErrors = new(), Failed = new(), Refused = new();

    public void Count(SortedDictionary<string, long> d, string key) => d[key] = d.TryGetValue(key, out long n) ? n + 1 : 1;

    public string Summary(double seconds)
    {
        var b = new StringBuilder();
        b.Append($"summary at {seconds:F0} s: frames {Frames}, messages received {Received}, sent {Sent}; kills {Kills}, deaths {Deaths}; ");
        b.Append($"replays {Replays}; own actions passed to Rynth {OwnActions}, ours seen {OursSeen}; poses {Poses}, cameras {Cameras}; ");
        b.Append($"commands {Commands}, panel inputs {Inputs}; textures {Textures}, panel frames {UiFrames} ({FramesDrawn} drawn); shape batches {ShapeBatches}; ");
        b.Append($"actions completed {Completed}; game events given their envelope {Unwrapped}");
        Section(b, "Rynth's game actions, by type", Requested);
        Section(b, "contract calls, by action or operation", Calls);
        Section(b, "actions failed, by reason", Failed);
        Section(b, "call errors", CallErrors);
        Section(b, "refused (no such action in Dereth)", Refused);
        return b.ToString();
    }

    private static void Section(StringBuilder b, string title, SortedDictionary<string, long> d)
    {
        if (d.Count == 0) return;
        b.Append("\n  ").Append(title).Append(": ").Append(string.Join(", ", d.Select(kv => $"{kv.Key} {kv.Value}")));
    }
}
