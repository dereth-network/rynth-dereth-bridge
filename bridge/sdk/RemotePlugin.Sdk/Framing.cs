using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;

namespace RemotePlugin.Sdk;

/// <summary>One frame as bytes: its JSON and its attachments, not yet read as values.</summary>
public sealed class RawFrame
{
    public ReadOnlyMemory<byte> Json { get; }
    public IReadOnlyList<ReadOnlyMemory<byte>> Attachments { get; }

    public RawFrame(ReadOnlyMemory<byte> json, IReadOnlyList<ReadOnlyMemory<byte>> attachments)
    {
        Json = json;
        Attachments = attachments;
    }

    /// <summary>The frame's length on the wire, its length prefixes included.</summary>
    public long WireLength
    {
        get
        {
            long total = 8 + (long)Json.Length;
            foreach (var a in Attachments)
            {
                total += 4 + (long)a.Length;
            }
            return total;
        }
    }

    /// <summary>Throws <see cref="FrameLimitException"/> when the frame is past a limit.</summary>
    public void CheckLimits()
    {
        if ((uint)Json.Length > FrameLimits.MaxJsonBytes)
        {
            throw new FrameLimitException($"The frame's JSON is {Json.Length} bytes; at most {FrameLimits.MaxJsonBytes}.");
        }
        if ((uint)Attachments.Count > FrameLimits.MaxAttachments)
        {
            throw new FrameLimitException($"The frame has {Attachments.Count} attachments; at most {FrameLimits.MaxAttachments}.");
        }
        foreach (var a in Attachments)
        {
            if ((uint)a.Length > FrameLimits.MaxAttachmentBytes)
            {
                throw new FrameLimitException($"An attachment is {a.Length} bytes; at most {FrameLimits.MaxAttachmentBytes}.");
            }
        }
        if (WireLength > FrameLimits.MaxFrameBytes)
        {
            throw new FrameLimitException($"The frame is {WireLength} bytes; at most {FrameLimits.MaxFrameBytes}.");
        }
    }

    /// <summary>The frame's bytes: <c>u32 json_len, u32 attach_count</c>, the JSON, then each attachment as <c>u32 len</c> and its bytes.</summary>
    public byte[] ToBytes()
    {
        CheckLimits();
        var bytes = new byte[(int)WireLength];
        var span = bytes.AsSpan();
        BinaryPrimitives.WriteUInt32LittleEndian(span, (uint)Json.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(span.Slice(4), (uint)Attachments.Count);
        int at = 8;
        Json.Span.CopyTo(span.Slice(at));
        at += Json.Length;
        foreach (var a in Attachments)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(span.Slice(at), (uint)a.Length);
            at += 4;
            a.Span.CopyTo(span.Slice(at));
            at += a.Length;
        }
        return bytes;
    }
}

/// <summary>
/// Reads frames from bytes as they arrive, in pieces of any size. Every length is checked against
/// <see cref="FrameLimits"/> as soon as its prefix is read, before anything is allocated for it, so a
/// hostile length never reserves memory. After an error the decoder stays faulted.
/// </summary>
public sealed class FrameDecoder
{
    private enum Stage { Header, Json, AttachmentLength, Attachment }

    private Stage _stage = Stage.Header;
    private readonly byte[] _prefix = new byte[8];
    private int _prefixFilled;
    private byte[] _body = Array.Empty<byte>();
    private int _bodyFilled;
    private byte[] _json = Array.Empty<byte>();
    private uint _attachCount;
    private List<ReadOnlyMemory<byte>> _attachments = new();
    private long _frameBytes;
    private ProtocolException? _fault;

    /// <summary>True between frames: nothing of a frame has been read yet.</summary>
    public bool AtBoundary => _stage == Stage.Header && _prefixFilled == 0;

    /// <summary>Takes <paramref name="data"/> and appends every frame it completes to <paramref name="frames"/>.</summary>
    public void Feed(ReadOnlySpan<byte> data, List<RawFrame> frames)
    {
        if (_fault is not null)
        {
            throw _fault;
        }
        try
        {
            while (true)
            {
                // A frame with no attachments, or a zero-length one, completes without needing more bytes.
                if (_stage == Stage.AttachmentLength && _attachments.Count == _attachCount)
                {
                    frames.Add(new RawFrame(_json, _attachments));
                    Reset();
                    continue;
                }
                // A prefix needs bytes; an empty body completes with none.
                if (data.IsEmpty && _stage is Stage.Header or Stage.AttachmentLength)
                {
                    return;
                }
                switch (_stage)
                {
                    case Stage.Header:
                        if (!FillPrefix(ref data, 8))
                        {
                            return;
                        }
                        uint jsonLen = BinaryPrimitives.ReadUInt32LittleEndian(_prefix);
                        _attachCount = BinaryPrimitives.ReadUInt32LittleEndian(_prefix.AsSpan(4));
                        if (jsonLen > FrameLimits.MaxJsonBytes)
                        {
                            throw new FrameLimitException($"A frame's JSON is {jsonLen} bytes; at most {FrameLimits.MaxJsonBytes}.");
                        }
                        if (_attachCount > FrameLimits.MaxAttachments)
                        {
                            throw new FrameLimitException($"A frame has {_attachCount} attachments; at most {FrameLimits.MaxAttachments}.");
                        }
                        AddFrameBytes(8 + (long)jsonLen);
                        _prefixFilled = 0;
                        StartBody(jsonLen);
                        _stage = Stage.Json;
                        break;
                    case Stage.Json:
                        if (!FillBody(ref data))
                        {
                            return;
                        }
                        _json = _body;
                        _stage = Stage.AttachmentLength;
                        break;
                    case Stage.AttachmentLength:
                        if (!FillPrefix(ref data, 4))
                        {
                            return;
                        }
                        uint len = BinaryPrimitives.ReadUInt32LittleEndian(_prefix);
                        if (len > FrameLimits.MaxAttachmentBytes)
                        {
                            throw new FrameLimitException($"An attachment is {len} bytes; at most {FrameLimits.MaxAttachmentBytes}.");
                        }
                        AddFrameBytes(4 + (long)len);
                        _prefixFilled = 0;
                        StartBody(len);
                        _stage = Stage.Attachment;
                        break;
                    case Stage.Attachment:
                        if (!FillBody(ref data))
                        {
                            return;
                        }
                        _attachments.Add(_body);
                        _stage = Stage.AttachmentLength;
                        break;
                }
            }
        }
        catch (ProtocolException e)
        {
            _fault = e;
            throw;
        }
    }

    private void AddFrameBytes(long n)
    {
        _frameBytes += n;
        if (_frameBytes > FrameLimits.MaxFrameBytes)
        {
            throw new FrameLimitException($"A frame is more than {FrameLimits.MaxFrameBytes} bytes.");
        }
    }

    private bool FillPrefix(ref ReadOnlySpan<byte> data, int want)
    {
        int take = Math.Min(want - _prefixFilled, data.Length);
        data.Slice(0, take).CopyTo(_prefix.AsSpan(_prefixFilled));
        _prefixFilled += take;
        data = data.Slice(take);
        return _prefixFilled == want;
    }

    private void StartBody(uint length)
    {
        // Checked against the limits already, so it fits an int on any platform.
        _body = length == 0 ? Array.Empty<byte>() : new byte[checked((int)length)];
        _bodyFilled = 0;
    }

    private bool FillBody(ref ReadOnlySpan<byte> data)
    {
        int take = Math.Min(_body.Length - _bodyFilled, data.Length);
        data.Slice(0, take).CopyTo(_body.AsSpan(_bodyFilled));
        _bodyFilled += take;
        data = data.Slice(take);
        return _bodyFilled == _body.Length;
    }

    private void Reset()
    {
        _stage = Stage.Header;
        _prefixFilled = 0;
        _json = Array.Empty<byte>();
        _body = Array.Empty<byte>();
        _attachments = new List<ReadOnlyMemory<byte>>();
        _attachCount = 0;
        _frameBytes = 0;
    }
}

/// <summary>Reads whole frames from a stream through a <see cref="FrameDecoder"/>.</summary>
public sealed class FrameReader
{
    private readonly Stream _stream;
    private readonly FrameDecoder _decoder = new();
    private readonly Queue<RawFrame> _ready = new();
    private readonly List<RawFrame> _scratch = new();
    private readonly byte[] _buffer;

    public FrameReader(Stream stream, int bufferSize = 64 * 1024)
    {
        _stream = stream;
        _buffer = new byte[bufferSize];
    }

    /// <summary>
    /// The next frame, or null when the stream ends cleanly between frames. A stream that ends inside a
    /// frame throws <see cref="ConnectionClosedException"/>; a bad frame throws <see cref="ProtocolException"/>.
    /// </summary>
    public RawFrame? Read()
    {
        while (_ready.Count == 0)
        {
            int n = _stream.Read(_buffer, 0, _buffer.Length);
            if (n == 0)
            {
                if (_decoder.AtBoundary)
                {
                    return null;
                }
                throw new ConnectionClosedException("The connection closed inside a frame.");
            }
            _scratch.Clear();
            _decoder.Feed(_buffer.AsSpan(0, n), _scratch);
            foreach (var f in _scratch)
            {
                _ready.Enqueue(f);
            }
        }
        return _ready.Dequeue();
    }
}
