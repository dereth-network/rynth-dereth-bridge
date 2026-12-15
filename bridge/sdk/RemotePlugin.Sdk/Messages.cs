using System;
using System.Collections.Generic;
using System.Linq;

namespace RemotePlugin.Sdk;

/// <summary>
/// The contract's messages: every type name and field name the SDK reads or writes, in one place, so
/// a change to the protocol is an edit here.
/// </summary>
public static class Messages
{
    /// <summary>The protocol versions this SDK speaks.</summary>
    public static readonly IReadOnlyList<int> ProtocolVersions = new[] { 1 };

    /// <summary>The SDK's name and version, sent in the hello's <c>sdk</c>.</summary>
    public const string SdkName = "remote-plugin-dotnet/0.1.0";

    public const string TypeKey = "t";

    // Message types.
    public const string Hello = "hello";
    public const string Welcome = "welcome";
    public const string Refused = "refused";
    public const string Init = "init";
    public const string Deliver = "deliver";
    public const string Call = "call";
    public const string Result = "result";
    public const string Done = "done";
    public const string Over = "over";
    public const string Frame = "frame";
    public const string FrameDone = "frame-done";
    public const string Bye = "bye";

    /// <summary>The prefix of an extension namespace (<c>x-&lt;client&gt;</c>).</summary>
    public const string ExtensionPrefix = "x-";

    // Modes, paces and feeds.
    public const string ModeInFrame = "in-frame";
    public const string ModeMirror = "mirror";
    public const string PaceFree = "free";
    public const string PaceLockstep = "lockstep";
    public const string FeedMessagesRaw = "messages.raw";
    public const string FeedFrameFacts = "frame.facts";
    /// <summary>Reserved in the hello; no host fills it yet.</summary>
    public const string FeedSnapshot = "snapshot";

    // Events the raw-message feed arrives as, in in-frame mode: the event's data is the message's bytes.
    public const string EventRawReceived = "messages.raw.received";
    public const string EventRawSent = "messages.raw.sent";

    // Error kinds of a result's err.
    public const string ErrUnknown = "unknown";
    public const string ErrBadArgs = "bad_args";
    public const string ErrFailed = "failed";
    public const string ErrUnavailable = "unavailable";
    public const string ErrLate = "late";

    // Message directions in a mirror frame.
    public const string DirReceived = "received";
    public const string DirSent = "sent";

    /// <summary>Whether a message type belongs to an extension namespace.</summary>
    public static bool IsExtension(string type) => type.StartsWith(ExtensionPrefix, StringComparison.Ordinal);

    /// <summary>The type of a decoded message, or a <see cref="ProtocolException"/> when it has none.</summary>
    public static string TypeOf(PluginValue message)
    {
        if (message.TryGet(TypeKey, out var t) && t.Kind == ValueKind.String)
        {
            return t.AsString();
        }
        throw new ProtocolException("A message has no \"t\" naming its type.");
    }

    /// <summary>A message: its type first, then its fields.</summary>
    public static PluginValue Make(string type, params (string Key, PluginValue Value)[] fields) =>
        PluginValue.Map(new[] { (TypeKey, PluginValue.From(type)) }.Concat(fields).ToArray());

    public static PluginValue MakeHello(HelloOptions options, string? token)
    {
        var fields = new List<(string, PluginValue)>
        {
            ("protocol", PluginValue.List(ProtocolVersions.Select(v => PluginValue.From(v)))),
        };
        if (token is not null)
        {
            fields.Add(("token", token));
        }
        fields.Add(("mode", options.Mode == PluginMode.Mirror ? ModeMirror : ModeInFrame));
        fields.Add(("plugin", options.Manifest));
        fields.Add(("feeds", PluginValue.List(options.Feeds.Select(f => PluginValue.From(f)))));
        fields.Add(("pace", options.Pace == Pace.Lockstep ? PaceLockstep : PaceFree));
        fields.Add(("sdk", options.Sdk ?? SdkName));
        return Make(Hello, fields.ToArray());
    }

    public static PluginValue MakeCall(long id, long? entry, string op, PluginValue args) => entry is long e
        ? Make(Call, ("id", id), ("entry", e), ("op", op), ("args", args))
        : Make(Call, ("id", id), ("op", op), ("args", args));

    public static PluginValue MakeDoneValue(long entry, PluginValue value) => Make(Done, ("entry", entry), ("value", value));

    public static PluginValue MakeDoneError(long entry, string error) => Make(Done, ("entry", entry), ("error", error));

    public static PluginValue MakeFrameDone(long n) => Make(FrameDone, ("n", n));

    /// <summary>A required whole-number field.</summary>
    public static long RequireInt(PluginValue message, string field)
    {
        if (message.TryGet(field, out var v) && v.Kind == ValueKind.Integer)
        {
            return v.AsInt64();
        }
        throw new ProtocolException($"\"{TypeOf(message)}\" needs a whole-number \"{field}\".");
    }

    /// <summary>A required string field.</summary>
    public static string RequireString(PluginValue message, string field)
    {
        if (message.TryGet(field, out var v) && v.Kind == ValueKind.String)
        {
            return v.AsString();
        }
        throw new ProtocolException($"\"{TypeOf(message)}\" needs a string \"{field}\".");
    }
}

/// <summary>A result's answer: its value, or its error.</summary>
public readonly struct CallResult
{
    public PluginValue Value { get; }
    public string? ErrorKind { get; }
    public string? ErrorText { get; }
    public bool IsOk => ErrorKind is null;

    private CallResult(PluginValue value, string? kind, string? text)
    {
        Value = value;
        ErrorKind = kind;
        ErrorText = text;
    }

    public static CallResult Ok(PluginValue value) => new(value, null, null);
    public static CallResult Error(string kind, string text) => new(PluginValue.Null, kind, text);

    /// <summary>The value, or a <see cref="HostCallException"/> carrying the error.</summary>
    public PluginValue Unwrap(string op) => IsOk ? Value : throw new HostCallException(op, ErrorKind!, ErrorText ?? "");

    /// <summary>Reads a <c>result</c> message's <c>ok</c> or <c>err</c>.</summary>
    public static CallResult FromMessage(PluginValue message)
    {
        if (message.TryGet("ok", out var ok))
        {
            return Ok(ok);
        }
        if (message.TryGet("err", out var err) && err.Kind == ValueKind.Map)
        {
            return Error(err.GetString("kind") ?? Messages.ErrFailed, err.GetString("text") ?? "");
        }
        throw new ProtocolException("A result has neither \"ok\" nor an \"err\" object.");
    }

    public override string ToString() => IsOk ? "ok " + Value : $"err {ErrorKind}: {ErrorText}";
}
