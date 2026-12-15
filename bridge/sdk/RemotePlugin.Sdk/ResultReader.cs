using System.Threading.Tasks;

namespace RemotePlugin.Sdk.Results;

/// <summary>
/// Calls whose answer is read as its record (<c>Results.g.cs</c>, one for each operation whose result
/// the schema declares as a map): <c>host.Call&lt;VendorInfo&gt;("vendor.info")</c>. A field the schema
/// does not know is left out, so a newer host's additions are harmless.
/// </summary>
public static class TypedCalls
{
    /// <summary>
    /// Calls <paramref name="op"/> and reads its answer as <typeparamref name="T"/>, its record; null when
    /// it answers nil. Throws <see cref="HostCallException"/> when the host answers an error, and
    /// <see cref="Events.EventShapeException"/> when the answer is not the shape the schema declares.
    /// </summary>
    public static T? Call<T>(this IInFrameHost host, string op, PluginValue? args = null)
        where T : class =>
        OpResult.Parse<T>(op, host.Call(op, args ?? PluginValue.EmptyMap));

    /// <summary>As the in-frame <see cref="Call{T}(IInFrameHost, string, PluginValue?)"/>, for a mirror plugin.</summary>
    public static async Task<T?> Call<T>(this IMirrorHost host, string op, PluginValue? args = null)
        where T : class =>
        OpResult.Parse<T>(op, (await host.Call(op, args ?? PluginValue.EmptyMap).ConfigureAwait(false)).Unwrap(op));
}
