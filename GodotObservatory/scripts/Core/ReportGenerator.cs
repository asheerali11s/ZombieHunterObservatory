using System.Globalization;
using System.IO;
using System.Net;
using System.Text;

namespace ZombieHunterObservatory.Core;

/// <summary>Self-contained HTML lab report (inline CSS + SVG Gantt). Print it to PDF from any browser.</summary>
public static class ReportGenerator
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public static string StateHex(ProcessState state, WorkerMode mode, int? exitCode) => state switch
    {
        ProcessState.Running => mode switch
        {
            WorkerMode.Slow => "#F59E0B",
            WorkerMode.IoStorage => "#38BDF8",
            WorkerMode.Burst => "#818CF8",
            WorkerMode.Leak => "#F472B6",
            WorkerMode.Spin => "#FB7185",
            WorkerMode.Deadlock => "#F97316",
            WorkerMode.Producer => "#34D399",
            WorkerMode.Consumer => "#2DD4BF",
            WorkerMode.OrphanParent => "#FBBF24",
            _ => "#06B6D4"
        },
        ProcessState.Zombie => "#9333EA",
        ProcessState.Hung => "#DC2626",
        ProcessState.Suspended => "#93C5FD",
        ProcessState.Exited => exitCode is null or 0 ? "#10B981" : "#E11D48",
        ProcessState.Terminated => "#64748B",
        _ => "#06B6D4"
    };

    public static string Generate(ProcessSupervisor supervisor, LabRunner? lab)
    {
        supervisor.Storage.EnsureDirectories();
        string path = Path.Combine(supervisor.Storage.ReportsDir, $"zombie_hunter_report_{DateTime.Now:yyyyMMdd_HHmmss}.html");

        IReadOnlyList<ProcessRecord> records = supervisor.GetAllRecords().OrderBy(r => r.SpawnSessionTime).ToList();
        IReadOnlyList<SessionEvent> events = supervisor.SessionEvents;
        double now = supervisor.SessionTime;
        (int running, int zombie, int hung, int exited) = supervisor.GetStateCounts();

        var sb = new StringBuilder();
        sb.Append("""
            <!DOCTYPE html><html lang="en"><head><meta charset="utf-8">
            <title>Zombie Hunter Observatory - Lab Report</title>
            <style>
            :root{--bg:#07090E;--panel:#0d121c;--line:#1f2a3d;--text:#E2E8F0;--muted:#94A3B8;--faint:#64748B;}
            *{box-sizing:border-box}body{margin:0;background:var(--bg);color:var(--text);font:14px/1.5 "Segoe UI",Inter,Roboto,sans-serif}
            .wrap{max-width:1180px;margin:0 auto;padding:40px 28px 80px}
            h1{margin:0;font-size:28px;letter-spacing:.5px}h1 span{color:#E11D48}
            h2{font-size:13px;letter-spacing:2px;text-transform:uppercase;color:var(--muted);margin:40px 0 12px;border-left:3px solid #06B6D4;padding-left:10px}
            .sub{color:var(--muted);margin-top:4px}
            .grid{display:grid;grid-template-columns:repeat(6,1fr);gap:10px;margin-top:22px}
            .stat{background:var(--panel);border:1px solid var(--line);border-radius:10px;padding:12px 14px}
            .stat b{display:block;font:700 22px "Cascadia Mono",Consolas,monospace}.stat small{color:var(--faint);letter-spacing:1px;font-size:10px;text-transform:uppercase}
            table{width:100%;border-collapse:collapse;background:var(--panel);border:1px solid var(--line);border-radius:10px;overflow:hidden;font-size:12.5px}
            th{text-align:left;color:var(--faint);font-weight:600;font-size:10.5px;letter-spacing:1px;text-transform:uppercase;padding:9px 10px;border-bottom:1px solid var(--line)}
            td{padding:7px 10px;border-bottom:1px solid #121a28;font-family:"Cascadia Mono",Consolas,monospace}
            tr:last-child td{border-bottom:none}
            .pill{display:inline-block;padding:1px 8px;border-radius:10px;font-size:11px;font-weight:700;letter-spacing:.5px}
            .pass{background:#10B98122;color:#34D399;border:1px solid #10B98166}.fail{background:#E11D4822;color:#FB7185;border:1px solid #E11D4866}
            .pending{background:#64748B22;color:#94A3B8;border:1px solid #64748B66}
            .ev{color:var(--muted);font-size:12px;margin:2px 0 0 0;padding-left:14px}
            .card{background:var(--panel);border:1px solid var(--line);border-radius:10px;padding:14px 16px;margin-bottom:10px}
            .log{max-height:520px;overflow:auto;background:#05070b;border:1px solid var(--line);border-radius:10px;padding:10px 14px;font:12px/1.6 "Cascadia Mono",Consolas,monospace}
            .log .t{color:#475569}.legend span{display:inline-flex;align-items:center;gap:6px;margin-right:16px;color:var(--muted);font-size:12px}
            .legend i{width:12px;height:12px;border-radius:3px;display:inline-block}
            svg text{font-family:"Cascadia Mono",Consolas,monospace}
            @media print{body{background:#fff;color:#000}.stat,table,.card{background:#fff}}
            </style></head><body><div class="wrap">
            """);

        sb.Append("<h1>ZOMBIE HUNTER <span>// KERNEL OBSERVATORY</span></h1>");
        sb.Append($"<div class=\"sub\">Lab report generated {DateTime.Now:yyyy-MM-dd HH:mm:ss} · Parent PID {supervisor.ParentPid} · " +
                  $"{Enc(System.Runtime.InteropServices.RuntimeInformation.OSDescription)} · {System.Environment.ProcessorCount} logical cores · " +
                  $"session {FormatDuration(now)}</div>");

        int orphans = supervisor.Tree.Descendants.Count(d => d.IsOrphan);
        sb.Append("<div class=\"grid\">");
        Stat(sb, "Spawned", supervisor.TotalSpawnedCount.ToString(), "#E2E8F0");
        Stat(sb, "Running", running.ToString(), "#06B6D4");
        Stat(sb, "Zombies", zombie.ToString(), "#A855F7");
        Stat(sb, "Hung", hung.ToString(), "#EF4444");
        Stat(sb, "Finished", exited.ToString(), "#10B981");
        Stat(sb, "Descendants / orphans", $"{supervisor.Tree.Descendants.Count} / {orphans}", "#FB923C");
        sb.Append("</div>");

        // Lab results
        sb.Append("<h2>Guided lab mode · OS-verified scenarios</h2>");
        if (lab == null || lab.LastRunAt == null)
        {
            sb.Append("<div class=\"card\" style=\"color:var(--muted)\">Lab Mode was not run in this session.</div>");
        }
        else
        {
            sb.Append($"<div class=\"sub\" style=\"margin-bottom:10px\">Run started {lab.LastRunAt:HH:mm:ss}</div>");
            foreach (LabScenario s in lab.Scenarios)
            {
                string cls = s.Status switch { LabStatus.Pass => "pass", LabStatus.Fail => "fail", _ => "pending" };
                sb.Append($"<div class=\"card\"><span class=\"pill {cls}\">{s.Status.ToString().ToUpperInvariant()}</span> " +
                          $"<b style=\"margin-left:8px\">{Enc(s.Title)}</b><div class=\"ev\" style=\"padding-left:0;margin-top:4px\">{Enc(s.Description)}</div>");
                foreach (string e in s.Evidence)
                {
                    sb.Append($"<div class=\"ev\">› {Enc(e)}</div>");
                }
                sb.Append("</div>");
            }
        }

        // Gantt
        sb.Append("<h2>Process lifecycle timeline</h2>");
        AppendGantt(sb, records, now);

        // Process table
        sb.Append("<h2>Process control blocks</h2><table><tr><th>PID</th><th>Mode</th><th>Spawned</th><th>Ended</th><th>Final state</th>" +
                  "<th>Exit</th><th>Peak WS</th><th>CPU</th><th>Thr</th><th>Priority</th><th>Reason</th></tr>");
        foreach (ProcessRecord r in records)
        {
            string color = StateHex(r.State, r.Mode, r.ExitCode);
            sb.Append($"<tr><td>{r.Pid}</td><td>{Enc(r.Mode.ToDisplayName())}</td><td>{Sec(r.SpawnSessionTime)}</td>" +
                      $"<td>{(r.EndSessionTime.HasValue ? Sec(r.EndSessionTime.Value) : "—")}</td>" +
                      $"<td style=\"color:{color}\">{r.State.ToString().ToUpperInvariant()}</td>" +
                      $"<td>{(r.ExitCode?.ToString() ?? "—")}</td><td>{r.PeakWorkingSetMb.ToString("F1", Inv)} MB</td>" +
                      $"<td>{r.TotalCpuTime.TotalMilliseconds.ToString("F0", Inv)} ms</td><td>{r.ThreadCount}</td>" +
                      $"<td>{Enc(r.PriorityLabel)}{(r.IsCorePinned ? " · core0" : "")}</td><td>{Enc(r.EndReason ?? (r.IsLive ? "running" : "—"))}</td></tr>");
        }
        if (records.Count == 0)
        {
            sb.Append("<tr><td colspan=\"11\" style=\"color:var(--faint)\">No processes spawned.</td></tr>");
        }
        sb.Append("</table>");

        // Descendants
        sb.Append("<h2>Process tree · descendants & orphans</h2><table><tr><th>PID</th><th>Name</th><th>Parent</th><th>Root</th>" +
                  "<th>Depth</th><th>First seen</th><th>Gone</th><th>Orphan</th><th>Outcome</th></tr>");
        List<DescendantInfo> descendants = supervisor.Tree.Descendants.OrderBy(d => d.FirstSeenSessionTime).ToList();
        foreach (DescendantInfo d in descendants)
        {
            sb.Append($"<tr><td>{d.Pid}</td><td>{Enc(d.Name)}</td><td>{d.ParentPid}</td><td>{d.RootPid}</td><td>{d.Depth}</td>" +
                      $"<td>{Sec(d.FirstSeenSessionTime)}</td><td>{(d.VanishedSessionTime.HasValue ? Sec(d.VanishedSessionTime.Value) : "alive")}</td>" +
                      $"<td style=\"color:{(d.IsOrphan ? "#FB923C" : "#64748B")}\">{(d.IsOrphan ? $"yes @ {Sec(d.OrphanedSessionTime ?? 0)}" : "no")}</td>" +
                      $"<td>{Enc(d.EndReason ?? (d.Alive ? "running" : "exited"))}</td></tr>");
        }
        if (descendants.Count == 0)
        {
            sb.Append("<tr><td colspan=\"9\" style=\"color:var(--faint)\">No grandchild processes observed.</td></tr>");
        }
        sb.Append("</table>");

        // Key findings
        string[] keyCats = { "DEADLOCK", "PRIORITY", "ORPHAN", "SUSPEND", "LAB" };
        List<SessionEvent> findings = events.Where(e => keyCats.Contains(e.Category) && e.Message.Contains("[")).ToList();
        sb.Append("<h2>Key findings · deadlocks, scheduling, orphans, suspension</h2>");
        if (findings.Count == 0)
        {
            sb.Append("<div class=\"card\" style=\"color:var(--muted)\">No lab events recorded.</div>");
        }
        else
        {
            sb.Append("<div class=\"log\">");
            foreach (SessionEvent e in findings)
            {
                sb.Append($"<div><span class=\"t\">{Sec(e.SessionTime)}</span> <b style=\"color:{CategoryHex(e.Category)}\">{e.Category}</b> {Enc(e.Message)}</div>");
            }
            sb.Append("</div>");
        }

        // Full log
        sb.Append("<h2>Kernel event log</h2><div class=\"log\">");
        foreach (SessionEvent e in events.Skip(Math.Max(0, events.Count - 2000)))
        {
            sb.Append($"<div><span class=\"t\">{e.Wall:HH:mm:ss.fff}</span> <b style=\"color:{CategoryHex(e.Category)}\">{e.Category,-8}</b> {Enc(e.Message)}</div>");
        }
        sb.Append("</div></div></body></html>");

        File.WriteAllText(path, sb.ToString());
        return path;
    }

    private static void AppendGantt(StringBuilder sb, IReadOnlyList<ProcessRecord> all, double now)
    {
        List<ProcessRecord> records = all.Skip(Math.Max(0, all.Count - 60)).ToList();
        if (records.Count == 0)
        {
            sb.Append("<div class=\"card\" style=\"color:var(--muted)\">No processes to chart.</div>");
            return;
        }

        double t0 = records.Min(r => r.SpawnSessionTime);
        double t1 = Math.Max(now, t0 + 1);
        const int left = 150, width = 980, lane = 18, top = 26;
        int height = top + records.Count * lane + 20;
        double Scale(double t) => left + (t - t0) / (t1 - t0) * (width - left - 10);

        sb.Append($"<svg viewBox=\"0 0 {width} {height}\" width=\"100%\" style=\"background:#0d121c;border:1px solid #1f2a3d;border-radius:10px\">");
        int ticks = 8;
        for (int i = 0; i <= ticks; i++)
        {
            double t = t0 + (t1 - t0) * i / ticks;
            double x = Scale(t);
            sb.Append($"<line x1=\"{F(x)}\" y1=\"{top - 6}\" x2=\"{F(x)}\" y2=\"{height - 14}\" stroke=\"#1a2435\"/>");
            sb.Append($"<text x=\"{F(x)}\" y=\"16\" fill=\"#64748B\" font-size=\"10\" text-anchor=\"middle\">{t.ToString("F1", Inv)}s</text>");
        }

        for (int i = 0; i < records.Count; i++)
        {
            ProcessRecord r = records[i];
            int y = top + i * lane;
            sb.Append($"<text x=\"8\" y=\"{y + 12}\" fill=\"#94A3B8\" font-size=\"10.5\">{r.Pid} {Enc(r.Mode.ToDisplayName())}</text>");
            List<StateChange> h = r.History;
            for (int k = 0; k < h.Count; k++)
            {
                double start = h[k].SessionTime;
                double end = k + 1 < h.Count ? h[k + 1].SessionTime : (h[k].State is ProcessState.Exited or ProcessState.Terminated ? start + (t1 - t0) * 0.01 : t1);
                string color = StateHex(h[k].State, r.Mode, r.ExitCode);
                double opacity = h[k].State is ProcessState.Exited or ProcessState.Terminated ? 0.55 : 0.9;
                sb.Append($"<rect x=\"{F(Scale(start))}\" y=\"{y + 3}\" width=\"{F(Math.Max(1.5, Scale(end) - Scale(start)))}\" height=\"{lane - 6}\" rx=\"3\" fill=\"{color}\" opacity=\"{F(opacity)}\"/>");
            }
        }
        sb.Append("</svg>");
        sb.Append("<div class=\"legend\" style=\"margin-top:10px\">");
        foreach ((string label, string color) in new[]
                 {
                     ("Running", "#06B6D4"), ("Hung", "#DC2626"), ("Suspended", "#93C5FD"), ("Zombie", "#9333EA"),
                     ("Exited 0", "#10B981"), ("Exited ≠0", "#E11D48"), ("Terminated", "#64748B")
                 })
        {
            sb.Append($"<span><i style=\"background:{color}\"></i>{label}</span>");
        }
        sb.Append("</div>");
    }

    public static string CategoryHex(string category) => category switch
    {
        "SPAWN" => "#06B6D4",
        "IPC" => "#94A3B8",
        "STORAGE" => "#38BDF8",
        "PRIORITY" => "#FBBF24",
        "ZOMBIE" => "#A855F7",
        "REAP" => "#10B981",
        "HUNG" => "#EF4444",
        "KILL" => "#F43F5E",
        "ERROR" => "#EF4444",
        "TREE" => "#67E8F9",
        "ORPHAN" => "#FB923C",
        "LOCK" => "#F97316",
        "DEADLOCK" => "#FF3B5C",
        "SUSPEND" => "#93C5FD",
        "SYNC" => "#34D399",
        "LAB" => "#E879F9",
        _ => "#CBD5E1"
    };

    private static void Stat(StringBuilder sb, string label, string value, string color) =>
        sb.Append($"<div class=\"stat\"><small>{Enc(label)}</small><b style=\"color:{color}\">{Enc(value)}</b></div>");

    private static string Enc(string s) => WebUtility.HtmlEncode(s);
    private static string F(double v) => v.ToString("F1", Inv);
    private static string Sec(double t) => $"{t.ToString("F2", Inv)}s";

    private static string FormatDuration(double seconds)
    {
        var ts = TimeSpan.FromSeconds(seconds);
        return ts.TotalHours >= 1 ? ts.ToString(@"h\:mm\:ss") : ts.ToString(@"m\:ss");
    }
}
