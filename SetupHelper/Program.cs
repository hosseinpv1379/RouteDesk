using RouteDesk.WireSock;

return OperatingSystem.IsWindows() && args is [var operation, var architecture]
    ? await OfflineInstallation.Run(operation, architecture)
    : 20;
