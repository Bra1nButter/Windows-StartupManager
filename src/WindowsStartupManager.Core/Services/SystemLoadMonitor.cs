using System.Runtime.InteropServices;

namespace WindowsStartupManager.Core.Services;

public record SystemLoadSnapshot(double CpuUsagePercent, long AvailableRamMb, long TotalRamMb);

public interface ISystemLoadMonitor
{
    SystemLoadSnapshot GetCurrentSnapshot();
    Task<SystemLoadSnapshot> GetCurrentSnapshotAsync(CancellationToken cancellationToken = default);
}

public class WindowsSystemLoadMonitor : ISystemLoadMonitor
{
    [StructLayout(LayoutKind.Sequential)]
    private struct MEMORYSTATUSEX
    {
        public uint dwLength;
        public uint dwMemoryLoad;
        public ulong ullTotalPhys;
        public ulong ullAvailPhys;
        public ulong ullTotalPageFile;
        public ulong ullAvailPageFile;
        public ulong ullTotalVirtual;
        public ulong ullAvailVirtual;
        public ulong ullAvailExtendedVirtual;

        public static MEMORYSTATUSEX Create()
        {
            return new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
        }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX lpBuffer);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetSystemTimes(out long lpIdleTime, out long lpKernelTime, out long lpUserTime);

    private readonly object _syncLock = new();
    private long _prevIdleTime;
    private long _prevKernelTime;
    private long _prevUserTime;
    private DateTime _lastCpuSampleTime = DateTime.MinValue;
    private double _lastCpuUsage = 0.0;

    public WindowsSystemLoadMonitor()
    {
        InitializeSample();
    }

    private void InitializeSample()
    {
        lock (_syncLock)
        {
            if (GetSystemTimes(out long idle, out long kernel, out long user))
            {
                _prevIdleTime = idle;
                _prevKernelTime = kernel;
                _prevUserTime = user;
                _lastCpuSampleTime = DateTime.UtcNow;
            }
        }
    }

    public SystemLoadSnapshot GetCurrentSnapshot()
    {
        double cpu = GetCpuUsage();
        (long availMb, long totalMb) = GetMemoryUsage();
        return new SystemLoadSnapshot(cpu, availMb, totalMb);
    }

    public async Task<SystemLoadSnapshot> GetCurrentSnapshotAsync(CancellationToken cancellationToken = default)
    {
        // For accurate CPU measurement, if last sample was too fresh, wait briefly
        if ((DateTime.UtcNow - _lastCpuSampleTime).TotalMilliseconds < 150)
        {
            await Task.Delay(150, cancellationToken).ConfigureAwait(false);
        }
        return GetCurrentSnapshot();
    }

    private double GetCpuUsage()
    {
        lock (_syncLock)
        {
            if (!GetSystemTimes(out long idleTime, out long kernelTime, out long userTime))
            {
                return _lastCpuUsage;
            }

            long usr = userTime - _prevUserTime;
            long ker = kernelTime - _prevKernelTime;
            long idl = idleTime - _prevIdleTime;

            long totalSys = usr + ker;

            if (totalSys > 0)
            {
                double cpu = (double)(totalSys - idl) * 100.0 / totalSys;
                _lastCpuUsage = Math.Clamp(Math.Round(cpu, 1), 0.0, 100.0);
            }

            _prevIdleTime = idleTime;
            _prevKernelTime = kernelTime;
            _prevUserTime = userTime;
            _lastCpuSampleTime = DateTime.UtcNow;

            return _lastCpuUsage;
        }
    }

    private static (long availMb, long totalMb) GetMemoryUsage()
    {
        var memStatus = MEMORYSTATUSEX.Create();
        if (GlobalMemoryStatusEx(ref memStatus))
        {
            long avail = (long)(memStatus.ullAvailPhys / (1024 * 1024));
            long total = (long)(memStatus.ullTotalPhys / (1024 * 1024));
            return (avail, total);
        }
        return (2048, 8192);
    }
}
