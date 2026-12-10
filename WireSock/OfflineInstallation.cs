using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace RouteDesk.WireSock;

// Exit codes consumed by installer/OfflinePrerequisites.iss.
[SupportedOSPlatform("windows")]
public static class OfflineInstallation
{
    private const int Ready = 0;
    private const int WireSockMissing = 10;
    private const int DesktopRuntimeMissing = 11;
    private const int InvalidPackage = 12;
    private const int BadSignature = 13;
    private const int AdminDeclined = 14;
    private const int Cancelled = 15;
    private const int Reboot = 16;
    private const int RuntimeFailed = 17;
    private const int WireSockFailed = 18;
    private const int CliMissing = 19;
    private const int SetupFailed = 20;

    public static async Task<int> Run(string operation, string architecture)
    {
        try
        {
            if (architecture != InstallerReleases.WindowsArchitecture) return InvalidPackage;
            bool runtimeOnly = operation is "probe-runtime" or "install-runtime";
            if (!runtimeOnly && operation is not ("probe" or "install")) return SetupFailed;
            bool needsRuntime = !Dependency.HasDesktopRuntime();
            bool needsWireSock = !runtimeOnly && !HasWireSock();
            if (!needsRuntime && !needsWireSock) return Ready;
            if (operation is "probe" or "probe-runtime")
                return needsRuntime ? DesktopRuntimeMissing : WireSockMissing;

            // Keep the validated files open without write or delete sharing until the installers finish.
            string wireSockPath = Path.Combine(AppContext.BaseDirectory, $"WireSock-{architecture}.exe");
            string runtimePath = Path.Combine(AppContext.BaseDirectory, $"DesktopRuntime-{architecture}.exe");
            using var wireSock = needsWireSock ? File.OpenRead(wireSockPath) : null;
            using var runtime = needsRuntime ? File.OpenRead(runtimePath) : null;
            if ((wireSock is not null && !await InstallerPackage.Matches(wireSock, Dependency.CurrentRelease())) ||
                (runtime is not null && !await InstallerPackage.Matches(runtime, Dependency.DesktopRelease())))
                return InvalidPackage;
            if ((wireSock is not null && !VerifySignature(wireSock)) ||
                (runtime is not null && !VerifySignature(runtime)))
                return BadSignature;

            int result;
            try
            {
                // The pinned WireSock bundles expose InstallDotNet as a command-line variable.
                // Disable that acquisition path even after the local runtime check succeeds.
                result = await InstallerPackage.InstallApproved(needsRuntime
                    ? () => RunPrerequisite(runtimePath, "/install", "/quiet", "/norestart")
                    : null, Dependency.HasDesktopRuntime,
                    needsWireSock
                        ? () => RunPrerequisite(wireSockPath, "/quiet", "/norestart", "InstallDotNet=false", "StartApp=0")
                        : () => Task.FromResult(0));
            }
            catch (WireSockException e) when (e.Message == "RuntimeSetupFailed")
            {
                return RuntimeFailed;
            }

            return result switch
            {
                3010 or 1641 => Reboot,
                1602 => Cancelled,
                0 when runtimeOnly || HasWireSock() => Ready,
                0 => CliMissing,
                _ => WireSockFailed
            };
        }
        catch (Win32Exception e) when (e.NativeErrorCode is 5 or 740 or 1223 or 1326) { return AdminDeclined; }
        catch (IOException) { return InvalidPackage; }
        catch (Exception) { return SetupFailed; }
    }

    private static bool HasWireSock() => Dependency.DetectInstallation() is { } installation &&
        installation.Version >= Dependency.MinimumVersion;

    private static async Task<int> RunPrerequisite(string path, params string[] arguments)
    {
        int result = await Dependency.RunInstaller(path, arguments);
        // WiX can report Windows Installer codes as HRESULT_FROM_WIN32.
        if (((uint)result >> 16) == 0x8007) result &= 0xffff;
        if (result is 5 or 740 or 1223 or 1326) throw new Win32Exception(result);
        return result;
    }

    private static bool VerifySignature(FileStream file)
    {
        // WINTRUST_ACTION_GENERIC_VERIFY_V2, with network retrieval disabled.
        file.Position = 0;
        var action = new Guid("00AAC56B-CD44-11D0-8CC2-00C04FC295EE");
        IntPtr path = Marshal.StringToHGlobalUni(file.Name);
        try
        {
            var info = new TrustFile
            {
                Size = (uint)Marshal.SizeOf<TrustFile>(),
                Path = path,
                File = file.SafeFileHandle.DangerousGetHandle()
            };
            IntPtr pointer = Marshal.AllocHGlobal(Marshal.SizeOf<TrustFile>());
            try
            {
                Marshal.StructureToPtr(info, pointer, false);
                var data = new TrustData
                {
                    Size = (uint)Marshal.SizeOf<TrustData>(),
                    UiChoice = 2, // WTD_UI_NONE
                    UnionChoice = 1, // WTD_CHOICE_FILE
                    File = pointer,
                    ProviderFlags = 0x1010 // WTD_CACHE_ONLY_URL_RETRIEVAL | WTD_REVOCATION_CHECK_NONE
                };
                return WinVerifyTrust(new IntPtr(-1), ref action, ref data) == 0;
            }
            finally { Marshal.FreeHGlobal(pointer); }
        }
        finally { Marshal.FreeHGlobal(path); }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TrustFile
    {
        public uint Size;
        public IntPtr Path;
        public IntPtr File;
        public IntPtr KnownSubject;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TrustData
    {
        public uint Size;
        public IntPtr PolicyCallbackData;
        public IntPtr SipClientData;
        public uint UiChoice;
        public uint RevocationChecks;
        public uint UnionChoice;
        public IntPtr File;
        public uint StateAction;
        public IntPtr StateData;
        public IntPtr UrlReference;
        public uint ProviderFlags;
        public uint UiContext;
        public IntPtr SignatureSettings;
    }

    [DllImport("wintrust.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int WinVerifyTrust(IntPtr window, ref Guid action, ref TrustData data);
}
