// One request a plugin's action became at the fed session: the game action RynthCore's host built, read
// back (Requests.Read), or the session member it came through ("Use", "Cast", "SetAutoRun", ...), and its
// arguments, in order. The session hands each to its sink: the mirror link turns it into contract calls.

using System.Globalization;
using System.Text;

namespace RynthSidecar;

public sealed record WorldRequest(string Op, IReadOnlyList<KeyValuePair<string, object?>> Args)
{
    public static WorldRequest Of(string op, params (string Key, object? Value)[] args)
        => new(op, args.Select(a => new KeyValuePair<string, object?>(a.Key, a.Value)).ToArray());

    public object? this[string key] => Args.FirstOrDefault(a => a.Key == key).Value;

    public uint U32(string key) => this[key] is uint u ? u : Convert.ToUInt32(this[key], CultureInfo.InvariantCulture);
    public int I32(string key) => this[key] is int i ? i : Convert.ToInt32(this[key], CultureInfo.InvariantCulture);
    public float F32(string key) => this[key] is float f ? f : Convert.ToSingle(this[key], CultureInfo.InvariantCulture);
    public bool Bool(string key) => this[key] is true;
    public string Str(string key) => this[key] as string ?? "";

    public override string ToString()
    {
        var sb = new StringBuilder(Op).Append('(');
        for (int i = 0; i < Args.Count; i++)
        {
            if (i > 0) sb.Append(", ");
            sb.Append(Args[i].Key).Append('=').Append(Format(Args[i].Value));
        }
        return sb.Append(')').ToString();
    }

    private static string Format(object? v) => v switch
    {
        null => "null",
        uint u when u > 0xFFFF => $"0x{u:X8}",
        string s => '"' + s + '"',
        IEnumerable<uint> list => "[" + string.Join(",", list.Select(x => $"0x{x:X8}")) + "]",
        IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
        _ => v.ToString() ?? "",
    };
}

public interface IRequestSink
{
    void Request(WorldRequest request);
}

/// <summary>A sink that keeps every request (tests, counts).</summary>
public sealed class RequestLog : IRequestSink
{
    public List<WorldRequest> Requests { get; } = new();

    /// <summary>Told each request too, after it is kept.</summary>
    public Action<WorldRequest>? Then { get; set; }

    public void Request(WorldRequest request)
    {
        Requests.Add(request);
        Then?.Invoke(request);
    }
}
