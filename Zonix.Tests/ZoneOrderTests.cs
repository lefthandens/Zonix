using Zonix.Audio;
using Zonix.ViewModels;

namespace Zonix.Tests;

public sealed class ZoneOrderTests
{
    private static string Sort(string zones, params string[] order) => string.Concat(
        ZoneOrder.Sort(zones.Select(id => new ZoneSnapshot($"{id}", "Name", "Hardware", false, [])), [.. order]).Select(zone => zone.DeviceId));

    private static string Move(string order, string shown, string moved, string target) => string.Concat(
        ZoneOrder.Move([.. order.Select(id => $"{id}")], shown.Select(id => $"{id}"), moved, target));

    [Fact]
    public void Zones_keep_their_normal_order_until_you_move_one() => Assert.Equal("abc", Sort("abc"));

    [Fact]
    public void New_devices_go_last() => Assert.Equal("cabd", Sort("abcd", "c", "gone", "a"));

    [Theory]
    [InlineData("a", "c", "bca")]
    [InlineData("a", "b", "bac")]
    [InlineData("c", "a", "cab")]
    [InlineData("c", "b", "acb")]
    public void A_zone_takes_the_place_of_another(string moved, string target, string expected) =>
        Assert.Equal(expected, Move("", "abc", moved, target));

    [Fact]
    public void A_device_that_is_away_keeps_its_place()
    {
        Assert.Equal("caxb", Move("axbc", "abc", "c", "a"));
        Assert.Equal("cab", Sort("abc", "c", "a", "x", "b"));
    }
}