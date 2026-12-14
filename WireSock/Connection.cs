namespace RouteDesk.WireSock;

public enum TunnelConnectionPhase
{
    Unknown,
    Disconnected,
    Connecting,
    Connected,
    Reconnecting,
    Disconnecting,
    Error
}

/// <summary>Connection operations exposed by a tunnel engine adapter.</summary>
public interface ITunnelAdapter
{
    Task<TunnelStatus> Status();
    Task Connect(string name, bool networkLock, bool virtualAdapter, string? fallbackConfigPath = null);
    Task Disconnect();
}

/// <summary>Tracks a tunnel only as connected after the adapter confirms its status.</summary>
public sealed class TunnelConnectionStateMachine
{
    public TunnelConnectionPhase Phase { get; private set; } = TunnelConnectionPhase.Unknown;
    public event Action<TunnelConnectionPhase>? Changed;

    public void Observe(TunnelStatus status)
    {
        TunnelConnectionPhase next = status.State switch
        {
            TunnelState.NotConnected or TunnelState.Disconnected => TunnelConnectionPhase.Disconnected,
            TunnelState.Connecting => Phase is TunnelConnectionPhase.Connected or TunnelConnectionPhase.Reconnecting
                ? TunnelConnectionPhase.Reconnecting : TunnelConnectionPhase.Connecting,
            TunnelState.Connected => TunnelConnectionPhase.Connected,
            TunnelState.Reconnecting => TunnelConnectionPhase.Reconnecting,
            TunnelState.Disconnecting => TunnelConnectionPhase.Disconnecting,
            TunnelState.Error => TunnelConnectionPhase.Error,
            _ => TunnelConnectionPhase.Unknown
        };
        Transition(next);
    }

    public async Task<TunnelStatus> Connect(ITunnelAdapter adapter, string name, bool networkLock, bool virtualAdapter,
        string? fallbackConfigPath = null)
    {
        Transition(TunnelConnectionPhase.Connecting);
        try
        {
            await adapter.Connect(name, networkLock, virtualAdapter, fallbackConfigPath);
            var confirmed = await adapter.Status();
            Observe(confirmed);
            if (Phase != TunnelConnectionPhase.Connected)
                throw new WireSockException("ConnectFailed");
            return confirmed;
        }
        catch
        {
            Transition(TunnelConnectionPhase.Error);
            throw;
        }
    }

    public async Task<TunnelStatus> Disconnect(ITunnelAdapter adapter)
    {
        Transition(TunnelConnectionPhase.Disconnecting);
        try
        {
            await adapter.Disconnect();
            var confirmed = await adapter.Status();
            Observe(confirmed);
            if (Phase != TunnelConnectionPhase.Disconnected)
                throw new WireSockException("DisconnectFailed");
            return confirmed;
        }
        catch
        {
            Transition(TunnelConnectionPhase.Error);
            throw;
        }
    }

    private void Transition(TunnelConnectionPhase next)
    {
        if (Phase == next) return;
        Phase = next;
        Changed?.Invoke(next);
    }
}
