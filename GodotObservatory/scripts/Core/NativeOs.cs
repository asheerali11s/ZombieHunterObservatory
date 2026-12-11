using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;

namespace ZombieHunterObservatory.Core;

public readonly record struct OsProcessInfo(int Pid, int ParentPid, string Name);

/// <summary>
/// Thin native layer for things System.Diagnostics.Process cannot do:
///  - full process-table snapshot with parent PIDs (Toolhelp32 on Windows, /proc on Linux)
///  - suspend / resume (NtSuspendProcess/NtResumeProcess on Windows, SIGSTOP/SIGCONT on POSIX)
///  - per-logical-core CPU times (NtQuerySystemInformation on Windows, /proc/stat on Linux)
/// </summary>
public static class NativeOs
{
    // ── Process table ───────────────────────────────────────────────────────

    public static List<OsProcessInfo> SnapshotProcesses()
    {
        try
        {
            if (OperatingSystem.IsWindows())
            {
                return SnapshotWindows();
            }
            if (OperatingSystem.IsLinux())
            {
                return SnapshotLinux();
            }
        }
        catch
        {
            // Fall through to the managed fallback.
        }

        // Fallback (no parent info).
        var list = new List<OsProcessInfo>();
        foreach (Process p in Process.GetProcesses())
        {
            try
            {
                list.Add(new OsProcessInfo(p.Id, 0, p.ProcessName));
            }
            catch
            {
                // ignore
            }
            finally
            {
                p.Dispose();
            }
        }
        return list;
    }

    private const uint TH32CS_SNAPPROCESS = 0x00000002;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct PROCESSENTRY32W
    {
        public uint dwSize;
        public uint cntUsage;
        public uint th32ProcessID;
        public IntPtr th32DefaultHeapID;
        public uint th32ModuleID;
        public uint cntThreads;
        public uint th32ParentProcessID;
        public int pcPriClassBase;
        public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string szExeFile;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr CreateToolhelp32Snapshot(uint dwFlags, uint th32ProcessID);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool Process32FirstW(IntPtr hSnapshot, ref PROCESSENTRY32W lppe);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool Process32NextW(IntPtr hSnapshot, ref PROCESSENTRY32W lppe);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr hObject);

    private static List<OsProcessInfo> SnapshotWindows()
    {
        var list = new List<OsProcessInfo>(512);
        IntPtr snap = CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0);
        if (snap == IntPtr.Zero || snap == new IntPtr(-1))
        {
            return list;
        }

        try
        {
            var entry = new PROCESSENTRY32W { dwSize = (uint)Marshal.SizeOf<PROCESSENTRY32W>() };
            if (!Process32FirstW(snap, ref entry))
            {
                return list;
            }

            do
            {
                string name = entry.szExeFile ?? "";
                if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                {
                    name = name[..^4];
                }
                list.Add(new OsProcessInfo((int)entry.th32ProcessID, (int)entry.th32ParentProcessID, name));
            }
            while (Process32NextW(snap, ref entry));
        }
        finally
        {
            CloseHandle(snap);
        }
        return list;
    }

    private static List<OsProcessInfo> SnapshotLinux()
    {
        var list = new List<OsProcessInfo>(512);
        foreach (string dir in Directory.EnumerateDirectories("/proc"))
        {
            if (!int.TryParse(Path.GetFileName(dir), out int pid))
            {
                continue;
            }

            try
            {
                string stat = File.ReadAllText(Path.Combine(dir, "stat"));
                int open = stat.IndexOf('(');
                int close = stat.LastIndexOf(')');
                string name = stat[(open + 1)..close];
                string[] rest = stat[(close + 2)..].Split(' ');
                int ppid = int.Parse(rest[1]);
                list.Add(new OsProcessInfo(pid, ppid, name));
            }
            catch
            {
                // Process vanished mid-read.
            }
        }
        return list;
    }

    // ── Suspend / resume ────────────────────────────────────────────────────

    private const uint PROCESS_SUSPEND_RESUME = 0x0800;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint access, bool inherit, int pid);

    [DllImport("ntdll.dll")]
    private static extern int NtSuspendProcess(IntPtr handle);

    [DllImport("ntdll.dll")]
    private static extern int NtResumeProcess(IntPtr handle);

    [DllImport("libc", EntryPoint = "kill", SetLastError = true)]
    private static extern int PosixKill(int pid, int sig);

    public static bool SuspendProcess(int pid) => SignalSuspend(pid, suspend: true);

    public static bool ResumeProcess(int pid) => SignalSuspend(pid, suspend: false);

    private static bool SignalSuspend(int pid, bool suspend)
    {
        if (OperatingSystem.IsWindows())
        {
            IntPtr handle = OpenProcess(PROCESS_SUSPEND_RESUME, false, pid);
            if (handle == IntPtr.Zero)
            {
                return false;
            }
            try
            {
                return (suspend ? NtSuspendProcess(handle) : NtResumeProcess(handle)) == 0;
            }
            finally
            {
                CloseHandle(handle);
            }
        }

        // POSIX: SIGSTOP / SIGCONT (Linux numbers 19/18, macOS 17/19).
        int sigStop = OperatingSystem.IsMacOS() ? 17 : 19;
        int sigCont = OperatingSystem.IsMacOS() ? 19 : 18;
        return PosixKill(pid, suspend ? sigStop : sigCont) == 0;
    }

    // ── Per-core CPU load ───────────────────────────────────────────────────

    [StructLayout(LayoutKind.Sequential)]
    private struct SYSTEM_PROCESSOR_PERFORMANCE_INFORMATION
    {
        public long IdleTime;
        public long KernelTime;
        public long UserTime;
        public long DpcTime;
        public long InterruptTime;
        public uint InterruptCount;
    }

    [DllImport("ntdll.dll")]
    private static extern int NtQuerySystemInformation(int infoClass, IntPtr info, int length, out int returnLength);

    /// <summary>Returns (idle, total) cumulative ticks per logical core, or null if unsupported.</summary>
    public static (long Idle, long Total)[]? SampleCoreTimes()
    {
        try
        {
            if (OperatingSystem.IsWindows())
            {
                int count = Environment.ProcessorCount;
                int size = Marshal.SizeOf<SYSTEM_PROCESSOR_PERFORMANCE_INFORMATION>();
                IntPtr buffer = Marshal.AllocHGlobal(size * count);
                try
                {
                    if (NtQuerySystemInformation(8, buffer, size * count, out int returned) != 0)
                    {
                        return null;
                    }

                    int n = Math.Min(count, returned / size);
                    var result = new (long, long)[n];
                    for (int i = 0; i < n; i++)
                    {
                        var info = Marshal.PtrToStructure<SYSTEM_PROCESSOR_PERFORMANCE_INFORMATION>(buffer + i * size);
                        // KernelTime includes idle time.
                        result[i] = (info.IdleTime, info.KernelTime + info.UserTime);
                    }
                    return result;
                }
                finally
                {
                    Marshal.FreeHGlobal(buffer);
                }
            }

            if (OperatingSystem.IsLinux())
            {
                var result = new List<(long, long)>();
                foreach (string line in File.ReadLines("/proc/stat"))
                {
                    if (!line.StartsWith("cpu") || line.StartsWith("cpu "))
                    {
                        continue;
                    }
                    long[] v = line.Split(' ', StringSplitOptions.RemoveEmptyEntries).Skip(1).Select(long.Parse).ToArray();
                    long idle = v[3] + (v.Length > 4 ? v[4] : 0);
                    result.Add((idle, v.Sum()));
                }
                return result.ToArray();
            }
        }
        catch
        {
            // Unsupported platform / permission.
        }
        return null;
    }

    // ── Windows Job Objects (Hard RAM / CPU Quotas) ─────────────────────────

    private const uint PROCESS_TERMINATE = 0x0001;
    private const uint PROCESS_SET_QUOTA = 0x0100;
    private const int JobObjectExtendedLimitInformation = 9;
    private const int JobObjectCpuRateControlInformation = 15;
    private const uint JOB_OBJECT_LIMIT_PROCESS_MEMORY = 0x00000100;
    private const uint JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE = 0x00002000;
    private const uint JOB_OBJECT_CPU_RATE_CONTROL_ENABLE = 0x1;
    private const uint JOB_OBJECT_CPU_RATE_CONTROL_HARD_CAP = 0x4;

    [StructLayout(LayoutKind.Sequential)]
    private struct IO_COUNTERS
    {
        public ulong ReadOperationCount;
        public ulong WriteOperationCount;
        public ulong OtherOperationCount;
        public ulong ReadTransferCount;
        public ulong WriteTransferCount;
        public ulong OtherTransferCount;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JOBOBJECT_BASIC_LIMIT_INFORMATION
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
    private struct JOBOBJECT_EXTENDED_LIMIT_INFORMATION
    {
        public JOBOBJECT_BASIC_LIMIT_INFORMATION BasicLimitInformation;
        public IO_COUNTERS IoInfo;
        public UIntPtr ProcessMemoryLimit;
        public UIntPtr JobMemoryLimit;
        public UIntPtr PeakProcessMemoryUsed;
        public UIntPtr PeakJobMemoryUsed;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JOBOBJECT_CPU_RATE_CONTROL_INFORMATION
    {
        public uint ControlFlags;
        public uint CpuRate;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateJobObjectW(IntPtr lpJobAttributes, string? lpName);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool AssignProcessToJobObject(IntPtr hJob, IntPtr hProcess);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetInformationJobObject(IntPtr hJob, int jobObjectInfoClass, IntPtr lpJobObjectInfo, uint cbJobObjectInfoLength);

    public static IntPtr CreateAndAssignQuotaJob(int pid, int? memoryCapMb, int? cpuCapPercent, out string error)
    {
        error = string.Empty;
        if (!OperatingSystem.IsWindows())
        {
            error = "Windows Job Objects are only supported on Windows.";
            return IntPtr.Zero;
        }

        IntPtr hJob = CreateJobObjectW(IntPtr.Zero, null);
        if (hJob == IntPtr.Zero)
        {
            error = $"CreateJobObjectW failed (Win32={Marshal.GetLastWin32Error()}).";
            return IntPtr.Zero;
        }

        IntPtr hProc = OpenProcess(PROCESS_SET_QUOTA | PROCESS_TERMINATE, false, pid);
        if (hProc == IntPtr.Zero)
        {
            error = $"OpenProcess failed for PID {pid} (Win32={Marshal.GetLastWin32Error()}).";
            CloseHandle(hJob);
            return IntPtr.Zero;
        }

        try
        {
            if (!AssignProcessToJobObject(hJob, hProc))
            {
                error = $"AssignProcessToJobObject failed (Win32={Marshal.GetLastWin32Error()}).";
                CloseHandle(hJob);
                return IntPtr.Zero;
            }
        }
        finally
        {
            CloseHandle(hProc);
        }

        if (!UpdateJobQuotas(hJob, memoryCapMb, cpuCapPercent, out error))
        {
            CloseHandle(hJob);
            return IntPtr.Zero;
        }

        return hJob;
    }

    public static bool UpdateJobQuotas(IntPtr hJob, int? memoryCapMb, int? cpuCapPercent, out string error)
    {
        error = string.Empty;
        if (!OperatingSystem.IsWindows() || hJob == IntPtr.Zero)
        {
            error = "Invalid Job Object handle.";
            return false;
        }

        var ext = new JOBOBJECT_EXTENDED_LIMIT_INFORMATION();
        ext.BasicLimitInformation.LimitFlags = JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE;
        if (memoryCapMb is int mb && mb > 0)
        {
            ext.BasicLimitInformation.LimitFlags |= JOB_OBJECT_LIMIT_PROCESS_MEMORY;
            ext.ProcessMemoryLimit = (UIntPtr)((ulong)mb * 1024UL * 1024UL);
        }

        int extSize = Marshal.SizeOf<JOBOBJECT_EXTENDED_LIMIT_INFORMATION>();
        IntPtr extPtr = Marshal.AllocHGlobal(extSize);
        try
        {
            Marshal.StructureToPtr(ext, extPtr, false);
            if (!SetInformationJobObject(hJob, JobObjectExtendedLimitInformation, extPtr, (uint)extSize))
            {
                error = $"SetInformationJobObject(Memory) failed (Win32={Marshal.GetLastWin32Error()}).";
                return false;
            }
        }
        finally
        {
            Marshal.FreeHGlobal(extPtr);
        }

        if (cpuCapPercent is int pct && pct > 0)
        {
            int clamped = Math.Clamp(pct, 1, 100);
            var cpu = new JOBOBJECT_CPU_RATE_CONTROL_INFORMATION
            {
                ControlFlags = JOB_OBJECT_CPU_RATE_CONTROL_ENABLE | JOB_OBJECT_CPU_RATE_CONTROL_HARD_CAP,
                CpuRate = (uint)(clamped * 100)
            };
            int cpuSize = Marshal.SizeOf<JOBOBJECT_CPU_RATE_CONTROL_INFORMATION>();
            IntPtr cpuPtr = Marshal.AllocHGlobal(cpuSize);
            try
            {
                Marshal.StructureToPtr(cpu, cpuPtr, false);
                if (!SetInformationJobObject(hJob, JobObjectCpuRateControlInformation, cpuPtr, (uint)cpuSize))
                {
                    error = $"SetInformationJobObject(CPU) failed (Win32={Marshal.GetLastWin32Error()}).";
                    return false;
                }
            }
            finally
            {
                Marshal.FreeHGlobal(cpuPtr);
            }
        }

        return true;
    }

    public static void CloseJobHandle(IntPtr hJob)
    {
        if (OperatingSystem.IsWindows() && hJob != IntPtr.Zero)
        {
            CloseHandle(hJob);
        }
    }
}

/// <summary>Turns successive cumulative core-time samples into per-core utilisation percentages.</summary>
public sealed class CoreLoadSampler
{
    private (long Idle, long Total)[]? _previous;

    public float[] Loads { get; private set; } = Array.Empty<float>();

    public void Sample()
    {
        (long Idle, long Total)[]? current = NativeOs.SampleCoreTimes();
        if (current == null)
        {
            return;
        }

        if (_previous != null && _previous.Length == current.Length)
        {
            var loads = new float[current.Length];
            for (int i = 0; i < current.Length; i++)
            {
                long dIdle = current[i].Idle - _previous[i].Idle;
                long dTotal = current[i].Total - _previous[i].Total;
                loads[i] = dTotal > 0 ? Math.Clamp(1f - (float)dIdle / dTotal, 0f, 1f) : 0f;
            }
            Loads = loads;
        }
        _previous = current;
    }
}
