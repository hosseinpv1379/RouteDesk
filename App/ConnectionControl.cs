using RouteDesk.WireSock;

namespace RouteDesk.App;

// Keep engine selection independent of the visible page while a tunnel is active.
internal readonly record struct ConnectionControl(bool Xray, string Action, bool Enabled)
{
    public static ConnectionControl Resolve(bool preferXray, bool xrayActive, TunnelState state,
        bool busy, bool canDisconnect, bool installed, bool ready, bool selected, bool needsApps)
    {
        if (xrayActive || state is TunnelState.Connected or TunnelState.Reconnecting or TunnelState.Connecting or TunnelState.Disconnecting)
            return new(xrayActive, "Disconnect", !busy && canDisconnect && state != TunnelState.Disconnecting);
        if (!installed && !preferXray) return new(false, "MissingEngine", !busy);
        if (state is TunnelState.Unknown or TunnelState.Error) return new(preferXray, "Check", !busy);
        if (!selected) return new(preferXray, preferXray ? "ImportXrayLinks" : "ChooseProfile", !busy);
        if (needsApps) return new(preferXray, "ChooseRoutes", !busy);
        if (!ready) return new(preferXray, "Check", !busy);
        return new(preferXray, "Connect", !busy);
    }
}
