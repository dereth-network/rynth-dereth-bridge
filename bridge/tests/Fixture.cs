// The login the tests start from (SyntheticLogin): its frames, from the connection until the character
// stands in the world with its pack, by the lifestone with the creatures around it.

using RynthCore.Headless.World;

namespace RynthSidecar.Tests;

internal sealed class Fixture
{
    public readonly List<RecordedFrame> Frames;
    public long Now;
    public readonly RequestLog Requests = new();
    public readonly FedSession Fed;

    /// <param name="chargedSpells">The description's spell book pages carry each spell's charge (SyntheticLogin.Frames).</param>
    public Fixture(bool chargedSpells = false)
    {
        Frames = SyntheticLogin.Frames(chargedSpells);
        Fed = new FedSession(() => Now, Requests);
    }

    /// <summary>Feeds every frame as a mirror host would: its received messages, the ones sent, its facts.</summary>
    public Fixture FeedAll(Action<RecordedFrame>? after = null)
    {
        foreach (RecordedFrame f in Frames) Feed(f, after);
        return this;
    }

    public void Feed(RecordedFrame f, Action<RecordedFrame>? after = null)
    {
        Now = f.T;
        foreach (byte[] m in f.Received) Fed.Received(m);
        foreach (byte[] m in f.Sent) Fed.Sent(m);
        Fed.Facts(new FrameFacts(f.T / 1000.0, f.Server, f.Selection, f.Place));
        after?.Invoke(f);
    }

    public WorldState World => Fed.World;
    public uint Me => World.Player.Id;

    public IEnumerable<WorldObject> Carried => World.Inventory();

    public WorldObject Creature => World.Objects.Values.First(o => o.IsCreature && o.Id != Me && (o.Desc.DescriptionFlags & 0x8) == 0);

    /// <summary>Something on the ground that isn't a creature or equipment (a lifestone, a door).</summary>
    public WorldObject Usable => World.Objects.Values.First(o => o.Id != Me && !o.IsCreature && o.ContainerId == 0 && o.WielderId == 0
                                                                 && o.Position != null && (o.Desc.ValidLocations ?? 0) == 0);
}
