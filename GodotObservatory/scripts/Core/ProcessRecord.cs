using System.Diagnostics;

namespace ZombieHunterObservatory.Core;

public enum WorkerMode
{
	Normal,
	Slow,
	Hang,
	Error,
	IoStorage,
	Burst,
	Leak,
	Spin,
	Deadlock,
	Producer,
	Consumer,
	OrphanParent,
	GrandchildTree
}

public enum ProcessState
{
	Running,
	Zombie,
	Hung,
	Exited,
	Terminated,
	Suspended
}

public static class WorkerModeExtensions
{
	public static string ToCliArg(this WorkerMode mode) => mode switch
	{
		WorkerMode.Normal => "normal",
		WorkerMode.Slow => "slow",
		WorkerMode.Hang => "hang",
		WorkerMode.Error => "error",
		WorkerMode.IoStorage => "io_storage",
		WorkerMode.Burst => "burst",
		WorkerMode.Leak => "leak",
		WorkerMode.Spin => "spin",
		WorkerMode.Deadlock => "deadlock",
		WorkerMode.Producer => "producer",
		WorkerMode.Consumer => "consumer",
		WorkerMode.OrphanParent => "orphan_parent",
		WorkerMode.GrandchildTree => "grandchild_tree",
		_ => "normal"
	};

	public static string ToDisplayName(this WorkerMode mode) => mode switch
	{
		WorkerMode.Normal => "NORMAL",
		WorkerMode.Slow => "SLOW I/O",
		WorkerMode.Hang => "HUNG/LOCK",
		WorkerMode.Error => "FAULT",
		WorkerMode.IoStorage => "STORAGE I/O",
		WorkerMode.Burst => "MT-BURST",
		WorkerMode.Leak => "MEM-LEAK",
		WorkerMode.Spin => "CPU-SPIN",
		WorkerMode.Deadlock => "LOCKER",
		WorkerMode.Producer => "PRODUCER",
		WorkerMode.Consumer => "CONSUMER",
		WorkerMode.OrphanParent => "ORPHAN-MAKER",
		WorkerMode.GrandchildTree => "3-GEN TREE",
		_ => "UNKNOWN"
	};

	/// <summary>Long-lived by design (synchronization demos): the 6s runaway watchdog does not flag them.</summary>
	public static bool IsExemptFromHungWatchdog(this WorkerMode mode) =>
		mode is WorkerMode.Producer or WorkerMode.Consumer or WorkerMode.GrandchildTree;
}

public readonly record struct StateChange(double SessionTime, ProcessState State);

public sealed class ProcessRecord
{
	public const int HistoryCapacity = 120;

	public Process Process { get; }
	public int Pid { get; }
	public WorkerMode Mode { get; }
	public string ExtraArgs { get; }
	public ProcessState State { get; set; }
	public DateTime StartTimeUtc { get; }
	public double SpawnSessionTime { get; }
	public double? EndSessionTime { get; set; }
	public double ElapsedSeconds { get; set; }
	public long WorkingSetBytes { get; set; }
	public long PeakWorkingSetBytes { get; set; }
	public int ThreadCount { get; set; } = 1;
	public int HandleCount { get; set; }
	public TimeSpan TotalCpuTime { get; set; }
	public double CpuPercent { get; set; }
	public string PriorityLabel { get; set; } = "Normal";
	public bool IsCorePinned { get; set; }
	public bool HasExited { get; set; }
	public int? ExitCode { get; set; }
	public DateTime? ExitTimeUtc { get; set; }
	public bool IsHandleDisposed { get; set; }
	public double LastTelemetrySampleSeconds { get; set; }
	public List<string> StdoutBuffer { get; } = new();

	// Windows Job Object Quotas & Bidirectional Named Pipe IPC
	public IntPtr JobHandle { get; set; }
	public int? MemoryQuotaMb { get; set; }
	public int? CpuQuotaPercent { get; set; }
	public string PipeName { get; set; } = "";
	public bool PipeConnected { get; set; }
	public System.IO.StreamWriter? PipeWriter { get; set; }
	public System.IO.Pipes.NamedPipeServerStream? PipeServer { get; set; }

	public void CloseJobAndPipe()
	{
		if (JobHandle != IntPtr.Zero)
		{
			NativeOs.CloseJobHandle(JobHandle);
			JobHandle = IntPtr.Zero;
		}
		try { PipeWriter?.Dispose(); } catch { }
		try { PipeServer?.Dispose(); } catch { }
		PipeWriter = null;
		PipeServer = null;
		PipeConnected = false;
	}

	// Timeline / replay
	public List<StateChange> History { get; } = new();

	// Sparkline telemetry rings
	public List<float> CpuHistory { get; } = new();
	public List<float> MemoryHistory { get; } = new();
	public int TelemetryVersion { get; set; }
	internal TimeSpan LastCpuSampleTime { get; set; }
	internal DateTime LastCpuSampleWallUtc { get; set; }

	// Lab telemetry parsed from "@@" lines
	public HashSet<string> HeldResources { get; } = new();
	public string? WaitingResource { get; set; }
	public int BufferCount { get; set; } = -1;
	public int BufferCapacity { get; set; }
	public DateTime BufferUpdatedAt { get; set; }
	public long WorkUnits { get; set; }
	public long ReportedHeapMb { get; set; }
	public string? EndReason { get; set; }

	public double WorkingSetMb => WorkingSetBytes / (1024.0 * 1024.0);
	public double PeakWorkingSetMb => PeakWorkingSetBytes / (1024.0 * 1024.0);
	public bool IsLive => State is ProcessState.Running or ProcessState.Hung or ProcessState.Suspended;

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

	public ProcessRecord(Process process, int pid, WorkerMode mode, double spawnSessionTime, string extraArgs = "")
	{
		Process = process;
		Pid = pid;
		Mode = mode;
		ExtraArgs = extraArgs;
		State = ProcessState.Running;
		StartTimeUtc = DateTime.UtcNow;
		SpawnSessionTime = spawnSessionTime;
		LastCpuSampleWallUtc = StartTimeUtc;
		History.Add(new StateChange(spawnSessionTime, ProcessState.Running));
	}

	/// <summary>The state this process had at a given session time (for replay). Null if not yet spawned.</summary>
	public ProcessState? StateAt(double sessionTime)
	{
		if (sessionTime < SpawnSessionTime)
		{
			return null;
		}

		ProcessState state = ProcessState.Running;
		foreach (StateChange change in History)
		{
			if (change.SessionTime > sessionTime)
			{
				break;
			}
			state = change.State;
		}
		return state;
	}

	public static void PushSample(List<float> ring, float value)
	{
		ring.Add(value);
		if (ring.Count > HistoryCapacity)
		{
			ring.RemoveAt(0);
		}
	}
}
