using RouteDesk.Core;

namespace RouteDesk.WireSock;

public static class XrayServerSelection
{
    public static long Delay(Profile profile, IReadOnlyDictionary<Guid, XrayHandshakeResult> results) =>
        results.TryGetValue(profile.Id, out var result) &&
        result is { State: HandshakeState.Success, Milliseconds: > 0 } ? result.Milliseconds.Value : long.MaxValue;

    public static Profile? Best(IEnumerable<Profile> visible, IReadOnlyDictionary<Guid, XrayHandshakeResult> results) =>
        visible.Where(server => Delay(server, results) != long.MaxValue).MinBy(server => Delay(server, results));
}
