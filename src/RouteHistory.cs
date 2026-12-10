namespace Ssmcp.Windows;

public enum RouteState
{
    Connecting,
    Online,
    Retrying,
    Stopping,
}

public sealed class RouteHistory
{
    internal const long WindowMs = 60_000;
    internal readonly record struct Change(long Time, RouteState State);

    private readonly List<Change> changes = [];
    internal IReadOnlyList<Change> Changes => changes;

    public RouteHistory() : this(Environment.TickCount64) { }
    internal RouteHistory(long start) => changes.Add(new(start, RouteState.Connecting));

    internal void Record(RouteState state, long now)
    {
        if (changes[^1].State == state) return;
        changes.Add(new(now, state));
        // Retain the state at the left boundary, even on a long-lived connection.
        while (changes.Count > 256 || (changes.Count > 1 && changes[1].Time <= now - WindowMs))
            changes.RemoveAt(0);
    }

    internal RouteState? At(long time)
    {
        for (int i = changes.Count - 1; i >= 0; i--)
            if (changes[i].Time <= time) return changes[i].State;
        return null;
    }

    internal static string Describe(RouteState state) => state switch
    {
        RouteState.Online => "已连接",
        RouteState.Retrying => "等待重连",
        RouteState.Stopping => "正在停止",
        _ => "正在连接",
    };
}
