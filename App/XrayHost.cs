using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using RouteDesk.WireSock;
using RouteDesk.Core;

namespace RouteDesk.App;

/// <summary>
/// The elevated side of <see cref="XrayTunnel"/>: runs the pinned xray.exe in a job object, so Xray and its TUN adapter end
/// when RouteDesk signals a disconnect, when RouteDesk exits, or when this host itself is terminated.
/// </summary>
internal static class XrayHost
{
    public static int Run(string configPath, string parentId, string stopName, XrayResourceMode mode)
    {
        if (!int.TryParse(parentId, out int parentPid) || !stopName.StartsWith("Local\\RouteDesk.Xray.", StringComparison.Ordinal) ||
            !Path.IsPathFullyQualified(configPath) || !configPath.EndsWith("config.json", StringComparison.OrdinalIgnoreCase) ||
            !File.Exists(configPath))
            return 2;

        // Re-check the pinned binaries in the elevated process right before running them.
        if (!XrayPayload.Files.All(file => XrayTunnel.MatchesPin(Path.Combine(XrayTunnel.Folder, file.Key), file.Value)))
            return 3;

        EventWaitHandle stop;
        Process parent;
        try
        {
            stop = EventWaitHandle.OpenExisting(stopName);
            parent = Process.GetProcessById(parentPid);
        }
        catch (Exception e) when (e is WaitHandleCannotBeOpenedException or ArgumentException or UnauthorizedAccessException)
        {
            return 4;
        }

        using (stop)
        using (parent)
        using (var job = new KillOnCloseJob())
        {
            var info = new ProcessStartInfo(XrayTunnel.Executable)
            {
                UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = XrayTunnel.Folder,
                RedirectStandardOutput = true, RedirectStandardError = true
            };
            foreach (string arg in new[] { "run", "-c", configPath }) info.ArgumentList.Add(arg);
            XrayResources.Current(mode).Apply(info);
            using var xray = Process.Start(info);
            if (xray is null) return 5;
            try { job.Add(xray); }
            catch (Win32Exception)
            {
                xray.Kill(entireProcessTree: true);
                return 7;
            }
            // Xray's output can contain addresses, so it is drained and discarded.
            _ = xray.StandardOutput.BaseStream.CopyToAsync(Stream.Null);
            _ = xray.StandardError.BaseStream.CopyToAsync(Stream.Null);

            while (!xray.HasExited && !stop.WaitOne(500))
            {
                bool parentGone;
                try { parentGone = parent.HasExited; }
                catch (InvalidOperationException) { parentGone = true; }
                if (parentGone) break;
            }

            if (!xray.HasExited)
            {
                try
                {
                    xray.Kill(entireProcessTree: true);
                    xray.WaitForExit(10000);
                }
                catch (Exception e) when (e is InvalidOperationException or Win32Exception) { }
            }
            return xray.HasExited ? 0 : 6;
        }
    }

    internal sealed class KillOnCloseJob : IDisposable
    {
        private const int ExtendedLimitInformation = 9;
        private const uint KillOnJobClose = 0x2000;
        private readonly IntPtr handle;

        public KillOnCloseJob()
        {
            handle = CreateJobObject(IntPtr.Zero, null);
            if (handle == IntPtr.Zero) throw new Win32Exception();
            var limits = new JobObjectExtendedLimitInformation();
            limits.BasicLimitInformation.LimitFlags = KillOnJobClose;
            int size = Marshal.SizeOf<JobObjectExtendedLimitInformation>();
            IntPtr buffer = Marshal.AllocHGlobal(size);
            try
            {
                Marshal.StructureToPtr(limits, buffer, false);
                if (!SetInformationJobObject(handle, ExtendedLimitInformation, buffer, (uint)size)) throw new Win32Exception();
            }
            finally { Marshal.FreeHGlobal(buffer); }
        }

        public void Add(Process process)
        {
            if (!AssignProcessToJobObject(handle, process.Handle)) throw new Win32Exception();
        }

        public void Dispose() => CloseHandle(handle);

        [StructLayout(LayoutKind.Sequential)]
        private struct JobObjectBasicLimitInformation
        {
            public long PerProcessUserTimeLimit;
            public long PerJobUserTimeLimit;
            public uint LimitFlags;
            public UIntPtr MinimumWorkingSetSize;
            public UIntPtr MaximumWorkingSetSize;
            public uint ActiveProcessLimit;
            public UIntPtr Affinity;
            public uint PriorityClass;
            public uint SchedulingClass;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct IoCounters
        {
            public ulong ReadOperationCount, WriteOperationCount, OtherOperationCount;
            public ulong ReadTransferCount, WriteTransferCount, OtherTransferCount;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct JobObjectExtendedLimitInformation
        {
            public JobObjectBasicLimitInformation BasicLimitInformation;
            public IoCounters IoInfo;
            public UIntPtr ProcessMemoryLimit;
            public UIntPtr JobMemoryLimit;
            public UIntPtr PeakProcessMemoryUsed;
            public UIntPtr PeakJobMemoryUsed;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr CreateJobObject(IntPtr attributes, string? name);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool SetInformationJobObject(IntPtr job, int infoClass, IntPtr info, uint length);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CloseHandle(IntPtr handle);
    }
}
