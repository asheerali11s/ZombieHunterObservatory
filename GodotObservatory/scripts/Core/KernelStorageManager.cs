using System.IO;
using System.Text.Json;
using Godot;
using FileAccess = System.IO.File;

namespace ZombieHunterObservatory.Core;

public sealed class KernelStorageManager
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public string RootDirectory { get; }
    public string IpcMailboxesDir { get; }
    public string ProcessDumpsDir { get; }
    public string SchedulerLogsDir { get; }
    public string LocksDir { get; }
    public string ReportsDir { get; }
    public string AuditLogPath { get; }

    public KernelStorageManager()
    {
        RootDirectory = ResolveStorageRoot();
        IpcMailboxesDir = Path.Combine(RootDirectory, "ipc_mailboxes");
        ProcessDumpsDir = Path.Combine(RootDirectory, "process_dumps");
        SchedulerLogsDir = Path.Combine(RootDirectory, "scheduler_logs");
        LocksDir = Path.Combine(RootDirectory, "locks");
        ReportsDir = Path.Combine(RootDirectory, "reports");
        AuditLogPath = Path.Combine(SchedulerLogsDir, $"kernel_audit_{DateTime.Now:yyyyMMdd}.log");

        EnsureDirectories();
    }

    public void EnsureDirectories()
    {
        Directory.CreateDirectory(RootDirectory);
        Directory.CreateDirectory(IpcMailboxesDir);
        Directory.CreateDirectory(ProcessDumpsDir);
        Directory.CreateDirectory(SchedulerLogsDir);
        Directory.CreateDirectory(LocksDir);
        Directory.CreateDirectory(ReportsDir);
    }

    public void AppendAuditLog(string category, string message)
    {
        try
        {
            EnsureDirectories();
            string line = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] [{category}] {message}{System.Environment.NewLine}";
            FileAccess.AppendAllText(AuditLogPath, line);
        }
        catch
        {
            // Never crash the kernel UI if disk audit write fails.
        }
    }

    public string DumpProcessControlBlock(ProcessRecord record)
    {
        EnsureDirectories();
        string fileName = $"pcb_pid_{record.Pid}_{DateTime.Now:HHmmss_fff}.json";
        string fullPath = Path.Combine(ProcessDumpsDir, fileName);

        var pcbSnapshot = new
        {
            CapturedAtUtc = DateTime.UtcNow,
            ParentPid = System.Environment.ProcessId,
            record.Pid,
            Mode = record.Mode.ToCliArg(),
            State = record.State.ToString(),
            Priority = record.PriorityLabel,
            record.IsCorePinned,
            record.ThreadCount,
            record.HandleCount,
            CpuTimeMs = Math.Round(record.TotalCpuTime.TotalMilliseconds, 2),
            WorkingSetMb = Math.Round(record.WorkingSetMb, 3),
            ElapsedSeconds = Math.Round(record.ElapsedSeconds, 3),
            record.HasExited,
            record.ExitCode,
            StdoutLines = record.StdoutBuffer
        };

        string json = JsonSerializer.Serialize(pcbSnapshot, JsonOptions);
        FileAccess.WriteAllText(fullPath, json);
        return fullPath;
    }

    public (int FileCount, long TotalBytes) GetStorageStats()
    {
        try
        {
            if (!Directory.Exists(RootDirectory))
            {
                return (0, 0);
            }

            var files = Directory.GetFiles(RootDirectory, "*", SearchOption.AllDirectories);
            long totalBytes = 0;
            foreach (string file in files)
            {
                totalBytes += new FileInfo(file).Length;
            }
            return (files.Length, totalBytes);
        }
        catch
        {
            return (0, 0);
        }
    }

    public int PurgeTransientArtifacts()
    {
        int removed = 0;
        string[] dirs = { IpcMailboxesDir, ProcessDumpsDir, LocksDir };
        foreach (string dir in dirs)
        {
            if (!Directory.Exists(dir))
            {
                continue;
            }

            foreach (string file in Directory.GetFiles(dir))
            {
                try
                {
                    FileAccess.Delete(file);
                    removed++;
                }
                catch
                {
                    // Skip locked files currently held by active processes.
                }
            }
        }
        return removed;
    }

    public void OpenInFileExplorer()
    {
        EnsureDirectories();
        OS.ShellOpen(RootDirectory);
    }

    private static string ResolveStorageRoot()
    {
        if (OS.HasFeature("editor"))
        {
            string projectDir = ProjectSettings.GlobalizePath("res://");
            string solutionRoot = Path.GetFullPath(Path.Combine(projectDir, ".."));
            return Path.Combine(solutionRoot, "KernelStorage");
        }

        string exeDir = OS.GetExecutablePath().GetBaseDir();
        return Path.Combine(exeDir, "KernelStorage");
    }
}
