# Zombie Hunter — Live 3D/2.5D OS Process Topology & Dependency Observatory

**Author:** Asheer Ali (09-134242-007)  
**Course:** Operating Systems Lab (BSCS Semester 5A, Bahria University, Islamabad)

---

## 1. Architecture Overview

This project implements a decoupled two-binary Operating Systems process observatory using **C# (.NET 8)**, `System.Diagnostics.Process`, and **Godot 4 (.NET edition)**:

1. **`ChildWorker` (`ChildWorker/ChildWorker.csproj`)**: Standalone .NET 8 console executable supporting 4 CLI workload profiles (`normal`, `slow`, `hang`, `error`) plus an internal `subchild` process spawned by `hang` mode to demonstrate process-tree termination.
2. **`ZombieHunterObservatory` (`GodotObservatory/ZombieHunterObservatory.csproj`)**: Real-time 3D/2.5D Godot 4 (.NET) parent controller that spawns genuine OS child processes, streams `StandardOutput` asynchronously via `OutputDataReceived` + `CallDeferred`, detects unharvested `HasExited` zombies and `> 6.0s` hung processes, harvests `ExitCode` via `WaitForExit()`, terminates process trees via `Kill(entireProcessTree: true)`, and guarantees zero orphans in `_ExitTree()`.

---

## 2. Prerequisites & Setup

1. **.NET 8 SDK** (`dotnet --version` >= `8.0.0`)
2. **Godot 4.3+ (.NET / Mono Edition)**

### Build & Run (Editor)
Building `GodotObservatory/ZombieHunterObservatory.csproj` automatically triggers the MSBuild `BuildChildWorker` target, which compiles `ChildWorker.csproj` into `GodotObservatory/bin/ChildWorker/`:

```bash
cd ZombieHunterObservatory/GodotObservatory
dotnet build ZombieHunterObservatory.csproj
```

Then open `ZombieHunterObservatory/GodotObservatory/project.godot` in **Godot 4.3+ (.NET)** and press **F5** (Run).

### Exported Builds
When exporting from Godot, copy the `GodotObservatory/bin/ChildWorker/` folder next to your exported executable so `ChildWorker/` sits in the same directory as the exported binary (`OS.GetExecutablePath().GetBaseDir()/ChildWorker`).

### Cross-Platform Execution
`BinaryPathResolver.cs` automatically selects:
- **Windows:** `ChildWorker.exe <mode>` (with `dotnet ChildWorker.dll <mode>` fallback)
- **Linux / macOS:** `dotnet ChildWorker.dll <mode>`

---

## 3. Section 6 Lab Evaluation Verification Checklist

| # | Proposal Test Scenario | Exact Observatory UI Clicks & OS Verification |
|---|---|---|
| 1 | **OS Process Table Verification** | Click **Copy PID** in the top telemetry bar (next to the **PARENT PID** chip) to locate the parent process in Windows Task Manager (`taskmgr`) or Linux (`ps aux \| grep ChildWorker` / `htop`). Click the **Concurrent Mix** wave card (`2N+1S+1E · ×4`) in the left panel and verify 4 live `ChildWorker` PIDs appear in both the 3D observatory and your OS process monitor, then disappear once reaped/terminated. |
| 2 | **Exit Code Accuracy Test** | Click the **Normal Worker** and **Fault Worker** spawn cards. Wait for both nodes to turn **Neon Violet (`ZOMBIE`)**. Left-click each 3D node to open the right **Process Inspector** and click **Harvest Exit Status · WaitForExit()**. Verify the Kernel Event Console logs `ExitCode: 0 (OK)` for Normal and `ExitCode: 1 (ERROR)` for Fault. |
| 3 | **Runaway Process Kill Verification** | Click the **Hung / Deadlock** spawn card. Observe the node spawn a helper sub-child PID in its live stdout stream. Confirm it persists past `6.0s`, turning **Crimson (`HUNG > 6.0s`)** with a pulsing warning halo. Left-click the node and click **Terminate Process Tree · Kill(true)**. Verify both the parent `hang` PID and its helper `subchild` PID vanish immediately from Task Manager / `ps`. |
| 4 | **Zero-Orphan Exit Audit** | Click the **Runaway Tree** wave card (`1H+2N · ×3`) while processes are still `Running` / `Hung`. Immediately close the Godot Observatory window (`Alt+F4` or window close button). Check Task Manager / `ps aux \| grep ChildWorker` and confirm **0** `ChildWorker` processes remain running (`_ExitTree()` kills all tracked process trees). |
