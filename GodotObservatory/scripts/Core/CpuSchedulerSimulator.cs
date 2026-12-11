namespace ZombieHunterObservatory.Core;

public enum SchedulerPolicy
{
    OsDefault,
    RoundRobin,
    PriorityPreemptive,
    ShortestJobFirst
}

public static class SchedulerPolicyExtensions
{
    public static string ToDisplayName(this SchedulerPolicy policy) => policy switch
    {
        SchedulerPolicy.OsDefault => "OS Default",
        SchedulerPolicy.RoundRobin => "Round-Robin (1.0s)",
        SchedulerPolicy.PriorityPreemptive => "Priority Preemptive",
        SchedulerPolicy.ShortestJobFirst => "Shortest Job First",
        _ => "OS Default"
    };
}

/// <summary>
/// Live CPU scheduler policy engine driving real OS Suspend/Resume & Core Affinity across active ChildWorkers.
/// Tracks context switches/sec, wait time, and turnaround time.
/// </summary>
public sealed class CpuSchedulerSimulator
{
    private const double QuantumSeconds = 1.0;
    private const int ActiveCoreSlots = 1;

    private readonly Dictionary<int, double> _waitSeconds = new();
    private readonly List<double> _switchTimestamps = new();
    private readonly HashSet<int> _schedulerSuspended = new();

    private double _quantumElapsed;
    private int _rrIndex;
    private int? _lastActivePid;

    public SchedulerPolicy Policy { get; private set; } = SchedulerPolicy.OsDefault;
    public int TotalContextSwitches { get; private set; }
    public double ContextSwitchesPerSec { get; private set; }
    public double AverageWaitSeconds { get; private set; }
    public double AverageTurnaroundSeconds { get; private set; }
    public int? CurrentScheduledPid => _lastActivePid;

    public event Action<string>? SchedulerEvent;

    public void SetPolicy(SchedulerPolicy newPolicy, ProcessSupervisor supervisor)
    {
        if (Policy == newPolicy)
        {
            return;
        }

        Policy = newPolicy;
        _quantumElapsed = 0.0;
        _rrIndex = 0;

        if (newPolicy == SchedulerPolicy.OsDefault)
        {
            ReleaseAllSuspended(supervisor);
            _lastActivePid = null;
        }

        SchedulerEvent?.Invoke($"[SCHEDULER] Policy switched -> {newPolicy.ToDisplayName()}");
    }

    public void Step(ProcessSupervisor supervisor, double delta)
    {
        double now = supervisor.SessionTime;
        _switchTimestamps.RemoveAll(t => now - t > 4.0);
        ContextSwitchesPerSec = _switchTimestamps.Count / 4.0;

        IReadOnlyList<ProcessRecord> all = supervisor.GetAllRecords();
        UpdateMetrics(all, delta);

        if (Policy == SchedulerPolicy.OsDefault)
        {
            return;
        }

        List<ProcessRecord> candidates = all
            .Where(r => !r.IsHandleDisposed && r.State is ProcessState.Running or ProcessState.Suspended)
            .OrderBy(r => r.SpawnSessionTime)
            .ToList();

        if (candidates.Count == 0)
        {
            _lastActivePid = null;
            return;
        }

        int targetPid = Policy switch
        {
            SchedulerPolicy.RoundRobin => PickRoundRobin(candidates, delta),
            SchedulerPolicy.PriorityPreemptive => PickPriorityPreemptive(candidates),
            SchedulerPolicy.ShortestJobFirst => PickShortestJobFirst(candidates),
            _ => candidates[0].Pid
        };

        if (_lastActivePid != targetPid)
        {
            TotalContextSwitches++;
            _switchTimestamps.Add(now);
            _lastActivePid = targetPid;
        }

        for (int i = 0; i < candidates.Count; i++)
        {
            ProcessRecord rec = candidates[i];
            if (rec.Pid == targetPid)
            {
                if (rec.State == ProcessState.Suspended && _schedulerSuspended.Remove(rec.Pid))
                {
                    supervisor.ResumeProcess(rec.Pid);
                }
            }
            else if (candidates.Count > ActiveCoreSlots && rec.State == ProcessState.Running)
            {
                if (supervisor.SuspendProcess(rec.Pid))
                {
                    _schedulerSuspended.Add(rec.Pid);
                }
            }
        }
    }

    private void ReleaseAllSuspended(ProcessSupervisor supervisor)
    {
        foreach (int pid in _schedulerSuspended.ToList())
        {
            supervisor.ResumeProcess(pid);
        }
        _schedulerSuspended.Clear();
    }

    private int PickRoundRobin(List<ProcessRecord> candidates, double delta)
    {
        _quantumElapsed += delta;
        if (_quantumElapsed >= QuantumSeconds || _lastActivePid == null || candidates.All(c => c.Pid != _lastActivePid))
        {
            _quantumElapsed = 0.0;
            _rrIndex = (_rrIndex + 1) % candidates.Count;
        }
        else
        {
            int idx = candidates.FindIndex(c => c.Pid == _lastActivePid);
            if (idx >= 0)
            {
                _rrIndex = idx;
            }
        }
        return candidates[_rrIndex % candidates.Count].Pid;
    }

    private static int PickPriorityPreemptive(List<ProcessRecord> candidates)
    {
        return candidates
            .OrderByDescending(c => PriorityRank(c.PriorityLabel))
            .ThenBy(c => c.SpawnSessionTime)
            .First()
            .Pid;
    }

    private static int PickShortestJobFirst(List<ProcessRecord> candidates)
    {
        return candidates
            .OrderBy(c => Math.Max(0.1, EstimatedBurstSeconds(c.Mode) - c.ElapsedSeconds))
            .ThenBy(c => c.SpawnSessionTime)
            .First()
            .Pid;
    }

    private void UpdateMetrics(IReadOnlyList<ProcessRecord> all, double delta)
    {
        foreach (ProcessRecord r in all)
        {
            if (r.State == ProcessState.Suspended)
            {
                _waitSeconds[r.Pid] = _waitSeconds.GetValueOrDefault(r.Pid) + delta;
            }
            else if (!_waitSeconds.ContainsKey(r.Pid))
            {
                _waitSeconds[r.Pid] = 0.0;
            }
        }

        AverageWaitSeconds = _waitSeconds.Count > 0 ? _waitSeconds.Values.Average() : 0.0;

        var completed = all.Where(r => r.EndSessionTime.HasValue).ToList();
        AverageTurnaroundSeconds = completed.Count > 0
            ? completed.Average(r => Math.Max(0.0, r.EndSessionTime!.Value - r.SpawnSessionTime))
            : 0.0;
    }

    private static int PriorityRank(string label) => label switch
    {
        "RealTime" => 5,
        "High" => 4,
        "AboveNormal" => 3,
        "Normal" => 2,
        "BelowNormal" => 1,
        "Idle" => 0,
        _ => 2
    };

    private static double EstimatedBurstSeconds(WorkerMode mode) => mode switch
    {
        WorkerMode.Error => 1.5,
        WorkerMode.Normal => 2.5,
        WorkerMode.IoStorage => 2.8,
        WorkerMode.Burst => 3.2,
        WorkerMode.Slow => 4.8,
        WorkerMode.OrphanParent => 1.0,
        _ => 12.0
    };
}
