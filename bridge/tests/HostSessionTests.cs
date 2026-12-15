// The character the sidecar takes into the world, found in session.info's list by name: an
// administrator's characters are listed with a leading '+', which the configured name leaves out.

using RemotePlugin.Sdk;
using Xunit;

namespace RynthSidecar.Tests;

public class HostSessionTests
{
    private static PluginValue Listed(params (long Id, string Name)[] characters) =>
        PluginValue.List(characters.Select(c => PluginValue.Map(("id", c.Id), ("name", c.Name))));

    [Fact]
    public void An_administrators_character_is_found_without_its_plus()
    {
        PluginValue list = Listed((0x50000001, "+Rynthcaster"), (0x50000002, "Other"));
        Assert.Equal(0x50000001, HostSession.FindCharacter(list, "Rynthcaster"));
        Assert.Equal(0x50000001, HostSession.FindCharacter(list, "+rynthcaster"));
    }

    [Fact]
    public void A_name_the_account_does_not_hold_finds_nothing()
    {
        PluginValue list = Listed((0x50000002, "Rynthmage"));
        Assert.Null(HostSession.FindCharacter(list, "Rynthcaster"));
        Assert.Null(HostSession.FindCharacter(PluginValue.EmptyList, "Rynthcaster"));
        Assert.Null(HostSession.FindCharacter(PluginValue.Null, "Rynthcaster"));
    }
}
