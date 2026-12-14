namespace RouteDesk.Core;

public static class SafeActivityLog
{
    private static readonly HashSet<string> Operations = new(StringComparer.Ordinal)
    {
        "AddPaths", "AppUpdate", "AutoReconnect", "CheckEngine", "Connect", "CreateGameProfile",
        "DeleteProfile", "Disconnect", "EngineInstall", "ExportLogs", "ExportProfile", "GameAutoConnect",
        "GameAutoDisconnect", "GameAutoLifecycle", "GameFavorite", "ImportProfile", "RemovePath",
        "RenameProfile", "RestoreInternet", "SelectProfile", "SplitMode", "UpdateSettings",
        "XrayHandshake", "AddSubscription", "RefreshSubscription", "DeleteSubscription"
    };

    public static string Format(string operation, bool succeeded)
    {
        string safeOperation = Operations.Contains(operation) ? operation : "Other";
        return $"Operation {safeOperation} {(succeeded ? "finished" : "failed")}";
    }
}
