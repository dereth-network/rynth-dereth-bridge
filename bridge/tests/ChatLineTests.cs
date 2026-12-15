// A plugin's chat lines (WriteToChat, patch 0025): as many as RynthCore's engine lets through off AC's thread,
// a burst of up to 12 at once and then one per 100 ms (its ChatRateLimiter), so a command's reply of several
// lines reaches chat whole. One line per 100 ms, the rule the engine replaced, cut such a reply to its first line.
// Every clock here is the fixture's (the session's NowMs).

using RynthCore.Headless.Host;
using Xunit;

namespace RynthSidecar.Tests;

public class ChatLineTests
{
    private static (Fixture Fx, HostContext Ctx) InWorld()
    {
        var fx = new Fixture().FeedAll();
        var ctx = new HostContext(fx.Fed, "rynthbot", null, null);
        fx.Requests.Requests.Clear();
        return (fx, ctx);
    }

    private static List<string> Printed(Fixture fx) =>
        fx.Requests.Requests.Where(r => r.Op == "Print").Select(r => r.Str("text")).ToList();

    private static bool Write(HostContext ctx, string line)
    {
        using (ctx.Enter())
            return ctx.ActWriteToChat(line, 5);
    }

    [Fact]
    public void A_reply_of_several_lines_at_once_reaches_chat_whole_and_in_order()
    {
        var (fx, ctx) = InWorld();
        Assert.True(Write(ctx, "Evaluating expression"));
        Assert.True(Write(ctx, "Result: 42"));
        for (int i = 0; i < 3; i++) Assert.True(Write(ctx, $"line {i}"));
        Assert.Equal(new[] { "Evaluating expression", "Result: 42", "line 0", "line 1", "line 2" }, Printed(fx));
    }

    [Fact]
    public void A_burst_past_twelve_lines_waits_for_the_rate()
    {
        var (fx, ctx) = InWorld();
        for (int i = 0; i < 12; i++) Assert.True(Write(ctx, $"line {i}"));
        Assert.False(Write(ctx, "line 12"));
        Assert.Equal(12, Printed(fx).Count);

        fx.Now += 100;
        Assert.True(Write(ctx, "after 100 ms"));
        Assert.False(Write(ctx, "a second one then"));
        Assert.Equal("after 100 ms", Printed(fx).Last());
        Assert.Equal(13, Printed(fx).Count);
    }
}
