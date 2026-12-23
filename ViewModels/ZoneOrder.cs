using Zonix.Audio;

namespace Zonix.ViewModels;

/// <summary>The order you gave the zones, as a list of device IDs. It also remembers devices that are away or hidden.</summary>
internal static class ZoneOrder
{
    /// <summary>Zones you never moved go last, in their normal order.</summary>
    public static List<ZoneSnapshot> Sort(IEnumerable<ZoneSnapshot> zones, List<string> order) =>
        zones.OrderBy(zone => order.IndexOf(zone.DeviceId) is >= 0 and var place ? place : int.MaxValue).ToList();

    /// <summary>Puts a zone in the place of another, and moves the ones between them over.</summary>
    /// <param name="shown">The device IDs on screen, from left to right.</param>
    public static List<string> Move(List<string> order, IEnumerable<string> shown, string moved, string target)
    {
        List<string> result = [.. order.Union(shown)];
        var from = result.IndexOf(moved);
        var to = result.IndexOf(target);
        if (from < 0 || to < 0)
            return order;

        result.RemoveAt(from);
        result.Insert(to, moved);
        return result;
    }
}
