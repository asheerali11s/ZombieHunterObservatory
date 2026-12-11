namespace ZombieHunterObservatory.Core;

/// <summary>A real OS process discovered beneath one of the observatory's direct children.</summary>
public sealed class DescendantInfo
{
    public int Pid { get; init; }
    public int ParentPid { get; init; }
    public int RootPid { get; init; }
    public int Depth { get; init; }
    public string Name { get; set; } = "";
    public double FirstSeenSessionTime { get; init; }
    public double? VanishedSessionTime { get; set; }
    public bool Alive { get; set; } = true;
    public bool IsOrphan { get; set; }
    public double? OrphanedSessionTime { get; set; }
    public int CurrentParentPid { get; set; }
    public string? EndReason { get; set; }
}

/// <summary>
/// Walks the OS process table (parent-PID links) to discover grandchildren of tracked workers,
/// and detects orphans: descendants still alive after their parent died.
/// </summary>
public sealed class ProcessTreeTracker
{
    // Console host helpers are an implementation detail of Windows consoles, not workload processes.
    private static readonly HashSet<string> HiddenNames = new(StringComparer.OrdinalIgnoreCase) { "conhost" };

    private readonly Dictionary<int, DescendantInfo> _descendants = new();
    private HashSet<int> _alivePids = new();

    public IReadOnlyList<OsProcessInfo> LastSnapshot { get; private set; } = Array.Empty<OsProcessInfo>();
    public double LastSnapshotSessionTime { get; private set; }

    public event Action<DescendantInfo>? DescendantDiscovered;
    public event Action<DescendantInfo>? DescendantVanished;
    public event Action<DescendantInfo>? DescendantOrphaned;

    public IReadOnlyCollection<DescendantInfo> Descendants => _descendants.Values;

    public bool IsAlive(int pid) => _alivePids.Contains(pid);

    public IEnumerable<DescendantInfo> DescendantsOf(int rootPid) =>
        _descendants.Values.Where(d => d.RootPid == rootPid);

    /// <summary>Register a child announced by a worker over stdout ("@@CHILD pid"), even before a scan sees it.</summary>
    public void Announce(int pid, int parentPid, int rootPid, int depth, double sessionTime)
    {
        if (_descendants.ContainsKey(pid))
        {
            return;
        }

        var info = new DescendantInfo
        {
            Pid = pid,
            ParentPid = parentPid,
            CurrentParentPid = parentPid,
            RootPid = rootPid,
            Depth = depth,
            Name = "ChildWorker",
            FirstSeenSessionTime = sessionTime
        };
        _descendants[pid] = info;
        DescendantDiscovered?.Invoke(info);
    }

    public void Update(IReadOnlyList<ProcessRecord> records, double sessionTime)
    {
        List<OsProcessInfo> snapshot = NativeOs.SnapshotProcesses();
        LastSnapshot = snapshot;
        LastSnapshotSessionTime = sessionTime;

        var byPid = new Dictionary<int, OsProcessInfo>(snapshot.Count);
        var children = new Dictionary<int, List<OsProcessInfo>>();
        foreach (OsProcessInfo p in snapshot)
        {
            byPid[p.Pid] = p;
            if (!children.TryGetValue(p.ParentPid, out List<OsProcessInfo>? list))
            {
                children[p.ParentPid] = list = new List<OsProcessInfo>();
            }
            list.Add(p);
        }
        _alivePids = new HashSet<int>(byPid.Keys);

        // 1) Discover descendants of roots whose PID is still owned by us (live / zombie with open handle).
        var queue = new Queue<(int Pid, int Root, int Depth)>();
        foreach (ProcessRecord r in records)
        {
            if (!r.IsHandleDisposed && r.State is not (ProcessState.Exited or ProcessState.Terminated))
            {
                queue.Enqueue((r.Pid, r.Pid, 0));
            }
        }
        foreach (DescendantInfo d in _descendants.Values)
        {
            if (d.Alive)
            {
                queue.Enqueue((d.Pid, d.RootPid, d.Depth));
            }
        }

        var visited = new HashSet<int>();
        while (queue.Count > 0)
        {
            (int pid, int root, int depth) = queue.Dequeue();
            if (!visited.Add(pid) || !children.TryGetValue(pid, out List<OsProcessInfo>? kids))
            {
                continue;
            }

            foreach (OsProcessInfo kid in kids)
            {
                if (kid.Pid == pid || HiddenNames.Contains(kid.Name))
                {
                    continue;
                }

                if (!_descendants.TryGetValue(kid.Pid, out DescendantInfo? info))
                {
                    info = new DescendantInfo
                    {
                        Pid = kid.Pid,
                        ParentPid = pid,
                        CurrentParentPid = pid,
                        RootPid = root,
                        Depth = depth + 1,
                        Name = kid.Name,
                        FirstSeenSessionTime = sessionTime
                    };
                    _descendants[kid.Pid] = info;
                    DescendantDiscovered?.Invoke(info);
                }
                else if (info.Alive)
                {
                    info.Name = kid.Name;
                }

                queue.Enqueue((kid.Pid, root, depth + 1));
            }
        }

        // 2) Liveness + orphan detection for everything we know about.
        foreach (DescendantInfo d in _descendants.Values)
        {
            if (!d.Alive)
            {
                continue;
            }

            if (!byPid.TryGetValue(d.Pid, out OsProcessInfo current))
            {
                d.Alive = false;
                d.VanishedSessionTime = sessionTime;
                DescendantVanished?.Invoke(d);
                continue;
            }

            d.CurrentParentPid = current.ParentPid;
            bool parentGone = !byPid.ContainsKey(d.ParentPid) || current.ParentPid != d.ParentPid;
            if (parentGone && !d.IsOrphan)
            {
                d.IsOrphan = true;
                d.OrphanedSessionTime = sessionTime;
                DescendantOrphaned?.Invoke(d);
            }
        }
    }

    public IEnumerable<DescendantInfo> AliveOrphans() => _descendants.Values.Where(d => d.Alive && d.IsOrphan);

    public void MarkEnded(int pid, string reason, double sessionTime)
    {
        if (_descendants.TryGetValue(pid, out DescendantInfo? d) && d.Alive)
        {
            d.Alive = false;
            d.EndReason = reason;
            d.VanishedSessionTime = sessionTime;
            DescendantVanished?.Invoke(d);
        }
    }
}
