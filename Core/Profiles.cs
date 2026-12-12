using System.Text.Json;
using System.Text.Json.Serialization;

namespace RouteDesk.Core;

public enum SplitMode { Include, Exclude }
public enum ProfileEngine { WireGuard, Xray }

public sealed class Profile
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "";
    // WireGuard is zero so profiles serialized before engine selection remain compatible.
    public ProfileEngine Engine { get; set; }
    public string ProtectedConfig { get; set; } = "";
    public Guid? FallbackProfileId { get; set; }
    public List<string> Paths { get; set; } = [];
    public SplitMode Mode { get; set; }
    public TrafficAmount MeasuredTraffic { get; set; }
    public string WireSockName => $"RouteDesk_{Id:N}";
}

public sealed class GamePreference
{
    public string Key { get; set; } = "";
    public string Name { get; set; } = "";
    public bool Favorite { get; set; }
    public Guid? ProfileId { get; set; }
    public bool AutoConnect { get; set; }
    public string InstallDirectory { get; set; } = "";
    public List<string> Executables { get; set; } = [];
}

public sealed class TunnelSessionRecord
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string ProfileName { get; set; } = "";
    public string EndpointHost { get; set; } = "";
    public DateTimeOffset StartedUtc { get; set; }
    public DateTimeOffset EndedUtc { get; set; }
    public TrafficAmount? Traffic { get; set; }
    public TunnelProbeSummary? Before { get; set; }
    public TunnelProbeSummary? After { get; set; }
}

public sealed class Settings
{
    public string Language { get; set; } = "fa";
    public bool LightTheme { get; set; }
    public bool AutoConnect { get; set; }
    public bool AutoReconnect { get; set; }
    public bool StartWithWindows { get; set; }
    public bool KillSwitch { get; set; }
    public bool VirtualAdapter { get; set; } = true;
    // Set once the user confirms the known Xray Windows UDP routing issue (XTLS/Xray-core#7533) before the first Xray connect.
    public bool XrayUdpRiskAccepted { get; set; }
    public Guid? SelectedId { get; set; }
    public Guid? PendingUpdateProfileId { get; set; }
    public List<Profile> Profiles { get; set; } = [];
    public List<GamePreference> GamePreferences { get; set; } = [];
    public List<TunnelSessionRecord> Sessions { get; set; } = [];
    public HashSet<Guid> ManagedProfiles { get; set; } = [];
}

public sealed class SettingsStore(string file)
{
    public Settings Load()
    {
        if (!File.Exists(file))
            return File.Exists(file + ".bak") ? Read(file + ".bak") : new Settings();

        try { return Read(file); }
        catch (JsonException) when (File.Exists(file + ".bak")) { return Read(file + ".bak"); }
    }

    private static Settings Read(string path) =>
        JsonSerializer.Deserialize(File.ReadAllText(path), SettingsJsonContext.Default.Settings)
        ?? throw new JsonException("Invalid settings.");

    public void Save(Settings settings)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(file))!);
        var temporary = file + ".new";
        try
        {
            using (var stream = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, settings, SettingsJsonContext.Default.Settings);
                stream.Flush(flushToDisk: true);
            }

            if (File.Exists(file))
            {
                try { _ = Read(file); }
                catch (JsonException)
                {
                    File.Move(temporary, file, overwrite: true);
                    return;
                }
                File.Replace(temporary, file, file + ".bak");
            }
            else
                File.Move(temporary, file);
        }
        finally { File.Delete(temporary); }
    }
}

[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(Settings))]
internal partial class SettingsJsonContext : JsonSerializerContext;
