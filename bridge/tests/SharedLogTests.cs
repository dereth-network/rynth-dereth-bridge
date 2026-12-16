// A player's second client starts a second bridge with the same data folder: both append to its logs.
// The first bridge's open log must not keep the second from opening it (a locked log ended the second
// at once, before it could say why).

using Xunit;

namespace RynthSidecar.Tests;

public class SharedLogTests
{
    [Fact]
    public void A_second_bridge_appends_to_a_log_the_first_holds_open()
    {
        string dir = Path.Combine(Path.GetTempPath(), "rynth-shared-log-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, "bridge.log");
        try
        {
            using (TextWriter first = SharedLog.Open(path))
            {
                first.WriteLine("first");
                using TextWriter second = SharedLog.Open(path);
                second.WriteLine("second");
                first.WriteLine("first again");
            }
            string[] lines;
            using (var read = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            using (var text = new StreamReader(read))
                lines = text.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.TrimEnd('\r')).ToArray();
            Assert.Equal(new[] { "first", "second", "first again" }, lines);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void A_log_line_names_the_process_that_wrote_it()
    {
        Assert.Contains($"[{Environment.ProcessId}] said", SharedLog.Line("said"));
    }
}
