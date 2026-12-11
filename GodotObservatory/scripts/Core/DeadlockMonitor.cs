namespace ZombieHunterObservatory.Core;

public sealed class DeadlockReport
{
    public static readonly DeadlockReport Empty = new();

    /// <summary>Assignment edges: resource -> holding process.</summary>
    public List<(string Resource, int Pid)> Holds { get; } = new();

    /// <summary>Request edges: waiting process -> resource.</summary>
    public List<(int Pid, string Resource)> Waits { get; } = new();

    public List<string> Resources { get; } = new();

    /// <summary>Processes on the circular wait, in cycle order (empty if no deadlock).</summary>
    public List<int> CyclePids { get; } = new();

    /// <summary>Resources on the circular wait, CycleResources[i] is what CyclePids[i] waits for.</summary>
    public List<string> CycleResources { get; } = new();

    public bool HasCycle => CyclePids.Count > 0;
    public bool HasActivity => Holds.Count > 0 || Waits.Count > 0;

    public string Signature => string.Join(",", CyclePids.OrderBy(p => p));

    public string Describe()
    {
        if (!HasCycle)
        {
            return "no circular wait";
        }

        var parts = new List<string>();
        for (int i = 0; i < CyclePids.Count; i++)
        {
            parts.Add($"PID {CyclePids[i]} -> {CycleResources[i]}");
        }
        parts.Add($"PID {CyclePids[0]}");
        return string.Join(" -> ", parts);
    }
}

/// <summary>
/// Builds the resource-allocation graph from lock telemetry and finds circular waits
/// (Coffman condition #4) by DFS on the derived wait-for graph.
/// </summary>
public static class DeadlockMonitor
{
    public static DeadlockReport Analyze(IEnumerable<ProcessRecord> records)
    {
        var report = new DeadlockReport();
        var holder = new Dictionary<string, int>();
        var live = records.Where(r => r.IsLive).ToList();

        foreach (ProcessRecord r in live)
        {
            foreach (string res in r.HeldResources)
            {
                holder[res] = r.Pid;
                report.Holds.Add((res, r.Pid));
            }
        }

        foreach (ProcessRecord r in live)
        {
            if (r.WaitingResource != null)
            {
                report.Waits.Add((r.Pid, r.WaitingResource));
            }
        }

        report.Resources.AddRange(report.Holds.Select(h => h.Resource)
            .Concat(report.Waits.Select(w => w.Resource))
            .Distinct()
            .OrderBy(r => r));

        // Wait-for graph: P -> Q if P waits for a resource Q holds.
        var waitsFor = new Dictionary<int, (int Pid, string Resource)>();
        foreach ((int pid, string res) in report.Waits)
        {
            if (holder.TryGetValue(res, out int owner) && owner != pid)
            {
                waitsFor[pid] = (owner, res);
            }
        }

        // Each process waits on at most one resource, so cycles are found by following pointers.
        foreach (int start in waitsFor.Keys)
        {
            var path = new List<int>();
            var seen = new Dictionary<int, int>();
            int current = start;
            while (waitsFor.ContainsKey(current) && !seen.ContainsKey(current))
            {
                seen[current] = path.Count;
                path.Add(current);
                current = waitsFor[current].Pid;
            }

            if (seen.TryGetValue(current, out int cycleStart))
            {
                List<int> cycle = path.Skip(cycleStart).ToList();
                // Normalise rotation so the signature is stable.
                int minIndex = cycle.IndexOf(cycle.Min());
                cycle = cycle.Skip(minIndex).Concat(cycle.Take(minIndex)).ToList();
                report.CyclePids.AddRange(cycle);
                report.CycleResources.AddRange(cycle.Select(p => waitsFor[p].Resource));
                break;
            }
        }

        return report;
    }
}
