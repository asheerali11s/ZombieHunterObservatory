using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Text;
using Godot;

namespace ZombieHunterObservatory.Core;

public readonly record struct SessionEvent(double SessionTime, DateTime Wall, string Category, string Message);

public partial class ProcessSupervisor : Node
{
    public const double HungThresholdSeconds = 6.0;
    private const double TelemetrySampleIntervalSeconds = 0.5;
    private const double TreeScanIntervalSeconds = 0.5;
    private const double CoreSampleIntervalSeconds = 0.5;
    private const int SessionEventCapacity = 6000;
    private const int SpawnsPerFrame = 6;

    private readonly object _syncLock = new();
    private readonly Dictionary<int, ProcessRecord> _records = new();
    private readonly Dictionary<int, ProcessState> _stateBeforeSuspend = new();
    private readonly Stopwatch _sessionClock = Stopwatch.StartNew();
    private readonly Queue<(WorkerMode Mode, string Args)> _spawnQueue = new();
    private readonly List<SessionEvent> _sessionEvents = new();
    private readonly List<(int HighPid, int LowPid)> _priorityRaces = new();

    private double _treeScanTimer;
    private double _coreSampleTimer;
    private string _lastDeadlockSignature = "";
    private int _labCounter;

    public KernelStorageManager Storage { get; private set; } = null!;
    public ProcessTreeTracker Tree { get; } = new();
    public CoreLoadSampler CoreLoad { get; } = new();
    public CpuSchedulerSimulator Scheduler { get; } = new();
    public DeadlockReport Deadlock { get; private set; } = DeadlockReport.Empty;

    public event Action<ProcessRecord>? ChildSpawned;
    public event Action<ProcessRecord, ProcessState>? ChildStateChanged;
    public event Action<int, string>? ChildStdoutReceived;
    public event Action<int, string, bool>? ChildPipePacket;
    public event Action<ProcessRecord>? ChildReaped;
    public event Action<ProcessRecord>? ChildTreeTerminated;
    public event Action<string, string>? KernelLogEmitted;
    public event Action<DeadlockReport>? DeadlockDetected;

    public int ParentPid => System.Environment.ProcessId;
    public int TotalSpawnedCount { get; private set; }
    public bool AutoReapEnabled { get; set; }
    public double SessionTime => _sessionClock.Elapsed.TotalSeconds;
    public int PendingSpawnCount => _spawnQueue.Count;

    public IReadOnlyList<SessionEvent> SessionEvents
    {
        get
        {
            lock (_sessionEvents)
            {
                return _sessionEvents.ToList();
            }
        }
    }

    public override void _Ready()
    {
        Storage = new KernelStorageManager();
        Scheduler.SchedulerEvent += msg => EmitLog("PRIORITY", msg);
        Tree.DescendantDiscovered += d =>
            EmitLog("TREE", $"[KERNEL] Discovered descendant PID {d.Pid} ({d.Name}) under PID {d.ParentPid} (root {d.RootPid}, depth {d.Depth})");
        Tree.DescendantVanished += d =>
            EmitLog("TREE", $"[KERNEL] Descendant PID {d.Pid} left the OS process table ({d.EndReason ?? "exited"})");
        Tree.DescendantOrphaned += d =>
            EmitLog("ORPHAN", $"[KERNEL] PID {d.Pid} is now an ORPHAN: parent PID {d.ParentPid} died without reaping it" +
                              (d.CurrentParentPid != d.ParentPid && d.CurrentParentPid > 0 ? $" (re-parented to PID {d.CurrentParentPid})" : ""));

        EmitLog("INFO", $"ProcessSupervisor online | Parent PID={ParentPid} | OS={OS.GetName()} | {System.Environment.ProcessorCount} logical cores");
        EmitLog("STORAGE", $"KernelStorage mounted at: {Storage.RootDirectory}");
    }

    // ══════════════════════════════════════════════════════════════════════
    //  Spawning
    // ══════════════════════════════════════════════════════════════════════

    public ProcessRecord? SpawnChild(WorkerMode mode) => SpawnChild(mode, "");

    public ProcessRecord? SpawnChild(WorkerMode mode, string workerArgs)
    {
        try
        {
            BinaryPathResolver.LaunchCommand cmd = BinaryPathResolver.ResolveLaunchCommand(mode, Storage.RootDirectory, workerArgs);
            string pipeName = $"zh_ipc_{Guid.NewGuid():N}";
            var psi = new ProcessStartInfo
            {
                FileName = cmd.FileName,
                Arguments = cmd.Arguments,
                WorkingDirectory = cmd.WorkingDirectory,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            psi.EnvironmentVariables["ZH_PIPE"] = pipeName;

            var pipeServer = new NamedPipeServerStream(
                pipeName,
                PipeDirection.InOut,
                1,
                PipeTransmissionMode.Byte,
                PipeOptions.Asynchronous);

            Process? proc = Process.Start(psi);
            if (proc == null)
            {
                pipeServer.Dispose();
                EmitLog("ERROR", $"Process.Start returned null for mode {mode.ToCliArg()}.");
                return null;
            }

            int pid = proc.Id;
            var record = new ProcessRecord(proc, pid, mode, SessionTime, workerArgs)
            {
                PipeName = pipeName,
                PipeServer = pipeServer
            };
            StartNamedPipeServerListener(record, pipeServer);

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

            string argNote = string.IsNullOrEmpty(workerArgs) ? "" : $" | Args={workerArgs}";
            EmitLog("SPAWN", $"[KERNEL] Process.Start() -> PID {pid} | Mode={mode.ToDisplayName()}{argNote}");
            ChildSpawned?.Invoke(record);
            return record;
        }
        catch (Exception ex)
        {
            EmitLog("ERROR", $"[KERNEL] Failed to spawn {mode.ToCliArg()}: {ex.Message}");
            return null;
        }
    }

    /// <summary>Queue many spawns; they are started a few per frame so the UI never stalls.</summary>
    public void QueueSpawns(WorkerMode mode, int count)
    {
        for (int i = 0; i < count; i++)
        {
            _spawnQueue.Enqueue((mode, ""));
        }
        EmitLog("SPAWN", $"[KERNEL] Stress test queued {count} x {mode.ToDisplayName()} spawns ({SpawnsPerFrame}/frame)");
    }

    public void QueueStressMix(int count)
    {
        WorkerMode[] mix = { WorkerMode.Normal, WorkerMode.Slow, WorkerMode.Normal, WorkerMode.Burst, WorkerMode.Error, WorkerMode.IoStorage };
        for (int i = 0; i < count; i++)
        {
            _spawnQueue.Enqueue((mix[i % mix.Length], ""));
        }
        EmitLog("SPAWN", $"[KERNEL] Stress test queued {count} mixed workers ({SpawnsPerFrame}/frame)");
    }

    // ── Lab launchers ────────────────────────────────────────────────────

    /// <summary>Two (or three) processes acquire exclusive file locks in conflicting order -> circular wait.</summary>
    public void StartDeadlockLab(int processes)
    {
        int lab = ++_labCounter;
        processes = Math.Clamp(processes, 2, 4);
        string Res(int k) => $"L{lab}R{k}";
        EmitLog("LOCK", $"[LAB] Deadlock lab #{lab}: {processes} processes, {processes} exclusive file locks, conflicting acquisition order");
        for (int i = 0; i < processes; i++)
        {
            string first = Res(i + 1);
            string second = Res((i + 1) % processes + 1);
            SpawnChild(WorkerMode.Deadlock, $"{first},{second}");
        }
    }

    public void StartProducerConsumerLab()
    {
        string session = $"pc{ParentPid}x{++_labCounter}";
        EmitLog("SYNC", $"[LAB] Producer-consumer session {session}: bounded buffer (5) guarded by named semaphores + mutex");
        SpawnChild(WorkerMode.Producer, session);
        SpawnChild(WorkerMode.Consumer, session);
    }

    /// <summary>Two CPU spinners pinned to core 0 with opposite priorities: the scheduler's share becomes measurable.</summary>
    public void StartPriorityRace()
    {
        ProcessRecord? high = SpawnChild(WorkerMode.Spin);
        ProcessRecord? low = SpawnChild(WorkerMode.Spin);
        if (high == null || low == null)
        {
            return;
        }

        SetCoreAffinity(high.Pid, true);
        SetCoreAffinity(low.Pid, true);
        SetProcessPriority(high.Pid, ProcessPriorityClass.AboveNormal);
        SetProcessPriority(low.Pid, ProcessPriorityClass.BelowNormal);
        _priorityRaces.Add((high.Pid, low.Pid));
        EmitLog("PRIORITY", $"[LAB] Priority race: PID {high.Pid} (AboveNormal) vs PID {low.Pid} (BelowNormal), both pinned to Core 0");
    }

    public void StartOrphanDemo()
    {
        EmitLog("ORPHAN", "[LAB] Orphan demo: worker spawns a grandchild then exits without waiting for it");
        SpawnChild(WorkerMode.OrphanParent);
    }

    // ══════════════════════════════════════════════════════════════════════
    //  Main loop
    // ══════════════════════════════════════════════════════════════════════

    public override void _Process(double delta)
    {
        for (int i = 0; i < SpawnsPerFrame && _spawnQueue.Count > 0; i++)
        {
            (WorkerMode mode, string args) = _spawnQueue.Dequeue();
            SpawnChild(mode, args);
        }

        List<ProcessRecord> activeSnapshot;
        lock (_syncLock)
        {
            activeSnapshot = _records.Values
                .Where(r => r.State is ProcessState.Running or ProcessState.Zombie or ProcessState.Hung or ProcessState.Suspended)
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
                    record.HeldResources.Clear();
                    record.WaitingResource = null;
                    PushIdleSample(record);
                    SetState(record, ProcessState.Zombie);
                    EmitLog("ZOMBIE", $"[KERNEL] PID {record.Pid} exited (HasExited=true) -> ZOMBIE awaiting WaitForExit()");
                    if (AutoReapEnabled)
                    {
                        HarvestZombie(record.Pid);
                    }
                }
                continue;
            }

            if (record.ElapsedSeconds - record.LastTelemetrySampleSeconds >= TelemetrySampleIntervalSeconds)
            {
                record.LastTelemetrySampleSeconds = record.ElapsedSeconds;
                SampleProcessTelemetry(record);
            }

            if (record.ElapsedSeconds > HungThresholdSeconds && record.State == ProcessState.Running &&
                !record.Mode.IsExemptFromHungWatchdog())
            {
                SetState(record, ProcessState.Hung);
                EmitLog("HUNG", $"[KERNEL] ALERT: PID {record.Pid} exceeded {HungThresholdSeconds:F1}s -> HUNG / RUNAWAY");
            }
        }

        Scheduler.Step(this, delta);

        _treeScanTimer -= delta;
        if (_treeScanTimer <= 0)
        {
            _treeScanTimer = TreeScanIntervalSeconds;
            Tree.Update(GetAllRecords(), SessionTime);
        }

        _coreSampleTimer -= delta;
        if (_coreSampleTimer <= 0)
        {
            _coreSampleTimer = CoreSampleIntervalSeconds;
            CoreLoad.Sample();
        }

        UpdateDeadlockAnalysis();
        CheckPriorityRaces();
    }

    private void SetState(ProcessRecord record, ProcessState next, bool raiseEvents = true)
    {
        ProcessState prev = record.State;
        if (prev == next)
        {
            return;
        }

        record.State = next;
        record.History.Add(new StateChange(SessionTime, next));
        if (next is ProcessState.Exited or ProcessState.Terminated)
        {
            record.EndSessionTime = SessionTime;
        }

        if (raiseEvents)
        {
            ChildStateChanged?.Invoke(record, prev);
        }
    }

    private void UpdateDeadlockAnalysis()
    {
        DeadlockReport report = DeadlockMonitor.Analyze(GetAllRecords());
        Deadlock = report;

        string signature = report.Signature;
        if (signature != _lastDeadlockSignature)
        {
            _lastDeadlockSignature = signature;
            if (report.HasCycle)
            {
                EmitLog("DEADLOCK", $"[KERNEL] DEADLOCK DETECTED (circular wait): {report.Describe()}");
                DeadlockDetected?.Invoke(report);
            }
        }
    }

    private void CheckPriorityRaces()
    {
        for (int i = _priorityRaces.Count - 1; i >= 0; i--)
        {
            (int highPid, int lowPid) = _priorityRaces[i];
            ProcessRecord? high = GetRecord(highPid);
            ProcessRecord? low = GetRecord(lowPid);
            if (high == null || low == null)
            {
                _priorityRaces.RemoveAt(i);
                continue;
            }

            if (high.IsLive || low.IsLive)
            {
                continue;
            }

            _priorityRaces.RemoveAt(i);
            double ratio = low.WorkUnits > 0 ? (double)high.WorkUnits / low.WorkUnits : double.PositiveInfinity;
            string ratioText = double.IsInfinity(ratio) ? "∞" : $"{ratio:F1}x";
            EmitLog("PRIORITY", $"[LAB] Priority race result on Core 0: AboveNormal PID {highPid} = {high.WorkUnits} units, " +
                                $"BelowNormal PID {lowPid} = {low.WorkUnits} units -> {ratioText} CPU share");
        }
    }

    // ══════════════════════════════════════════════════════════════════════
    //  Scheduler, affinity, suspend, IPC
    // ══════════════════════════════════════════════════════════════════════

    public bool SetProcessPriority(int pid, ProcessPriorityClass priority)
    {
        ProcessRecord? record = GetRecord(pid);
        if (record == null || record.IsHandleDisposed || SafeCheckHasExited(record.Process))
        {
            return false;
        }

        try
        {
            record.Process.PriorityClass = priority;
            record.PriorityLabel = priority.ToString();
            EmitLog("PRIORITY", $"[KERNEL] PID {pid} OS PriorityClass -> {priority}");
            return true;
        }
        catch (Exception ex)
        {
            EmitLog("ERROR", $"[KERNEL] Failed to set priority for PID {pid}: {ex.Message}");
            return false;
        }
    }

    public bool SetCoreAffinity(int pid, bool pinToCoreZero)
    {
        ProcessRecord? record = GetRecord(pid);
        if (record == null || record.IsHandleDisposed || SafeCheckHasExited(record.Process))
        {
            return false;
        }

        if (!OperatingSystem.IsWindows() && !OperatingSystem.IsLinux())
        {
            EmitLog("ERROR", "[KERNEL] ProcessorAffinity is supported on Windows/Linux only.");
            return false;
        }

        try
        {
            if (pinToCoreZero)
            {
                record.Process.ProcessorAffinity = (nint)1;
                record.IsCorePinned = true;
                EmitLog("PRIORITY", $"[KERNEL] PID {pid} CPU Affinity pinned to Core 0 (mask=0x1)");
            }
            else
            {
                int cpuCount = Math.Clamp(System.Environment.ProcessorCount, 1, 62);
                nint allCoresMask = (nint)((1L << cpuCount) - 1);
                record.Process.ProcessorAffinity = allCoresMask;
                record.IsCorePinned = false;
                EmitLog("PRIORITY", $"[KERNEL] PID {pid} CPU Affinity restored to All Cores ({cpuCount} logical)");
            }
            return true;
        }
        catch (Exception ex)
        {
            EmitLog("ERROR", $"[KERNEL] Failed to set CPU affinity for PID {pid}: {ex.Message}");
            return false;
        }
    }

    /// <summary>Freeze every thread of the process (and its live descendants) at the OS level.</summary>
    public bool SuspendProcess(int pid)
    {
        ProcessRecord? record = GetRecord(pid);
        if (record == null || record.IsHandleDisposed || record.State is not (ProcessState.Running or ProcessState.Hung))
        {
            return false;
        }

        if (!NativeOs.SuspendProcess(pid))
        {
            EmitLog("ERROR", $"[KERNEL] Failed to suspend PID {pid}");
            return false;
        }

        int frozenKids = 0;
        foreach (DescendantInfo d in Tree.DescendantsOf(pid).Where(d => d.Alive))
        {
            if (NativeOs.SuspendProcess(d.Pid))
            {
                frozenKids++;
            }
        }

        _stateBeforeSuspend[pid] = record.State;
        SetState(record, ProcessState.Suspended);
        string api = OperatingSystem.IsWindows() ? "NtSuspendProcess" : "SIGSTOP";
        EmitLog("SUSPEND", $"[KERNEL] PID {pid} SUSPENDED via {api} (all threads frozen{(frozenKids > 0 ? $", +{frozenKids} descendant(s)" : "")})");
        return true;
    }

    public bool ResumeProcess(int pid)
    {
        ProcessRecord? record = GetRecord(pid);
        if (record == null || record.IsHandleDisposed || record.State != ProcessState.Suspended)
        {
            return false;
        }

        if (!NativeOs.ResumeProcess(pid))
        {
            EmitLog("ERROR", $"[KERNEL] Failed to resume PID {pid}");
            return false;
        }

        foreach (DescendantInfo d in Tree.DescendantsOf(pid).Where(d => d.Alive))
        {
            NativeOs.ResumeProcess(d.Pid);
        }

        ProcessState restore = _stateBeforeSuspend.TryGetValue(pid, out ProcessState s) ? s : ProcessState.Running;
        _stateBeforeSuspend.Remove(pid);
        SetState(record, restore);
        string api = OperatingSystem.IsWindows() ? "NtResumeProcess" : "SIGCONT";
        EmitLog("SUSPEND", $"[KERNEL] PID {pid} RESUMED via {api} -> {restore.ToString().ToUpperInvariant()}");
        return true;
    }

    /// <summary>Write a command line into the child's STDIN pipe (two-way IPC).</summary>
    public bool SendCommand(int pid, string command)
    {
        ProcessRecord? record = GetRecord(pid);
        if (record == null || record.IsHandleDisposed || !record.IsLive || string.IsNullOrWhiteSpace(command))
        {
            return false;
        }

        try
        {
            record.Process.StandardInput.WriteLine(command.Trim());
            record.Process.StandardInput.Flush();
            EmitLog("IPC", $"[KERNEL] -> PID {pid} STDIN: \"{command.Trim()}\"" +
                           (record.State == ProcessState.Suspended ? " (queued in pipe: process is suspended)" : ""));
            return true;
        }
        catch (Exception ex)
        {
            EmitLog("ERROR", $"[KERNEL] Failed to write STDIN of PID {pid}: {ex.Message}");
            return false;
        }
    }

    // ══════════════════════════════════════════════════════════════════════
    //  Storage
    // ══════════════════════════════════════════════════════════════════════

    public string? DumpProcessSnapshot(int pid)
    {
        ProcessRecord? record = GetRecord(pid);
        if (record == null)
        {
            return null;
        }

        try
        {
            string path = Storage.DumpProcessControlBlock(record);
            EmitLog("STORAGE", $"[STORAGE] PCB snapshot saved -> {System.IO.Path.GetFileName(path)}");
            return path;
        }
        catch (Exception ex)
        {
            EmitLog("ERROR", $"[STORAGE] Failed to dump PCB for PID {pid}: {ex.Message}");
            return null;
        }
    }

    public int DumpAllProcessSnapshots()
    {
        IReadOnlyList<ProcessRecord> all = GetAllRecords();
        int count = 0;
        foreach (ProcessRecord record in all)
        {
            try
            {
                Storage.DumpProcessControlBlock(record);
                count++;
            }
            catch
            {
                // Continue dumping remaining records.
            }
        }
        EmitLog("STORAGE", $"[STORAGE] Dumped {count} PCB snapshot(s) into KernelStorage/process_dumps/");
        return count;
    }

    public int PurgeKernelStorage()
    {
        int removed = Storage.PurgeTransientArtifacts();
        EmitLog("STORAGE", $"[STORAGE] Purged {removed} transient file(s) from KernelStorage.");
        return removed;
    }

    // ══════════════════════════════════════════════════════════════════════
    //  Reaping & termination
    // ══════════════════════════════════════════════════════════════════════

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
            record.CloseJobAndPipe();
            record.Process.Dispose();
            record.IsHandleDisposed = true;
            record.EndReason ??= "reaped";

            SetState(record, ProcessState.Exited, raiseEvents: false);

            string statusLabel = exitCode == 0 ? "OK" : "ERROR";
            EmitLog("REAP", $"[KERNEL] Reaped PID {pid} | ExitCode: {exitCode} ({statusLabel})");
            ChildStateChanged?.Invoke(record, ProcessState.Zombie);
            ChildReaped?.Invoke(record);
            return true;
        }
        catch (Exception ex)
        {
            EmitLog("ERROR", $"[KERNEL] Failed to harvest PID {pid}: {ex.Message}");
            return false;
        }
    }

    public bool TerminateProcessTree(int pid) => TerminateProcessTree(pid, null);

    public bool TerminateProcessTree(int pid, string? reason)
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
            List<DescendantInfo> treeMembers = Tree.DescendantsOf(pid).Where(d => d.Alive && !d.IsOrphan).ToList();

            if (!SafeCheckHasExited(record.Process))
            {
                record.Process.Kill(entireProcessTree: true);
            }

            ProcessState prev = record.State;
            record.HasExited = true;
            record.ExitTimeUtc = DateTime.UtcNow;
            record.CloseJobAndPipe();
            record.Process.Dispose();
            record.IsHandleDisposed = true;
            record.HeldResources.Clear();
            record.WaitingResource = null;
            record.EndReason = reason ?? "killed (process tree)";
            _stateBeforeSuspend.Remove(pid);

            foreach (DescendantInfo d in treeMembers)
            {
                Tree.MarkEnded(d.Pid, $"killed with tree of PID {pid}", SessionTime);
            }

            SetState(record, ProcessState.Terminated, raiseEvents: false);

            string kids = treeMembers.Count > 0 ? $" (+{treeMembers.Count} descendant(s): {string.Join(", ", treeMembers.Select(d => d.Pid))})" : "";
            EmitLog("KILL", $"[KERNEL] SIGKILL sent to Process Tree rooted at PID {pid}{kids}{(reason != null ? $" | {reason}" : "")}");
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

    /// <summary>Break the circular wait by killing one victim (the youngest process on the cycle).</summary>
    public int? ResolveDeadlock()
    {
        DeadlockReport report = Deadlock;
        if (!report.HasCycle)
        {
            return null;
        }

        ProcessRecord? victim = report.CyclePids
            .Select(GetRecord)
            .Where(r => r != null)
            .OrderByDescending(r => r!.SpawnSessionTime)
            .FirstOrDefault();
        if (victim == null)
        {
            return null;
        }

        EmitLog("DEADLOCK", $"[KERNEL] Recovery: selecting PID {victim.Pid} as deadlock victim (youngest on cycle); its locks are released by the OS on kill");
        TerminateProcessTree(victim.Pid, "deadlock victim");
        return victim.Pid;
    }

    /// <summary>The observatory acts as a subreaper: terminate orphans its workers abandoned.</summary>
    public int ReapOrphans()
    {
        int killed = 0;
        foreach (DescendantInfo orphan in Tree.AliveOrphans().ToList())
        {
            if (KillOsProcess(orphan.Pid))
            {
                Tree.MarkEnded(orphan.Pid, "orphan adopted & terminated by observatory", SessionTime);
                killed++;
            }
        }
        EmitLog("ORPHAN", $"[KERNEL] Subreaper sweep terminated {killed} orphan(s)");
        return killed;
    }

    /// <summary>
    /// Kill every tracked process tree and every known descendant (orphans included).
    /// This is the exact routine _ExitTree runs, exposed so Lab Mode can audit it live.
    /// </summary>
    public (int Trees, int Descendants) ShutdownAllProcesses(bool raiseEvents)
    {
        _spawnQueue.Clear();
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

            ProcessState prev = record.State;
            bool wasLive = false;
            try
            {
                if (!SafeCheckHasExited(record.Process))
                {
                    record.Process.Kill(entireProcessTree: true);
                    terminatedCount++;
                    wasLive = true;
                }
                else if (raiseEvents)
                {
                    record.Process.WaitForExit();
                    record.ExitCode = record.Process.ExitCode;
                }
            }
            catch
            {
                // Best-effort cleanup.
            }
            finally
            {
                try
                {
                    record.CloseJobAndPipe();
                    record.Process.Dispose();
                }
                catch
                {
                    // Ignore disposal errors.
                }
                record.IsHandleDisposed = true;
                record.HasExited = true;
                record.HeldResources.Clear();
                record.WaitingResource = null;
            }

            if (raiseEvents)
            {
                record.EndReason = wasLive ? "killed by shutdown sweep" : "reaped by shutdown sweep";
                SetState(record, wasLive ? ProcessState.Terminated : ProcessState.Exited, raiseEvents: false);
                ChildStateChanged?.Invoke(record, prev);
            }
        }

        int descendantsKilled = 0;
        foreach (DescendantInfo d in Tree.Descendants.Where(d => d.Alive).ToList())
        {
            if (KillOsProcess(d.Pid))
            {
                descendantsKilled++;
            }
            if (raiseEvents)
            {
                Tree.MarkEnded(d.Pid, "killed by shutdown sweep", SessionTime);
            }
        }

        if (raiseEvents)
        {
            EmitLog("KILL", $"[KERNEL] Shutdown sweep: terminated {terminatedCount} tree(s) and {descendantsKilled} stray descendant(s)");
        }

        return (terminatedCount, descendantsKilled);
    }

    private static bool KillOsProcess(int pid)
    {
        try
        {
            using Process p = Process.GetProcessById(pid);
            p.Kill(entireProcessTree: true);
            return true;
        }
        catch
        {
            return false;
        }
    }

    // ══════════════════════════════════════════════════════════════════════
    //  Queries
    // ══════════════════════════════════════════════════════════════════════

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

    public int SuspendedCount
    {
        get
        {
            lock (_syncLock)
            {
                return _records.Values.Count(r => r.State == ProcessState.Suspended);
            }
        }
    }

    public LabRunner? ActiveLabRunner { get; set; }
    public string? LastReportPath { get; private set; }

    public bool KillDescendant(int pid)
    {
        try
        {
            using Process proc = Process.GetProcessById(pid);
            if (!proc.HasExited)
            {
                proc.Kill(entireProcessTree: true);
            }
            EmitLog("KILL", $"[KERNEL] SIGKILL sent to descendant/grandchild PID {pid} (entireProcessTree: true)");
            return true;
        }
        catch (Exception ex)
        {
            EmitLog("ERROR", $"[KERNEL] Failed to kill descendant PID {pid}: {ex.Message}");
            return false;
        }
    }

    // ── Bidirectional Named-Pipe IPC & Windows Job Object Quotas ────────

    private void StartNamedPipeServerListener(ProcessRecord record, NamedPipeServerStream server)
    {
        int pid = record.Pid;
        _ = Task.Run(async () =>
        {
            try
            {
                using var cts = new System.Threading.CancellationTokenSource(TimeSpan.FromSeconds(8));
                await server.WaitForConnectionAsync(cts.Token).ConfigureAwait(false);
                record.PipeWriter = new StreamWriter(server, Encoding.UTF8) { AutoFlush = true };
                record.PipeConnected = true;

                using var reader = new StreamReader(server, Encoding.UTF8);
                while (server.IsConnected)
                {
                    string? line = await reader.ReadLineAsync().ConfigureAwait(false);
                    if (line == null)
                    {
                        break;
                    }
                    Callable.From<int, string>(OnChildPipeRx).CallDeferred(pid, line);
                }
            }
            catch
            {
                // Process exited or pipe closed before connection.
            }
            finally
            {
                record.PipeConnected = false;
            }
        });
    }

    private void OnChildPipeRx(int pid, string packet)
    {
        ProcessRecord? record = GetRecord(pid);
        if (record == null)
        {
            return;
        }

        string formatted = $"[PIPE Rx] {packet}";
        record.StdoutBuffer.Add(formatted);
        EmitLog("IPC", $"[PIPE Rx <- PID {pid}] {packet}");
        ChildPipePacket?.Invoke(pid, packet, false);
        ChildStdoutReceived?.Invoke(pid, formatted);
    }

    public bool SendPipeCommand(int pid, string command)
    {
        ProcessRecord? record = GetRecord(pid);
        if (record == null || record.IsHandleDisposed || SafeCheckHasExited(record.Process))
        {
            return false;
        }

        try
        {
            if (record.PipeConnected && record.PipeWriter != null)
            {
                record.PipeWriter.WriteLine(command);
                record.PipeWriter.Flush();
                EmitLog("IPC", $"[PIPE Tx -> PID {pid}] {command}");
                ChildPipePacket?.Invoke(pid, command, true);
                return true;
            }

            // Fallback to STDIN if pipe hasn't finished connecting yet.
            record.Process.StandardInput.WriteLine(command);
            record.Process.StandardInput.Flush();
            EmitLog("IPC", $"[STDIN Tx -> PID {pid}] {command}");
            ChildPipePacket?.Invoke(pid, command, true);
            return true;
        }
        catch (Exception ex)
        {
            EmitLog("ERROR", $"[PIPE] Failed to send '{command}' to PID {pid}: {ex.Message}");
            return false;
        }
    }

    public bool ApplyProcessQuota(int pid, int? memoryCapMb, int? cpuCapPercent)
    {
        ProcessRecord? record = GetRecord(pid);
        if (record == null || record.IsHandleDisposed || SafeCheckHasExited(record.Process))
        {
            return false;
        }

        string error;
        if (record.JobHandle == IntPtr.Zero)
        {
            IntPtr hJob = NativeOs.CreateAndAssignQuotaJob(pid, memoryCapMb, cpuCapPercent, out error);
            if (hJob == IntPtr.Zero)
            {
                EmitLog("ERROR", $"[QUOTA] PID {pid}: {error}");
                return false;
            }
            record.JobHandle = hJob;
        }
        else if (!NativeOs.UpdateJobQuotas(record.JobHandle, memoryCapMb, cpuCapPercent, out error))
        {
            EmitLog("ERROR", $"[QUOTA] PID {pid}: {error}");
            return false;
        }

        record.MemoryQuotaMb = memoryCapMb;
        record.CpuQuotaPercent = cpuCapPercent;
        string ramText = memoryCapMb.HasValue ? $"{memoryCapMb}MB RAM" : "unbounded RAM";
        string cpuText = cpuCapPercent.HasValue ? $"{cpuCapPercent}% CPU" : "unbounded CPU";
        EmitLog("PRIORITY", $"[JOB-OBJECT] PID {pid} hard quota active -> {ramText}, {cpuText}");
        return true;
    }

    public static string GetRawOsProcessTable()
    {
        try
        {
            bool isWin = OperatingSystem.IsWindows();
            var psi = new ProcessStartInfo
            {
                FileName = isWin ? "tasklist" : "ps",
                Arguments = isWin
                    ? "/FI \"IMAGENAME eq ChildWorker.exe\" /V"
                    : "-C ChildWorker -o pid,ppid,ni,pcpu,rss,stat,comm",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };

            using Process? p = Process.Start(psi);
            if (p == null)
            {
                return "Failed to launch OS process table query.";
            }

            string output = p.StandardOutput.ReadToEnd();
            string err = p.StandardError.ReadToEnd();
            p.WaitForExit(3000);
            return string.IsNullOrWhiteSpace(output) ? err : output;
        }
        catch (Exception ex)
        {
            return $"OS table query failed: {ex.Message}";
        }
    }

    public string? ExportSessionHtmlReport()
    {
        try
        {
            string path = ReportGenerator.Generate(this, ActiveLabRunner);
            LastReportPath = path;
            EmitLog("STORAGE", $"[REPORT] HTML session report saved -> {System.IO.Path.GetFileName(path)}");
            return path;
        }
        catch (Exception ex)
        {
            EmitLog("ERROR", $"[REPORT] Failed to export HTML report: {ex.Message}");
            return null;
        }
    }

    public override void _ExitTree()
    {
        (int trees, int descendants) = ShutdownAllProcesses(raiseEvents: false);
        Storage.AppendAuditLog("SHUTDOWN", $"_ExitTree zero-orphan cleanup terminated {trees} active process tree(s) and {descendants} stray descendant(s).");

        try
        {
            string reportPath = ReportGenerator.Generate(this, ActiveLabRunner);
            LastReportPath = reportPath;
            Storage.AppendAuditLog("REPORT", $"Session-end HTML report written to {reportPath}");
            GD.Print($"[KERNEL _ExitTree] Session HTML report saved: {reportPath}");
        }
        catch (Exception ex)
        {
            GD.PrintErr($"[KERNEL _ExitTree] Failed to generate HTML report: {ex.Message}");
        }

        GD.Print($"[KERNEL _ExitTree] Zero-orphan shutdown complete. Force-terminated {trees} active process tree(s), {descendants} stray descendant(s).");
        base._ExitTree();
    }

    // ══════════════════════════════════════════════════════════════════════
    //  Child output
    // ══════════════════════════════════════════════════════════════════════

    private void OnChildStdout(int pid, string line)
    {
        ProcessRecord? record = GetRecord(pid);
        if (record == null)
        {
            return;
        }

        if (line.StartsWith("@@", StringComparison.Ordinal))
        {
            HandleTelemetryLine(record, line[2..]);
            return;
        }

        record.StdoutBuffer.Add(line);
        EmitLog("IPC", line);
        ChildStdoutReceived?.Invoke(pid, line);
    }

    private void HandleTelemetryLine(ProcessRecord record, string payload)
    {
        string[] parts = payload.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0)
        {
            return;
        }

        switch (parts[0])
        {
            case "CHILD" when parts.Length > 1 && int.TryParse(parts[1], out int childPid):
                Tree.Announce(childPid, record.Pid, record.Pid, 1, SessionTime);
                break;
            case "LOCK" when parts.Length > 2:
                string res = parts[2];
                switch (parts[1])
                {
                    case "HOLD":
                        record.HeldResources.Add(res);
                        if (record.WaitingResource == res)
                        {
                            record.WaitingResource = null;
                        }
                        EmitLog("LOCK", $"[LOCK] {res} -> assigned to PID {record.Pid}");
                        break;
                    case "WAIT":
                        record.WaitingResource = res;
                        EmitLog("LOCK", $"[LOCK] PID {record.Pid} requests {res} (held elsewhere) -> blocked");
                        break;
                    case "FREE":
                        record.HeldResources.Remove(res);
                        break;
                }
                break;
            case "BUF" when parts.Length > 1:
                string[] frac = parts[1].Split('/');
                if (frac.Length == 2 && int.TryParse(frac[0], out int count) && int.TryParse(frac[1], out int cap))
                {
                    record.BufferCount = count;
                    record.BufferCapacity = cap;
                    record.BufferUpdatedAt = DateTime.UtcNow;
                }
                break;
            case "MEM" when parts.Length > 1 && long.TryParse(parts[1], out long mb):
                record.ReportedHeapMb = mb;
                break;
            case "WORK" when parts.Length > 1 && long.TryParse(parts[1], out long units):
                record.WorkUnits = units;
                break;
        }

        ChildStdoutReceived?.Invoke(record.Pid, "@@" + payload);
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
        Storage?.AppendAuditLog(category, message);
        lock (_sessionEvents)
        {
            _sessionEvents.Add(new SessionEvent(SessionTime, DateTime.Now, category, message));
            if (_sessionEvents.Count > SessionEventCapacity)
            {
                _sessionEvents.RemoveRange(0, _sessionEvents.Count - SessionEventCapacity);
            }
        }
        KernelLogEmitted?.Invoke(category, message);
    }

    /// <summary>Public entry so other subsystems (Lab Mode, report) log through the same audit trail.</summary>
    public void Log(string category, string message) => EmitLog(category, message);

    // ══════════════════════════════════════════════════════════════════════
    //  Telemetry
    // ══════════════════════════════════════════════════════════════════════

    private static void SampleProcessTelemetry(ProcessRecord record)
    {
        try
        {
            Process p = record.Process;
            p.Refresh();
            record.WorkingSetBytes = p.WorkingSet64;
            record.PeakWorkingSetBytes = Math.Max(record.PeakWorkingSetBytes, record.WorkingSetBytes);
            record.ThreadCount = p.Threads.Count;
            record.HandleCount = p.HandleCount;
            TimeSpan cpu = p.TotalProcessorTime;
            DateTime now = DateTime.UtcNow;
            double wall = (now - record.LastCpuSampleWallUtc).TotalSeconds;
            if (wall > 0.05)
            {
                // Percent of ONE logical core (top/htop convention): a single busy thread = 100%.
                record.CpuPercent = Math.Max(0, (cpu - record.LastCpuSampleTime).TotalSeconds / wall * 100.0);
                record.LastCpuSampleTime = cpu;
                record.LastCpuSampleWallUtc = now;
            }
            record.TotalCpuTime = cpu;

            if (record.State == ProcessState.Suspended)
            {
                record.CpuPercent = 0;
            }

            ProcessRecord.PushSample(record.CpuHistory, (float)record.CpuPercent);
            ProcessRecord.PushSample(record.MemoryHistory, (float)record.WorkingSetMb);
            record.TelemetryVersion++;
        }
        catch
        {
            // Process may exit mid-sample.
        }
    }

    private static void PushIdleSample(ProcessRecord record)
    {
        record.CpuPercent = 0;
        ProcessRecord.PushSample(record.CpuHistory, 0f);
        ProcessRecord.PushSample(record.MemoryHistory, (float)record.WorkingSetMb);
        record.TelemetryVersion++;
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
}
