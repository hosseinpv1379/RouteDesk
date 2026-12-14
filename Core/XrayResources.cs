using System.Diagnostics;
using System.Globalization;

namespace RouteDesk.Core;

public enum XrayResourceMode { Balanced, Economy, Performance }

public readonly record struct XrayResources(int ProbeWorkers, int? Parallelism, int MemoryMiB)
{
    public static XrayResources For(XrayResourceMode mode, int processors, long availableBytes, bool connected)
    {
        int cpus = Math.Max(1, processors);
        long mib = availableBytes / (1024 * 1024);
        int workers = Math.Clamp(cpus / 2, 1, 4);
        if (mib < 4096) workers = Math.Min(2, workers);
        if (connected) workers = 1;
        // The Go runtime's memory target is soft. Keep its default CPU scheduling except in economy mode.
        return mode switch
        {
            XrayResourceMode.Economy => new(1, Math.Min(cpus, 2), 128),
            XrayResourceMode.Performance => new(workers, null, (int)Math.Clamp(mib / 8, 256, 1024)),
            _ => new(workers, null, (int)Math.Clamp(mib / 16, 192, 512))
        };
    }

    public static XrayResources Current(XrayResourceMode mode, bool connected = false) =>
        For(mode, Environment.ProcessorCount, GC.GetGCMemoryInfo().TotalAvailableMemoryBytes, connected);

    public void Apply(ProcessStartInfo start)
    {
        start.Environment["GOMEMLIMIT"] = MemoryMiB.ToString(CultureInfo.InvariantCulture) + "MiB";
        if (Parallelism is int limit)
            start.Environment["GOMAXPROCS"] = limit.ToString(CultureInfo.InvariantCulture);
    }
}
