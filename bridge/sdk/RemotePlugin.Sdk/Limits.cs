using System;

namespace RemotePlugin.Sdk;

/// <summary>The socket binding's limits on one frame. A frame past any of them closes the connection.</summary>
public static class FrameLimits
{
    /// <summary>The JSON's length in bytes.</summary>
    public const uint MaxJsonBytes = 16u * 1024 * 1024;

    /// <summary>The number of JSON values in one frame (every object, array, string, number, boolean and null).</summary>
    public const int MaxJsonValues = 262_144;

    /// <summary>The number of attachments.</summary>
    public const uint MaxAttachments = 1024;

    /// <summary>One attachment's length in bytes.</summary>
    public const uint MaxAttachmentBytes = 16u * 1024 * 1024;

    /// <summary>The whole frame's length in bytes, its length prefixes included.</summary>
    public const uint MaxFrameBytes = 32u * 1024 * 1024;

    /// <summary>
    /// How deep JSON may nest. The binding sets no depth; this is the reader's own bound, kept high
    /// enough that no frame within the other limits a host is likely to send reaches it.
    /// </summary>
    public const int MaxDepth = 1000;
}

/// <summary>Something the other side sent broke the protocol; the connection is closed.</summary>
public class ProtocolException : Exception
{
    public ProtocolException(string message) : base(message) { }
    public ProtocolException(string message, Exception inner) : base(message, inner) { }
}

/// <summary>A frame was past one of the <see cref="FrameLimits"/>.</summary>
public sealed class FrameLimitException : ProtocolException
{
    public FrameLimitException(string message) : base(message) { }
}

/// <summary>The host answered the hello with <c>refused</c>.</summary>
public sealed class RefusedException : Exception
{
    public string Reason { get; }

    public RefusedException(string reason) : base("The host refused the plugin: " + reason)
    {
        Reason = reason;
    }
}

/// <summary>The connection is closed, by the host's <c>bye</c>, a fault or the plugin's own cancellation.</summary>
public sealed class ConnectionClosedException : Exception
{
    public ConnectionClosedException(string message) : base(message) { }
    public ConnectionClosedException(string message, Exception? inner) : base(message, inner) { }
}

/// <summary>A call the host answered with <c>err</c>, or one the SDK answered for it (<c>late</c>).</summary>
public sealed class HostCallException : Exception
{
    /// <summary><c>unknown</c>, <c>bad_args</c>, <c>failed</c>, <c>unavailable</c> or <c>late</c>.</summary>
    public string Kind { get; }

    /// <summary>The error's text, as a Lua plugin would see it raised.</summary>
    public string Text { get; }

    public string Op { get; }

    public HostCallException(string op, string kind, string text) : base($"{op}: {kind}: {text}")
    {
        Op = op;
        Kind = kind;
        Text = text;
    }
}
