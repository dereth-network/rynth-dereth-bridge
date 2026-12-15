// ============================================================================
//  rynth-sidecar - ClockPage.cs
//  acclient's game clock (0x008379A8) in this process: RynthAi's meta expressions (getgamehour[] and
//  the rest) and RynthDefective's day/night timer read it without probing once the player is in the
//  world, as a double, the game's time in seconds. The headless host commits a zeroed page there
//  for them (AcclientShims) only if the page is free; in a 32-bit process the page may already
//  belong to something else, so the bridge's launcher holds it before the sidecar starts.
//  SetGameTime writes the game's time into it: the sidecar's host does each tick (HostRig.Tick),
//  from the server's time as the client keeps it, as acclient keeps its own clock.
// ============================================================================

using System.Runtime.InteropServices;

namespace RynthSidecar;

internal static class ClockPage
{
    public const long Address = 0x008379A8;

    // MEMORY_BASIC_INFORMATION: a 64-bit process's has a partition id and padding after AllocationProtect, a
    // 32-bit process's has neither; read as raw bytes and taken apart by the process's pointer size.
    private struct MemoryBasicInformation
    {
        public long BaseAddress, AllocationBase, RegionSize;
        public uint State, Protect, Type;
    }

    private static MemoryBasicInformation Parse(byte[] b)
    {
        if (IntPtr.Size == 8)
            return new MemoryBasicInformation
            {
                BaseAddress = BitConverter.ToInt64(b, 0), AllocationBase = BitConverter.ToInt64(b, 8), RegionSize = BitConverter.ToInt64(b, 24),
                State = BitConverter.ToUInt32(b, 32), Protect = BitConverter.ToUInt32(b, 36), Type = BitConverter.ToUInt32(b, 40),
            };
        return new MemoryBasicInformation
        {
            BaseAddress = BitConverter.ToUInt32(b, 0), AllocationBase = BitConverter.ToUInt32(b, 4), RegionSize = BitConverter.ToUInt32(b, 12),
            State = BitConverter.ToUInt32(b, 16), Protect = BitConverter.ToUInt32(b, 20), Type = BitConverter.ToUInt32(b, 24),
        };
    }

    [DllImport("kernel32.dll")]
    private static extern UIntPtr VirtualQuery(IntPtr address, byte[] info, UIntPtr length);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern uint GetModuleFileName(IntPtr module, System.Text.StringBuilder name, uint size);

    [DllImport("kernel32.dll")]
    private static extern IntPtr VirtualAlloc(IntPtr address, UIntPtr size, uint type, uint protect);

    /// <summary>`rynth-sidecar clock`: the page as this process found it, then after the host's own try (as its shim does).</summary>
    public static int Report()
    {
        Console.WriteLine($"{(Environment.Is64BitProcess ? 64 : 32)}-bit, before: {Describe()}");
        IntPtr got = VirtualAlloc((IntPtr)0x00837000, (UIntPtr)0x1000, 0x3000, 0x04);
        Console.WriteLine($"the host's try: {(got != IntPtr.Zero ? "committed" : "refused")}; after: {Describe()}");
        return 0;
    }

    /// <summary>Holds the clock's page when it is free, as the headless host's shim does: a zeroed private page.</summary>
    public static void Hold()
    {
        if (OperatingSystem.IsWindows()) VirtualAlloc((IntPtr)0x00837000, (UIntPtr)0x1000, 0x3000, 0x04);
    }

    private static bool _writable;

    /// <summary>Whether the clock's page is one this process may write: committed, private and read-write, as
    /// the launcher, the host's shim or <see cref="Hold"/> leaves it; never a module's or a mapped file's.</summary>
    public static bool Writable()
    {
        if (!OperatingSystem.IsWindows()) return false;
        var raw = new byte[48];
        if (VirtualQuery((IntPtr)Address, raw, (UIntPtr)(IntPtr.Size == 8 ? 48 : 28)) == UIntPtr.Zero) return false;
        var m = Parse(raw);
        return m.State == 0x1000 && m.Type == 0x20000 && m.Protect == 0x04;
    }

    /// <summary>
    /// Sets the game's clock to <paramref name="seconds"/>, the game's time, where Rynth's plugins read it. False,
    /// and nothing written, for a time not yet known (0) or a page this process may not write.
    /// </summary>
    public static bool SetGameTime(double seconds)
    {
        if (!double.IsFinite(seconds) || seconds <= 0) return false;
        if (!_writable && !(_writable = Writable())) return false;
        Marshal.WriteInt64((IntPtr)Address, BitConverter.DoubleToInt64Bits(seconds));
        return true;
    }

    /// <summary>The game's clock as Rynth's plugins read it now; 0 when the page can't be read.</summary>
    public static double GameTime() =>
        Writable() ? BitConverter.Int64BitsToDouble(Marshal.ReadInt64((IntPtr)Address)) : 0;

    /// <summary>The page's state, protection and owner, one line.</summary>
    public static string Describe()
    {
        if (!OperatingSystem.IsWindows()) return "clock page: not Windows";
        var raw = new byte[48];
        if (VirtualQuery((IntPtr)Address, raw, (UIntPtr)(IntPtr.Size == 8 ? 48 : 28)) == UIntPtr.Zero)
            return "clock page 0x00837000: VirtualQuery failed";
        var m = Parse(raw);
        string state = m.State switch { 0x1000 => "committed", 0x2000 => "reserved", 0x10000 => "free", _ => $"state 0x{m.State:X}" };
        string type = m.Type switch { 0x1000000 => "image", 0x40000 => "mapped", 0x20000 => "private", 0 => "-", _ => $"type 0x{m.Type:X}" };
        string owner = "";
        if (m.Type == 0x1000000)
        {
            var sb = new System.Text.StringBuilder(260);
            if (GetModuleFileName((IntPtr)m.AllocationBase, sb, 260) > 0) owner = " of " + Path.GetFileName(sb.ToString());
        }
        bool ours = m.State == 0x1000 && m.Type == 0x20000 && (m.AllocationBase & ~0xFFFFL) == 0x00830000 && m.BaseAddress == 0x00837000;
        return $"clock page 0x00837000: {state} {type}{owner}, protect 0x{m.Protect:X}, allocation 0x{m.AllocationBase:X8}"
            + $" region 0x{m.BaseAddress:X8}+0x{m.RegionSize:X}{(ours ? " (a zeroed page held for the clock)" : "")}";
    }
}
