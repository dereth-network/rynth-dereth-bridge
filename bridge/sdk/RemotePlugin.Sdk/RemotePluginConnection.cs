using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;

namespace RemotePlugin.Sdk;

/// <summary>
/// One plugin's connection to its host: the hello and welcome, then a run in one of the two modes.
/// An in-frame run reads on the calling thread, which runs the plugin's entries too. A mirror run
/// reads on a thread of its own and runs the plugin's callbacks on the calling thread.
/// </summary>
public sealed class RemotePluginConnection : IDisposable
{
    private readonly Stream _stream;
    private readonly FrameReader _reader;
    private readonly object _writeLock = new();
    private readonly object _stateLock = new();
    private SessionEnd? _end;
    private long _nextId;
    private bool _running;

    // In-frame.
    private readonly Queue<PluginValue> _queuedEntries = new();
    private int _loopThread;

    // Mirror.
    private readonly Dictionary<long, TaskCompletionSource<CallResult>> _pending = new();
    private MirrorInbox? _inbox;

    public Welcome Welcome { get; }

    /// <summary>The options the hello was sent with.</summary>
    public HelloOptions Hello { get; }

    /// <summary>Receives what a plugin callback threw where there is no entry to fail (mirror frames), and what a hook threw. Never throws back.</summary>
    public Action<Exception>? CallbackError { get; set; }

    /// <summary>Receives each message of an extension namespace the host listed in its welcome. Others are ignored.</summary>
    public Action<PluginValue>? ExtensionMessage { get; set; }

    /// <summary>Why the connection ended, once it has.</summary>
    public SessionEnd? End
    {
        get
        {
            lock (_stateLock)
            {
                return _end;
            }
        }
    }

    private RemotePluginConnection(Stream stream, FrameReader reader, HelloOptions hello, Welcome welcome)
    {
        _stream = stream;
        _reader = reader;
        Hello = hello;
        Welcome = welcome;
    }

    /// <summary>Opens <paramref name="info"/>'s endpoint and says hello.</summary>
    public static RemotePluginConnection Connect(ConnectionInfo info, HelloOptions hello, CancellationToken cancel = default)
    {
        if (info.Token is null && info.Endpoint != "inherited")
        {
            throw new ArgumentException("Every connection but an inherited one proves the host's token.", nameof(info));
        }
        var stream = info.Open(cancel);
        return Handshake(stream, info.Token, hello, cancel);
    }

    /// <summary>
    /// Says hello over a stream already open (an inherited connection, or a test's) and reads the
    /// welcome. Throws <see cref="RefusedException"/> when the host refuses, and
    /// <see cref="ConnectionClosedException"/> when it closes without a word (a wrong token).
    /// The stream is the connection's from here, and disposed on failure.
    /// </summary>
    public static RemotePluginConnection Handshake(Stream stream, string? token, HelloOptions hello, CancellationToken cancel = default)
    {
        if (hello.Manifest.Kind != ValueKind.Map || hello.Manifest.GetString("id") is null)
        {
            stream.Dispose();
            throw new ArgumentException("The hello's manifest is an object with an \"id\".", nameof(hello));
        }
        using var registration = cancel.Register(() => stream.Dispose());
        try
        {
            var bytes = JsonCodec.Encode(Messages.MakeHello(hello, token)).ToBytes();
            stream.Write(bytes, 0, bytes.Length);
            stream.Flush();
            var reader = new FrameReader(stream);
            var frame = reader.Read() ?? throw new ConnectionClosedException("The host closed the connection without answering the hello.");
            var message = JsonCodec.Decode(frame.Json.Span, frame.Attachments);
            string type = Messages.TypeOf(message);
            if (type == Messages.Refused)
            {
                throw new RefusedException(message.GetString("reason") ?? "");
            }
            if (type != Messages.Welcome)
            {
                throw new ProtocolException($"The host answered the hello with \"{type}\".");
            }
            return new RemotePluginConnection(stream, reader, hello, Welcome.Parse(message));
        }
        catch (Exception e)
        {
            stream.Dispose();
            if (cancel.IsCancellationRequested)
            {
                throw new OperationCanceledException("The hello was cancelled.", e, cancel);
            }
            if (e is IOException or ObjectDisposedException or SocketException)
            {
                throw new ConnectionClosedException("The connection failed during the hello: " + e.Message, e);
            }
            throw;
        }
    }

    public void Dispose()
    {
        MirrorInbox? inbox;
        lock (_stateLock)
        {
            inbox = _inbox;
        }
        Abandon(inbox, new SessionEnd(SessionEndKind.Closed, "disposed"));
    }

    // ---- The read side, shared by both modes ----

    /// <summary>The next message, extensions delivered on this thread; null once the run has ended (and <see cref="End"/> says why).</summary>
    private PluginValue? ReadMessage(CancellationToken cancel)
    {
        while (true)
        {
            var message = ReadAny(cancel, out _);
            if (message is null)
            {
                return null;
            }
            string type = Messages.TypeOf(message);
            if (Messages.IsExtension(type))
            {
                DeliverExtension(type, message);
                continue;
            }
            return message;
        }
    }

    /// <summary>The next message, extensions included, with its length on the wire; null once the run has ended.</summary>
    private PluginValue? ReadAny(CancellationToken cancel, out long wireLength)
    {
        wireLength = 0;
        if (End is not null)
        {
            return null;
        }
        try
        {
            var frame = _reader.Read();
            if (frame is null)
            {
                Finish(new SessionEnd(SessionEndKind.Closed, "the host closed the connection"));
                return null;
            }
            wireLength = frame.WireLength;
            var message = JsonCodec.Decode(frame.Json.Span, frame.Attachments);
            // A message with no type breaks the protocol here, inside the catch.
            Messages.TypeOf(message);
            return message;
        }
        catch (ProtocolException e)
        {
            Finish(new SessionEnd(SessionEndKind.ProtocolError, e.Message, e));
            return null;
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException or SocketException or ConnectionClosedException)
        {
            Finish(cancel.IsCancellationRequested
                ? new SessionEnd(SessionEndKind.Cancelled, "cancelled")
                : new SessionEnd(SessionEndKind.Closed, e.Message, e));
            return null;
        }
    }

    /// <summary>Whether the welcome lists the extension namespace of <paramref name="type"/>.</summary>
    private bool WantsExtension(string type)
    {
        int dot = type.IndexOf('.');
        return Welcome.SpeaksExtension(dot < 0 ? type : type.Substring(0, dot));
    }

    private void DeliverExtension(string type, PluginValue message)
    {
        if (!WantsExtension(type) || ExtensionMessage is null)
        {
            return;
        }
        try
        {
            ExtensionMessage(message);
        }
        catch (Exception e)
        {
            ReportCallbackError(e);
        }
    }

    private void ProtocolError(string text)
    {
        Finish(new SessionEnd(SessionEndKind.ProtocolError, text, new ProtocolException(text)));
    }

    private void Finish(SessionEnd end)
    {
        List<TaskCompletionSource<CallResult>> orphans;
        lock (_stateLock)
        {
            if (_end is not null)
            {
                return;
            }
            _end = end;
            orphans = new List<TaskCompletionSource<CallResult>>(_pending.Values);
            _pending.Clear();
        }
        try
        {
            _stream.Dispose();
        }
        catch (Exception)
        {
            // Closing is best effort; the end is already recorded.
        }
        foreach (var tcs in orphans)
        {
            tcs.TrySetException(new ConnectionClosedException("The connection ended before the result: " + end.Reason, end.Error));
        }
    }

    private void ReportCallbackError(Exception e)
    {
        try
        {
            CallbackError?.Invoke(e);
        }
        catch (Exception)
        {
            // A failing error hook must not take the run down.
        }
    }

    // ---- The write side ----

    /// <summary>Encodes before taking the lock, so a value past a limit throws without touching the connection.</summary>
    private void Send(PluginValue message) => SendBytes(JsonCodec.Encode(message).ToBytes());

    private void SendBytes(byte[] bytes)
    {
        lock (_writeLock)
        {
            if (End is SessionEnd end)
            {
                throw new ConnectionClosedException("The connection has ended: " + end.Reason, end.Error);
            }
            try
            {
                _stream.Write(bytes, 0, bytes.Length);
                _stream.Flush();
            }
            catch (Exception e) when (e is IOException or ObjectDisposedException or SocketException)
            {
                Finish(new SessionEnd(SessionEndKind.Closed, e.Message, e));
                throw new ConnectionClosedException("The connection closed while sending: " + e.Message, e);
            }
        }
    }

    private void BeginRun(PluginMode mode)
    {
        lock (_stateLock)
        {
            if (_running)
            {
                throw new InvalidOperationException("A connection runs once.");
            }
            _running = true;
        }
        if (Welcome.Mode != mode)
        {
            throw new InvalidOperationException($"The host welcomed the plugin in {Welcome.Mode} mode.");
        }
    }

    // ---- In-frame ----

    /// <summary>
    /// Runs an in-frame plugin until the host says <c>bye</c> or the connection ends. Blocks the calling
    /// thread, which runs every entry. Cancelling closes the connection.
    /// </summary>
    public SessionEnd RunInFrame(IInFramePlugin plugin, CancellationToken cancel = default)
    {
        BeginRun(PluginMode.InFrame);
        _loopThread = Environment.CurrentManagedThreadId;
        using var registration = cancel.Register(() => Finish(new SessionEnd(SessionEndKind.Cancelled, "cancelled")));
        while (true)
        {
            var message = _queuedEntries.Count > 0 ? _queuedEntries.Dequeue() : ReadMessage(cancel);
            if (message is null)
            {
                return End!;
            }
            string type = Messages.TypeOf(message);
            switch (type)
            {
                case Messages.Init:
                case Messages.Deliver:
                    if (!RunEntry(plugin, message, type == Messages.Init))
                    {
                        return End!;
                    }
                    break;
                case Messages.Over:
                    // An entry that already finished; its done crossed the host's over.
                    break;
                case Messages.Bye:
                    Finish(new SessionEnd(SessionEndKind.Bye, message.GetString("reason") ?? ""));
                    return End!;
                default:
                    ProtocolError($"\"{type}\" outside an entry in in-frame mode.");
                    return End!;
            }
        }
    }

    /// <summary>Runs one entry and sends its <c>done</c>. False once the connection has ended.</summary>
    private bool RunEntry(IInFramePlugin plugin, PluginValue message, bool isInit)
    {
        long entry;
        string name = "";
        try
        {
            entry = Messages.RequireInt(message, "entry");
            if (!isInit)
            {
                name = Messages.RequireString(message, "event");
            }
        }
        catch (ProtocolException e)
        {
            ProtocolError(e.Message);
            return false;
        }
        var host = new InFrameHost(this, entry);
        PluginValue done;
        try
        {
            if (isInit)
            {
                plugin.Init(host);
                done = Messages.MakeDoneValue(entry, PluginValue.Null);
            }
            else
            {
                done = Messages.MakeDoneValue(entry, plugin.Deliver(host, name, message["data"]) ?? PluginValue.Null);
            }
        }
        catch (Exception e)
        {
            done = Messages.MakeDoneError(entry, e is HostCallException h ? h.Text : e.Message);
        }
        finally
        {
            host.Close();
        }
        if (End is not null)
        {
            return false;
        }
        try
        {
            Send(done);
        }
        catch (FrameLimitException e)
        {
            TrySend(Messages.MakeDoneError(entry, "the entry's value is too large to send: " + e.Message));
        }
        catch (ArgumentException e)
        {
            TrySend(Messages.MakeDoneError(entry, "the entry's value can't be sent: " + e.Message));
        }
        catch (ConnectionClosedException)
        {
            return false;
        }
        return End is null;
    }

    private void TrySend(PluginValue message)
    {
        try
        {
            Send(message);
        }
        catch (ConnectionClosedException)
        {
            // The end is recorded; the run loop sees it.
        }
    }

    private CallResult CallInFrame(InFrameHost host, string op, PluginValue args)
    {
        if (Environment.CurrentManagedThreadId != _loopThread)
        {
            throw new InvalidOperationException("An in-frame call is made on the entry's own thread.");
        }
        if (host.Closed)
        {
            throw new InvalidOperationException("An in-frame call is made inside its entry, before the entry returns.");
        }
        if (host.IsOver)
        {
            return CallResult.Error(Messages.ErrLate, "the entry is over its budget");
        }
        if (End is SessionEnd ended)
        {
            throw new ConnectionClosedException("The connection has ended: " + ended.Reason, ended.Error);
        }
        long id = Interlocked.Increment(ref _nextId);
        Send(Messages.MakeCall(id, host.Entry, op, args));
        while (true)
        {
            var message = ReadMessage(CancellationToken.None);
            if (message is null)
            {
                var end = End!;
                throw new ConnectionClosedException("The connection ended during a call: " + end.Reason, end.Error);
            }
            string type = Messages.TypeOf(message);
            switch (type)
            {
                case Messages.Result:
                    long resultId;
                    CallResult result;
                    try
                    {
                        resultId = Messages.RequireInt(message, "id");
                        result = CallResult.FromMessage(message);
                    }
                    catch (ProtocolException e)
                    {
                        ProtocolError(e.Message);
                        continue;
                    }
                    if (resultId != id)
                    {
                        ProtocolError($"A result for call {resultId} while call {id} waits.");
                        continue;
                    }
                    if (!result.IsOk && result.ErrorKind == Messages.ErrLate)
                    {
                        host.MarkOver();
                    }
                    return result;
                case Messages.Over:
                    if (message.TryGet("entry", out var e2) && e2.Kind == ValueKind.Integer && e2.AsInt64() == host.Entry)
                    {
                        host.MarkOver();
                    }
                    continue;
                case Messages.Init:
                case Messages.Deliver:
                    // The host has moved on past this entry; run the next once this one returns.
                    _queuedEntries.Enqueue(message);
                    continue;
                case Messages.Bye:
                    Finish(new SessionEnd(SessionEndKind.Bye, message.GetString("reason") ?? ""));
                    continue;
                default:
                    ProtocolError($"\"{type}\" while a call waits for its result.");
                    continue;
            }
        }
    }

    private sealed class InFrameHost : IInFrameHost
    {
        private readonly RemotePluginConnection _connection;
        private volatile bool _over;
        private volatile bool _closed;

        public InFrameHost(RemotePluginConnection connection, long entry)
        {
            _connection = connection;
            Entry = entry;
        }

        public Welcome Welcome => _connection.Welcome;
        public long Entry { get; }
        public bool IsOver => _over;
        public bool Closed => _closed;

        public void MarkOver() => _over = true;
        public void Close() => _closed = true;

        public CallResult TryCall(string op, PluginValue args) => _connection.CallInFrame(this, op, args ?? PluginValue.Null);

        public PluginValue Call(string op, PluginValue args) => TryCall(op, args).Unwrap(op);
    }

    // ---- Mirror ----

    /// <summary>
    /// Runs a mirror plugin until the host says <c>bye</c> or the connection ends, with the default
    /// <see cref="MirrorOptions"/>. See <see cref="RunMirror(IMirrorPlugin, MirrorOptions, CancellationToken)"/>.
    /// </summary>
    public SessionEnd RunMirror(IMirrorPlugin plugin, CancellationToken cancel = default) => RunMirror(plugin, new MirrorOptions(), cancel);

    /// <summary>
    /// Runs a mirror plugin until the host says <c>bye</c> or the connection ends. Blocks the calling
    /// thread, which runs <see cref="IMirrorPlugin.Start"/> and every <see cref="IMirrorPlugin.OnFrame"/>.
    /// A thread of the SDK's own reads the connection all the while: it completes each call's task as
    /// its result arrives, and queues the frames for the calling thread, so a slow <c>OnFrame</c> never
    /// stops the reading. Calls may be made from any thread. Cancelling closes the connection.
    /// </summary>
    public SessionEnd RunMirror(IMirrorPlugin plugin, MirrorOptions options, CancellationToken cancel = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (options.MaxQueuedBytes <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "MaxQueuedBytes is more than zero.");
        }
        BeginRun(PluginMode.Mirror);
        bool lockstep = Welcome.Raw.ContainsKey("pace") ? Welcome.Pace == Pace.Lockstep : Hello.Pace == Pace.Lockstep;
        var inbox = new MirrorInbox(options.MaxQueuedBytes);
        using var registration = cancel.Register(() => Abandon(inbox, new SessionEnd(SessionEndKind.Cancelled, "cancelled")));
        lock (_stateLock)
        {
            _inbox = inbox;
        }
        if (End is SessionEnd early)
        {
            // Disposed or cancelled before the run began.
            inbox.Abandon();
            return early;
        }
        var reader = new Thread(() => ReadMirror(inbox, cancel))
        {
            IsBackground = true,
            Name = "RemotePlugin mirror reader",
        };
        reader.Start();
        var host = new MirrorHost(this);
        try
        {
            plugin.Start(host);
        }
        catch (Exception e)
        {
            ReportCallbackError(e);
        }
        while (inbox.Take(options.MergeFrames) is MirrorItem item)
        {
            if (item.Frame is not MirrorFrame frame)
            {
                DeliverExtension(Messages.TypeOf(item.Extension), item.Extension);
                continue;
            }
            try
            {
                plugin.OnFrame(host, frame);
            }
            catch (Exception e)
            {
                ReportCallbackError(e);
            }
            if (lockstep)
            {
                TrySend(Messages.MakeFrameDone(frame.N));
            }
        }
        // The reader has stopped, or stops now that the connection is closed.
        reader.Join();
        return End!;
    }

    /// <summary>
    /// The reader thread: reads every message, completes results, and queues frames and extension
    /// messages for the run. It never writes and never runs the plugin's code, so neither a blocked
    /// send nor a slow callback stops it.
    /// <para>
    /// A host frame too large for one message comes as several consecutive <c>frame</c>s, each but the
    /// last marked <c>more</c>. They are joined here, before anything is queued, so the run never sees a
    /// piece alone and a merge never splits a host frame: the messages and events in order, the last
    /// piece's <c>n</c> and facts (a later host frame the host merged into the last piece included).
    /// The host sends nothing between pieces; a <c>result</c> there is still taken as it comes (the host
    /// never moves an answer among its frames), and so is an extension message, which then reaches the
    /// run ahead of the host frame it came inside. Anything else there breaks the protocol. The
    /// connection ending there is an ordinary close (a host that drops the plugin, or exits, can cut it
    /// anywhere): the pieces read so far are discarded, and the frames before them still reach the run.
    /// </para>
    /// </summary>
    private void ReadMirror(MirrorInbox inbox, CancellationToken cancel)
    {
        // The pieces of a host frame read so far, and their bytes on the wire; null between host frames.
        List<MirrorFrame>? pieces = null;
        long piecesLength = 0;
        try
        {
            while (ReadAny(cancel, out long length) is PluginValue message)
            {
                string type = Messages.TypeOf(message);
                if (Messages.IsExtension(type))
                {
                    if (WantsExtension(type) && !Queue(inbox, new MirrorItem(null, message, length)))
                    {
                        return;
                    }
                    continue;
                }
                switch (type)
                {
                    case Messages.Frame:
                        MirrorFrame frame;
                        bool more;
                        try
                        {
                            frame = MirrorFrame.Parse(message, out more);
                        }
                        catch (ProtocolException e)
                        {
                            ProtocolError(e.Message);
                            return;
                        }
                        if (more || pieces is not null)
                        {
                            pieces ??= new List<MirrorFrame>();
                            pieces.Add(frame);
                            piecesLength += length;
                            if (more)
                            {
                                // Held here, not yet queued: bounded alone, as it is once queued.
                                if (piecesLength > inbox.MaxBytes)
                                {
                                    Backlog(inbox);
                                    return;
                                }
                                break;
                            }
                            frame = MirrorFrame.Merge(pieces);
                            length = piecesLength;
                            pieces = null;
                            piecesLength = 0;
                        }
                        if (!Queue(inbox, new MirrorItem(frame, PluginValue.Null, length)))
                        {
                            return;
                        }
                        break;
                    case Messages.Result:
                        if (!CompleteResult(message))
                        {
                            return;
                        }
                        break;
                    case Messages.Bye when pieces is null:
                        Finish(new SessionEnd(SessionEndKind.Bye, message.GetString("reason") ?? ""));
                        return;
                    default:
                        ProtocolError(pieces is null ? $"\"{type}\" in mirror mode." : $"\"{type}\" inside a host frame sent in pieces.");
                        return;
                }
            }
        }
        finally
        {
            inbox.ReaderDone();
        }
    }

    /// <summary>Queues an item for the run; past the bound, ends the run instead. False once it has ended.</summary>
    private bool Queue(MirrorInbox inbox, MirrorItem item)
    {
        if (inbox.Add(item))
        {
            return true;
        }
        Backlog(inbox);
        return false;
    }

    private void Backlog(MirrorInbox inbox) => Abandon(inbox, new SessionEnd(SessionEndKind.Backlog,
        $"the plugin fell behind its frames: more than {inbox.MaxBytes} bytes of them waited for OnFrame"));

    /// <summary>Completes the call a result answers. False when the result breaks the protocol (the run has ended).</summary>
    private bool CompleteResult(PluginValue message)
    {
        long id;
        CallResult result;
        try
        {
            id = Messages.RequireInt(message, "id");
            result = CallResult.FromMessage(message);
        }
        catch (ProtocolException e)
        {
            ProtocolError(e.Message);
            return false;
        }
        TaskCompletionSource<CallResult>? tcs;
        lock (_stateLock)
        {
            if (_pending.Remove(id, out tcs) == false)
            {
                tcs = null;
            }
        }
        if (tcs is null)
        {
            ProtocolError($"A result for call {id}, which nothing waits for.");
            return false;
        }
        // Its continuations run elsewhere (RunContinuationsAsynchronously), never on the reader.
        tcs.TrySetResult(result);
        return true;
    }

    /// <summary>
    /// Ends the run from the plugin's side (cancelled, disposed, or fallen behind): frames still queued
    /// are dropped, where an end from the host's side lets the run deliver those that came before it.
    /// </summary>
    private void Abandon(MirrorInbox? inbox, SessionEnd end)
    {
        inbox?.Abandon();
        Finish(end);
    }

    /// <summary>A queued frame (<see cref="Frame"/> set) or extension message, with its length on the wire.</summary>
    private sealed record MirrorItem(MirrorFrame? Frame, PluginValue Extension, long Length);

    /// <summary>The frames and extension messages the reader has read and the run hasn't yet taken, bounded in bytes.</summary>
    private sealed class MirrorInbox
    {
        private readonly Queue<MirrorItem> _items = new();
        private long _bytes;
        private bool _readerDone;
        private bool _abandoned;

        public MirrorInbox(long maxBytes) => MaxBytes = maxBytes;

        public long MaxBytes { get; }

        /// <summary>False when the item would take the queue past its bound; nothing is queued then.</summary>
        public bool Add(MirrorItem item)
        {
            lock (_items)
            {
                if (_abandoned)
                {
                    return true;
                }
                if (_bytes + item.Length > MaxBytes)
                {
                    return false;
                }
                _items.Enqueue(item);
                _bytes += item.Length;
                Monitor.PulseAll(_items);
                return true;
            }
        }

        public void ReaderDone()
        {
            lock (_items)
            {
                _readerDone = true;
                Monitor.PulseAll(_items);
            }
        }

        public void Abandon()
        {
            lock (_items)
            {
                _abandoned = true;
                _items.Clear();
                _bytes = 0;
                Monitor.PulseAll(_items);
            }
        }

        /// <summary>
        /// The next item, waiting for one; null once the reader has stopped and the queue is empty, or
        /// the run is abandoned. With <paramref name="merge"/>, a frame takes the frames queued right
        /// behind it into one.
        /// </summary>
        public MirrorItem? Take(bool merge)
        {
            lock (_items)
            {
                while (_items.Count == 0 && !_readerDone && !_abandoned)
                {
                    Monitor.Wait(_items);
                }
                if (_abandoned || _items.Count == 0)
                {
                    return null;
                }
                var first = _items.Dequeue();
                _bytes -= first.Length;
                if (!merge || first.Frame is null || _items.Count == 0 || _items.Peek().Frame is null)
                {
                    return first;
                }
                var frames = new List<MirrorFrame> { first.Frame };
                long length = first.Length;
                while (_items.Count > 0 && _items.Peek().Frame is MirrorFrame next)
                {
                    length += _items.Dequeue().Length;
                    frames.Add(next);
                }
                _bytes -= length - first.Length;
                return new MirrorItem(MirrorFrame.Merge(frames), PluginValue.Null, length);
            }
        }
    }

    private Task<CallResult> CallMirror(string op, PluginValue args)
    {
        var tcs = new TaskCompletionSource<CallResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        long id = Interlocked.Increment(ref _nextId);
        byte[] bytes;
        try
        {
            // Encoded first: a value past a limit fails this call alone.
            bytes = JsonCodec.Encode(Messages.MakeCall(id, null, op, args)).ToBytes();
        }
        catch (Exception e)
        {
            tcs.SetException(e);
            return tcs.Task;
        }
        lock (_stateLock)
        {
            if (_end is SessionEnd end)
            {
                tcs.SetException(new ConnectionClosedException("The connection has ended: " + end.Reason, end.Error));
                return tcs.Task;
            }
            _pending[id] = tcs;
        }
        try
        {
            SendBytes(bytes);
        }
        catch (Exception e)
        {
            lock (_stateLock)
            {
                _pending.Remove(id);
            }
            tcs.TrySetException(e);
        }
        return tcs.Task;
    }

    private sealed class MirrorHost : IMirrorHost
    {
        private readonly RemotePluginConnection _connection;

        public MirrorHost(RemotePluginConnection connection) => _connection = connection;

        public Welcome Welcome => _connection.Welcome;

        public Task<CallResult> Call(string op, PluginValue args) => _connection.CallMirror(op, args ?? PluginValue.Null);
    }
}
