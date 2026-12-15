using System;
using System.Globalization;
using System.IO;
using System.IO.Pipes;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;

namespace RemotePlugin.Sdk;

/// <summary>Where the host listens, and the token that proves the plugin may connect.</summary>
public sealed class ConnectionInfo
{
    /// <summary>The environment variable a host sets for a child it starts: the endpoint.</summary>
    public const string EndpointVariable = "REMOTE_PLUGIN_ENDPOINT";

    /// <summary>The environment variable a host sets for a child it starts: the token.</summary>
    public const string TokenVariable = "REMOTE_PLUGIN_TOKEN";

    /// <summary><c>tcp:127.0.0.1:&lt;port&gt;</c>, <c>unix:&lt;path&gt;</c>, <c>pipe:&lt;name&gt;</c> or <c>inherited</c>.</summary>
    public string Endpoint { get; }

    /// <summary>64 lowercase hexadecimal digits; null only for an inherited connection.</summary>
    public string? Token { get; }

    /// <summary>The host's name, from an endpoint file.</summary>
    public string? HostName { get; init; }

    /// <summary>The host's process id, from an endpoint file.</summary>
    public long? HostPid { get; init; }

    public ConnectionInfo(string endpoint, string? token)
    {
        Endpoint = endpoint ?? throw new ArgumentNullException(nameof(endpoint));
        Token = token;
    }

    /// <summary>From <see cref="EndpointVariable"/> and <see cref="TokenVariable"/>, or null when the endpoint isn't set.</summary>
    public static ConnectionInfo? FromEnvironment()
    {
        string? endpoint = Environment.GetEnvironmentVariable(EndpointVariable);
        if (string.IsNullOrEmpty(endpoint))
        {
            return null;
        }
        string? token = Environment.GetEnvironmentVariable(TokenVariable);
        return new ConnectionInfo(endpoint, string.IsNullOrEmpty(token) ? null : token);
    }

    /// <summary>
    /// From an endpoint file, the JSON object <c>{"endpoint", "token", "host", "pid"}</c> the host writes
    /// once it is listening. Where the file is depends on the host.
    /// </summary>
    public static ConnectionInfo FromFile(string path)
    {
        byte[] bytes = File.ReadAllBytes(path);
        PluginValue v;
        try
        {
            v = JsonCodec.Decode(bytes, Array.Empty<ReadOnlyMemory<byte>>());
        }
        catch (ProtocolException e)
        {
            throw new InvalidDataException($"The endpoint file {path} is not a JSON object: {e.Message}", e);
        }
        string endpoint = v.GetString("endpoint") ?? throw new InvalidDataException($"The endpoint file {path} has no \"endpoint\".");
        string token = v.GetString("token") ?? throw new InvalidDataException($"The endpoint file {path} has no \"token\".");
        return new ConnectionInfo(endpoint, token)
        {
            HostName = v.GetString("host"),
            HostPid = v.TryGet("pid", out var pid) && pid.Kind == ValueKind.Integer ? pid.AsInt64() : null,
        };
    }

    /// <summary>The environment first (a child the host started), then the endpoint file at <paramref name="endpointFile"/>.</summary>
    public static ConnectionInfo Discover(string? endpointFile)
    {
        var fromEnv = FromEnvironment();
        if (fromEnv is not null)
        {
            return fromEnv;
        }
        if (endpointFile is not null && File.Exists(endpointFile))
        {
            return FromFile(endpointFile);
        }
        throw new InvalidOperationException(
            $"No host to connect to: {EndpointVariable} is not set" + (endpointFile is null ? "." : $" and {endpointFile} does not exist."));
    }

    /// <summary>
    /// Opens the connection. TCP must be a loopback address. An inherited connection is the host's to
    /// hand over and is not opened here.
    /// </summary>
    public Stream Open(CancellationToken cancel = default)
    {
        if (Endpoint.StartsWith("tcp:", StringComparison.Ordinal))
        {
            var (address, port) = ParseTcp(Endpoint.Substring(4));
            var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            try
            {
                socket.ConnectAsync(new IPEndPoint(address, port), cancel).AsTask().GetAwaiter().GetResult();
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch
            {
                socket.Dispose();
                throw;
            }
        }
        if (Endpoint.StartsWith("unix:", StringComparison.Ordinal))
        {
            var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            try
            {
                socket.ConnectAsync(new UnixDomainSocketEndPoint(Endpoint.Substring(5)), cancel).AsTask().GetAwaiter().GetResult();
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch
            {
                socket.Dispose();
                throw;
            }
        }
        if (Endpoint.StartsWith("pipe:", StringComparison.Ordinal))
        {
            var pipe = new NamedPipeClientStream(".", Endpoint.Substring(5), PipeDirection.InOut, PipeOptions.None);
            try
            {
                pipe.ConnectAsync(cancel).GetAwaiter().GetResult();
                return pipe;
            }
            catch
            {
                pipe.Dispose();
                throw;
            }
        }
        if (Endpoint == "inherited")
        {
            throw new NotSupportedException("An inherited connection is handed over by the host; pass its stream to RemotePluginConnection.Handshake.");
        }
        throw new FormatException($"Unknown endpoint \"{Endpoint}\".");
    }

    /// <summary>Parses <c>host:port</c> (an IPv6 address in brackets), refusing anything but a loopback address.</summary>
    public static (IPAddress Address, int Port) ParseTcp(string hostPort)
    {
        int colon = hostPort.LastIndexOf(':');
        if (colon <= 0)
        {
            throw new FormatException($"\"{hostPort}\" is not address:port.");
        }
        string host = hostPort.Substring(0, colon);
        if (host.StartsWith('[') && host.EndsWith(']'))
        {
            host = host.Substring(1, host.Length - 2);
        }
        if (!IPAddress.TryParse(host, out var address))
        {
            throw new FormatException($"\"{host}\" is not an IP address.");
        }
        if (!IPAddress.IsLoopback(address))
        {
            throw new FormatException($"{address} is not a loopback address; a plugin connects to its own machine only.");
        }
        if (!int.TryParse(hostPort.AsSpan(colon + 1), NumberStyles.None, CultureInfo.InvariantCulture, out int port) || port < 1 || port > 65535)
        {
            throw new FormatException($"\"{hostPort.Substring(colon + 1)}\" is not a port.");
        }
        return (address, port);
    }

    public override string ToString() => new StringBuilder(Endpoint).Append(Token is null ? " (no token)" : " (token)").ToString();
}
