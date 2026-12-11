using System.Diagnostics;
using Godot;

namespace ZombieHunterObservatory.Core;

public partial class ProcessSupervisor : Node
{
    public const double HungThresholdSeconds = 6.0;
    private const double MemorySampleIntervalSeconds = 0.5;

    private readonly object _syncLock = new();
    private readonly Dictionary<int, ProcessRecord> _records = new();

    public event Action<ProcessRecord>? ChildSpawned;
    public event Action<ProcessRecord, ProcessState>? ChildStateChanged;
    public event Action<int, string>? ChildStdoutReceived;
    public event Action<ProcessRecord>? ChildReaped;
    public event Action<ProcessRecord>? ChildTreeTerminated;
    public event Action<string, string>? KernelLogEmitted;

    public int ParentPid => Environment.ProcessId;
    public int TotalSpawnedCount { get; private set; }

    public override void _Ready()
    {
        EmitLog("INFO", $"ProcessSupervisor online | Parent PID={ParentPid} | OS={OS.GetName()}");
    }

    public ProcessRecord? SpawnChild(WorkerMode mode)
    {
        try
        {
            BinaryPathResolver.LaunchCommand cmd = BinaryPathResolver.ResolveLaunchCommand(mode);
            var psi = new ProcessStartInfo
            {
                FileName = cmd.FileName,
                Arguments = cmd.Arguments,
                WorkingDirectory = cmd.WorkingDirectory,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };

            Process? proc = Process.Start(psi);
            if (proc == null)
            {
                EmitLog("ERROR", $"Process.Start returned null for mode {mode.ToCliArg()}.");
                return null;
            }

            int pid = proc.Id;
            var record = new ProcessRecord(proc, pid, mode);

            proc.OutputDataReceived += (_, args) =>
            {
                if (!string.IsNullOrEmpty(args.Data))
                {
                    Callable.From<int, string>(OnChildStdout).CallDeferred(pid, args.Data);
                }
            };

            proc.ErrorDataReceived += (_, args) =>
            {
                if (!string.IsNullOrEmpty(args.Data))
                {
                    Callable.From<int, string>(OnChildStderr).CallDeferred(pid, args.Data);
                }
            };

            proc.BeginOutputReadLine();
            proc.BeginErrorReadLine();

            lock (_syncLock)
            {
                _records[pid] = record;
                TotalSpawnedCount++;
            }

            EmitLog("SPAWN", $"[KERNEL] Process.Start() -> PID {pid} | Mode={mode.ToDisplayName()}");
            ChildSpawned?.Invoke(record);
            return record;
        }
        catch (Exception ex)
        {
            EmitLog("ERROR", $"[KERNEL] Failed to spawn {mode.ToCliArg()}: {ex.Message}");
            return null;
        }
    }

    public override void _Process(double delta)
    {
        List<ProcessRecord> activeSnapshot;
        lock (_syncLock)
        {
            activeSnapshot = _records.Values
                .Where(r => r.State is ProcessState.Running or ProcessState.Zombie or ProcessState.Hung)
                .ToList();
        }

        DateTime nowUtc = DateTime.UtcNow;
        foreach (ProcessRecord record in activeSnapshot)
        {
            if (record.IsHandleDisposed)
            {
                continue;
            }

            record.ElapsedSeconds = (nowUtc - record.StartTimeUtc).TotalSeconds;

            bool hasExited = SafeCheckHasExited(record.Process);
            if (hasExited)
            {
                record.HasExited = true;
                if (record.State != ProcessState.Zombie)
                {
                    ProcessState prev = record.State;
                    record.State = ProcessState.Zombie;
                    EmitLog("ZOMBIE", $"[KERNEL] PID {record.Pid} exited (HasExited=true) -> ZOMBIE awaiting WaitForExit()");
                    ChildStateChanged?.Invoke(record, prev);
                }
                continue;
            }

            if (record.ElapsedSeconds - record.LastMemorySampleSeconds >= MemorySampleIntervalSeconds)
            {
                record.LastMemorySampleSeconds = record.ElapsedSeconds;
                record.WorkingSetBytes = SafeReadWorkingSet(record.Process);
            }

            if (record.ElapsedSeconds > HungThresholdSeconds && record.State == ProcessState.Running)
            {
                ProcessState prev = record.State;
                record.State = ProcessState.Hung;
                EmitLog("HUNG", $"[KERNEL] ALERT: PID {record.Pid} exceeded {HungThresholdSeconds:F1}s -> HUNG / RUNAWAY");
                ChildStateChanged?.Invoke(record, prev);
            }
        }
    }

    public bool HarvestZombie(int pid)
    {
        ProcessRecord? record = GetRecord(pid);
        if (record == null || record.IsHandleDisposed || record.State != ProcessState.Zombie)
        {
            return false;
        }

        try
        {
            record.Process.WaitForExit();
            int exitCode = record.Process.ExitCode;
            record.ExitCode = exitCode;
            record.ExitTimeUtc = DateTime.UtcNow;
            record.HasExited = true;
            record.Process.Dispose();
            record.IsHandleDisposed = true;

            ProcessState prev = record.State;
            record.State = ProcessState.Exited;

            string statusLabel = exitCode == 0 ? "OK" : "ERROR";
            EmitLog("REAP", $"[KERNEL] Reaped PID {pid} | ExitCode: {exitCode} ({statusLabel})");
            ChildStateChanged?.Invoke(record, prev);
            ChildReaped?.Invoke(record);
            return true;
        }
        catch (Exception ex)
        {
            EmitLog("ERROR", $"[KERNEL] Failed to harvest PID {pid}: {ex.Message}");
            return false;
        }
    }

    public bool TerminateProcessTree(int pid)
    {
        ProcessRecord? record = GetRecord(pid);
        if (record == null || record.IsHandleDisposed)
        {
            return false;
        }

        if (record.State is ProcessState.Exited or ProcessState.Terminated)
        {
            return false;
        }

        try
        {
            if (!SafeCheckHasExited(record.Process))
            {
                record.Process.Kill(entireProcessTree: true);
            }

            record.HasExited = true;
            record.ExitTimeUtc = DateTime.UtcNow;
            record.Process.Dispose();
            record.IsHandleDisposed = true;

            ProcessState prev = record.State;
            record.State = ProcessState.Terminated;

            EmitLog("KILL", $"[KERNEL] SIGKILL sent to Process Tree rooted at PID {pid}");
            ChildStateChanged?.Invoke(record, prev);
            ChildTreeTerminated?.Invoke(record);
            return true;
        }
        catch (Exception ex)
        {
            EmitLog("ERROR", $"[KERNEL] Failed to kill process tree PID {pid}: {ex.Message}");
            return false;
        }
    }

    public int ReapAllZombies()
    {
        List<int> zombiePids;
        lock (_syncLock)
        {
            zombiePids = _records.Values
                .Where(r => r.State == ProcessState.Zombie)
                .Select(r => r.Pid)
                .ToList();
        }

        int reaped = 0;
        foreach (int pid in zombiePids)
        {
            if (HarvestZombie(pid))
            {
                reaped++;
            }
        }
        return reaped;
    }

    public int KillAllHungTrees()
    {
        List<int> hungPids;
        lock (_syncLock)
        {
            hungPids = _records.Values
                .Where(r => r.State == ProcessState.Hung)
                .Select(r => r.Pid)
                .ToList();
        }

        int killed = 0;
        foreach (int pid in hungPids)
        {
            if (TerminateProcessTree(pid))
            {
                killed++;
            }
        }
        return killed;
    }

    public ProcessRecord? GetRecord(int pid)
    {
        lock (_syncLock)
        {
            return _records.TryGetValue(pid, out ProcessRecord? record) ? record : null;
        }
    }

    public IReadOnlyList<ProcessRecord> GetAllRecords()
    {
        lock (_syncLock)
        {
            return _records.Values.ToList();
        }
    }

    public (int Running, int Zombie, int Hung, int Exited) GetStateCounts()
    {
        lock (_syncLock)
        {
            int running = 0, zombie = 0, hung = 0, exited = 0;
            foreach (ProcessRecord r in _records.Values)
            {
                switch (r.State)
                {
                    case ProcessState.Running:
                        running++;
                        break;
                    case ProcessState.Zombie:
                        zombie++;
                        break;
                    case ProcessState.Hung:
                        hung++;
                        break;
                    case ProcessState.Exited:
                    case ProcessState.Terminated:
                        exited++;
                        break;
                }
            }
            return (running, zombie, hung, exited);
        }
    }

    public override void _ExitTree()
    {
        List<ProcessRecord> all;
        lock (_syncLock)
        {
            all = _records.Values.ToList();
        }

        int terminatedCount = 0;
        foreach (ProcessRecord record in all)
        {
            if (record.IsHandleDisposed)
            {
                continue;
            }

            try
            {
                if (!SafeCheckHasExited(record.Process))
                {
                    record.Process.Kill(entireProcessTree: true);
                    terminatedCount++;
                }
            }
            catch
            {
                // Best-effort cleanup during shutdown.
            }
            finally
            {
                try
                {
                    record.Process.Dispose();
                }
                catch
                {
                    // Ignore disposal errors on shutdown.
                }
                record.IsHandleDisposed = true;
            }
        }

        GD.Print($"[KERNEL _ExitTree] Zero-orphan shutdown complete. Force-terminated {terminatedCount} active process tree(s).");
        base._ExitTree();
    }

    private void OnChildStdout(int pid, string line)
    {
        ProcessRecord? record = GetRecord(pid);
        if (record == null)
        {
            return;
        }

        record.StdoutBuffer.Add(line);
        EmitLog("IPC", line);
        ChildStdoutReceived?.Invoke(pid, line);
    }

    private void OnChildStderr(int pid, string line)
    {
        ProcessRecord? record = GetRecord(pid);
        if (record == null)
        {
            return;
        }

        string formatted = $"[STDERR] {line}";
        record.StdoutBuffer.Add(formatted);
        EmitLog("ERROR", $"[PID:{pid}] {formatted}");
        ChildStdoutReceived?.Invoke(pid, formatted);
    }

    private void EmitLog(string category, string message)
    {
        KernelLogEmitted?.Invoke(category, message);
    }

    private static bool SafeCheckHasExited(Process proc)
    {
        try
        {
            return proc.HasExited;
        }
        catch
        {
            return true;
        }
    }

    private static long SafeReadWorkingSet(Process proc)
    {
        try
        {
            proc.Refresh();
            return proc.WorkingSet64;
        }
        catch
        {
            return 0;
        }
    }
}
