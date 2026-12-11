using System.Diagnostics;

namespace ZombieHunterObservatory.Core;

public enum WorkerMode
{
    Normal,
    Slow,
    Hang,
    Error
}

public enum ProcessState
{
    Running,
    Zombie,
    Hung,
    Exited,
    Terminated
}

public static class WorkerModeExtensions
{
    public static string ToCliArg(this WorkerMode mode) => mode switch
    {
        WorkerMode.Normal => "normal",
        WorkerMode.Slow => "slow",
        WorkerMode.Hang => "hang",
        WorkerMode.Error => "error",
        _ => "normal"
    };

    public static string ToDisplayName(this WorkerMode mode) => mode switch
    {
        WorkerMode.Normal => "NORMAL",
        WorkerMode.Slow => "SLOW I/O",
        WorkerMode.Hang => "HUNG/LOCK",
        WorkerMode.Error => "FAULT",
        _ => "UNKNOWN"
    };
}

public sealed class ProcessRecord
{
    public Process Process { get; }
    public int Pid { get; }
    public WorkerMode Mode { get; }
    public ProcessState State { get; set; }
    public DateTime StartTimeUtc { get; }
    public double ElapsedSeconds { get; set; }
    public long WorkingSetBytes { get; set; }
    public bool HasExited { get; set; }
    public int? ExitCode { get; set; }
    public DateTime? ExitTimeUtc { get; set; }
    public bool IsHandleDisposed { get; set; }
    public double LastMemorySampleSeconds { get; set; }
    public List<string> StdoutBuffer { get; } = new();

    public double WorkingSetMb => WorkingSetBytes / (1024.0 * 1024.0);

    public string LatestStdout
    {
        get
        {
            if (StdoutBuffer.Count == 0)
            {
                return "(awaiting stdout...)";
            }

            int count = Math.Min(2, StdoutBuffer.Count);
            return string.Join("\n", StdoutBuffer.Skip(StdoutBuffer.Count - count));
        }
    }

    public ProcessRecord(Process process, int pid, WorkerMode mode)
    {
        Process = process;
        Pid = pid;
        Mode = mode;
        State = ProcessState.Running;
        StartTimeUtc = DateTime.UtcNow;
    }
}
