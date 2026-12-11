using Godot;

namespace ZombieHunterObservatory.Core;

public enum LabStatus
{
    Pending,
    Running,
    Pass,
    Fail
}

public sealed class LabScenario
{
    public string Title { get; init; } = "";
    public string Description { get; init; } = "";
    public LabStatus Status { get; set; } = LabStatus.Pending;
    public List<string> Evidence { get; } = new();
    public DateTime? FinishedAt { get; set; }
}

/// <summary>
/// Guided Lab Mode: runs the four evaluation scenarios end-to-end and proves each one
/// against the real OS process table (not just the observatory's own bookkeeping).
/// </summary>
public partial class LabRunner : Node
{
    private ProcessSupervisor _supervisor = null!;

    public List<LabScenario> Scenarios { get; } = new()
    {
        new LabScenario
        {
            Title = "1 · OS process table verification",
            Description = "Spawn 4 workers (2N+1S+1E); confirm every PID exists in the OS process table, then disappears after reaping."
        },
        new LabScenario
        {
            Title = "2 · Exit code accuracy",
            Description = "Spawn Normal + Fault; harvest both with WaitForExit(); exit codes must be exactly 0 and 1."
        },
        new LabScenario
        {
            Title = "3 · Runaway process-tree kill",
            Description = "Spawn Hung worker; wait for its sub-child and the >6s HUNG flag; Kill(entireProcessTree) must remove both PIDs from the OS."
        },
        new LabScenario
        {
            Title = "4 · Zero-orphan shutdown audit",
            Description = "Spawn 1H+2N, then run the exact _ExitTree cleanup routine; no tracked PID or descendant may survive. (Stops all tracked processes.)"
        }
    };

    public bool IsRunning { get; private set; }
    public DateTime? LastRunAt { get; private set; }
    public event Action? Changed;

    public void Initialize(ProcessSupervisor supervisor) => _supervisor = supervisor;

    public async void RunAll()
    {
        if (IsRunning)
        {
            return;
        }

        IsRunning = true;
        LastRunAt = DateTime.Now;
        foreach (LabScenario s in Scenarios)
        {
            s.Status = LabStatus.Pending;
            s.Evidence.Clear();
            s.FinishedAt = null;
        }
        Changed?.Invoke();
        _supervisor.Log("LAB", "[LAB] Guided Lab Mode started: 4 scenarios with OS process-table verification");

        try
        {
            await Run(Scenarios[0], ScenarioProcessTable);
            await Run(Scenarios[1], ScenarioExitCodes);
            await Run(Scenarios[2], ScenarioRunawayKill);
            await Run(Scenarios[3], ScenarioZeroOrphan);
        }
        finally
        {
            IsRunning = false;
            int passed = Scenarios.Count(s => s.Status == LabStatus.Pass);
            _supervisor.Log("LAB", $"[LAB] Lab Mode complete: {passed}/{Scenarios.Count} PASS");
            Changed?.Invoke();
        }
    }

    private async Task Run(LabScenario scenario, Func<LabScenario, Task<bool>> body)
    {
        scenario.Status = LabStatus.Running;
        Changed?.Invoke();
        bool pass;
        try
        {
            pass = await body(scenario);
        }
        catch (Exception ex)
        {
            Evidence(scenario, $"Exception: {ex.Message}");
            pass = false;
        }

        scenario.Status = pass ? LabStatus.Pass : LabStatus.Fail;
        scenario.FinishedAt = DateTime.Now;
        _supervisor.Log("LAB", $"[LAB] {scenario.Title}: {(pass ? "PASS" : "FAIL")}");
        Changed?.Invoke();
        await Delay(0.8);
    }

    // ── Scenarios ───────────────────────────────────────────────────────

    private async Task<bool> ScenarioProcessTable(LabScenario s)
    {
        var spawned = new List<ProcessRecord?>
        {
            _supervisor.SpawnChild(WorkerMode.Normal),
            _supervisor.SpawnChild(WorkerMode.Normal),
            _supervisor.SpawnChild(WorkerMode.Slow),
            _supervisor.SpawnChild(WorkerMode.Error)
        };
        if (spawned.Any(r => r == null))
        {
            Evidence(s, "Spawn failed");
            return false;
        }

        List<ProcessRecord> records = spawned.Select(r => r!).ToList();
        await Delay(0.6);

        Dictionary<int, OsProcessInfo> table = OsTable();
        bool allPresent = true;
        foreach (ProcessRecord r in records)
        {
            bool present = table.TryGetValue(r.Pid, out OsProcessInfo info);
            allPresent &= present;
            Evidence(s, present
                ? $"PID {r.Pid} found in OS table as '{info.Name}' (parent PID {info.ParentPid}{(info.ParentPid == _supervisor.ParentPid ? " = observatory" : "")})"
                : $"PID {r.Pid} MISSING from OS table");
        }

        bool exited = await WaitUntil(() => records.All(r => !r.IsLive), 12);
        Evidence(s, exited ? "All 4 workers exited -> ZOMBIE (exit status not yet collected)" : "Timeout waiting for workers to exit");
        foreach (ProcessRecord r in records)
        {
            _supervisor.HarvestZombie(r.Pid);
        }
        await Delay(0.5);

        table = OsTable();
        bool allGone = records.All(r => !table.ContainsKey(r.Pid));
        Evidence(s, allGone ? "After WaitForExit(): all 4 PIDs absent from OS table" : "Some PIDs still present after reaping");
        return allPresent && exited && allGone;
    }

    private async Task<bool> ScenarioExitCodes(LabScenario s)
    {
        ProcessRecord? ok = _supervisor.SpawnChild(WorkerMode.Normal);
        ProcessRecord? fault = _supervisor.SpawnChild(WorkerMode.Error);
        if (ok == null || fault == null)
        {
            Evidence(s, "Spawn failed");
            return false;
        }

        bool zombies = await WaitUntil(() => ok.State == ProcessState.Zombie && fault.State == ProcessState.Zombie, 10);
        Evidence(s, zombies ? $"PID {ok.Pid} and PID {fault.Pid} reached ZOMBIE" : "Timeout waiting for ZOMBIE state");

        _supervisor.HarvestZombie(ok.Pid);
        _supervisor.HarvestZombie(fault.Pid);
        Evidence(s, $"Normal PID {ok.Pid} ExitCode = {ok.ExitCode?.ToString() ?? "null"} (expected 0)");
        Evidence(s, $"Fault  PID {fault.Pid} ExitCode = {fault.ExitCode?.ToString() ?? "null"} (expected 1)");
        return zombies && ok.ExitCode == 0 && fault.ExitCode == 1;
    }

    private async Task<bool> ScenarioRunawayKill(LabScenario s)
    {
        ProcessRecord? hang = _supervisor.SpawnChild(WorkerMode.Hang);
        if (hang == null)
        {
            Evidence(s, "Spawn failed");
            return false;
        }

        bool hasChild = await WaitUntil(() => _supervisor.Tree.DescendantsOf(hang.Pid).Any(d => d.Alive), 4);
        List<int> subPids = _supervisor.Tree.DescendantsOf(hang.Pid).Where(d => d.Alive).Select(d => d.Pid).ToList();
        Evidence(s, hasChild ? $"Hung PID {hang.Pid} spawned sub-child PID(s): {string.Join(", ", subPids)}" : "No sub-child observed");

        bool hung = await WaitUntil(() => hang.State == ProcessState.Hung, 9);
        Evidence(s, hung ? $"PID {hang.Pid} flagged HUNG after {hang.ElapsedSeconds:F1}s (> {ProcessSupervisor.HungThresholdSeconds:F1}s)" : "Watchdog never flagged HUNG");

        var tree = new List<int> { hang.Pid };
        tree.AddRange(subPids);
        Dictionary<int, OsProcessInfo> before = OsTable();
        Evidence(s, $"Before kill: {tree.Count(before.ContainsKey)}/{tree.Count} tree PIDs alive in OS table");

        _supervisor.TerminateProcessTree(hang.Pid);
        await Delay(0.8);

        Dictionary<int, OsProcessInfo> after = OsTable();
        List<int> survivors = tree.Where(after.ContainsKey).ToList();
        Evidence(s, survivors.Count == 0
            ? $"After Kill(entireProcessTree:true): all {tree.Count} PIDs gone from OS table"
            : $"Survivors: {string.Join(", ", survivors)}");
        return hasChild && hung && survivors.Count == 0;
    }

    private async Task<bool> ScenarioZeroOrphan(LabScenario s)
    {
        ProcessRecord? hang = _supervisor.SpawnChild(WorkerMode.Hang);
        _supervisor.SpawnChild(WorkerMode.Normal);
        _supervisor.SpawnChild(WorkerMode.Normal);
        if (hang != null)
        {
            await WaitUntil(() => _supervisor.Tree.DescendantsOf(hang.Pid).Any(d => d.Alive), 4);
        }
        await Delay(0.5);

        var tracked = new HashSet<int>();
        foreach (ProcessRecord r in _supervisor.GetAllRecords().Where(r => !r.IsHandleDisposed))
        {
            tracked.Add(r.Pid);
        }
        foreach (DescendantInfo d in _supervisor.Tree.Descendants.Where(d => d.Alive))
        {
            tracked.Add(d.Pid);
        }

        Dictionary<int, OsProcessInfo> before = OsTable();
        Evidence(s, $"Before sweep: {tracked.Count(before.ContainsKey)} tracked PIDs alive (children + descendants)");

        (int trees, int strays) = _supervisor.ShutdownAllProcesses(raiseEvents: true);
        Evidence(s, $"_ExitTree routine: killed {trees} tree(s) + {strays} stray descendant(s)");
        await Delay(0.8);

        Dictionary<int, OsProcessInfo> after = OsTable();
        List<int> survivors = tracked.Where(after.ContainsKey).ToList();
        int strayWorkers = after.Values.Count(p => p.Name.Equals("ChildWorker", StringComparison.OrdinalIgnoreCase) && tracked.Contains(p.Pid));
        Evidence(s, survivors.Count == 0
            ? $"After sweep: 0 of {tracked.Count} tracked PIDs survive -> 0 orphans"
            : $"Survivors: {string.Join(", ", survivors)}");
        Evidence(s, $"ChildWorker processes from this session still running: {strayWorkers}");
        return survivors.Count == 0;
    }

    // ── Helpers ─────────────────────────────────────────────────────────

    private void Evidence(LabScenario s, string line)
    {
        s.Evidence.Add(line);
        Changed?.Invoke();
    }

    private static Dictionary<int, OsProcessInfo> OsTable()
    {
        var map = new Dictionary<int, OsProcessInfo>();
        foreach (OsProcessInfo p in NativeOs.SnapshotProcesses())
        {
            map[p.Pid] = p;
        }
        return map;
    }

    private async Task Delay(double seconds)
    {
        await ToSignal(GetTree().CreateTimer(seconds), SceneTreeTimer.SignalName.Timeout);
    }

    private async Task<bool> WaitUntil(Func<bool> condition, double timeoutSeconds)
    {
        double waited = 0;
        while (!condition())
        {
            if (waited >= timeoutSeconds)
            {
                return false;
            }
            await Delay(0.1);
            waited += 0.1;
        }
        return true;
    }
}
