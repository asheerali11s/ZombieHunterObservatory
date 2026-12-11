using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace ChildWorker;

internal static class Program
{
    private static readonly List<byte[]> RetainedHeap = new();
    private static readonly object EmitLock = new();
    private static int _pid;
    private static string _storageDir = "";

    private static int Main(string[] args)
    {
        _pid = Environment.ProcessId;
        string mode = args.Length > 0 ? args[0].Trim().ToLowerInvariant() : "normal";
        _storageDir = args.Length > 1 ? args[1].Trim() : Path.Combine(AppContext.BaseDirectory, "KernelStorage");
        string extra = args.Length > 2 ? args[2].Trim() : "";

        if (mode is not ("subchild" or "orphan_child" or "gen2_worker"))
        {
            Emit($"[HANDSHAKE] ChildWorker online | Mode={mode.ToUpperInvariant()} | OS={Environment.OSVersion.Platform}");
            StartStdinCommandListener();
            StartNamedPipeClient();
        }

        return mode switch
        {
            "normal" => RunNormalWorkload(),
            "slow" => RunSlowWorkload(),
            "hang" => RunHangWorkload(),
            "subchild" => RunSubChildHold(),
            "error" => RunErrorWorkload(),
            "io_storage" => RunStorageIoWorkload(),
            "burst" => RunMultiThreadBurstWorkload(),
            "leak" => RunMemoryLeakWorkload(),
            "spin" => RunCpuSpinWorkload(),
            "deadlock" => RunDeadlockWorkload(extra),
            "producer" => RunProducer(extra),
            "consumer" => RunConsumer(extra),
            "orphan_parent" => RunOrphanParent(),
            "orphan_child" => RunOrphanChild(),
            "grandchild_tree" => RunGrandchildTree(),
            "gen2_worker" => RunGen2Worker(),
            _ => HandleUnknownMode(mode)
        };
    }

    private static int HandleUnknownMode(string mode)
    {
        Emit($"[ERR] Unknown workload mode '{mode}'.");
        return 2;
    }

    private static void Emit(string message)
    {
        lock (EmitLock)
        {
            Console.WriteLine($"[PID:{_pid}] {message}");
            Console.Out.Flush();
        }
    }

    private static void Telemetry(string message)
    {
        lock (EmitLock)
        {
            Console.WriteLine($"@@{message}");
            Console.Out.Flush();
        }
    }

    private static void StartStdinCommandListener()
    {
        var listener = new Thread(() =>
        {
            try
            {
                string? line;
                while ((line = Console.In.ReadLine()) != null)
                {
                    HandleCommand(line.Trim());
                }
            }
            catch
            {
                // stdin closed / not available: no command channel.
            }
        })
        {
            IsBackground = true,
            Name = "StdinCommandListener"
        };
        listener.Start();
    }

    private static volatile int _throttleDelayMs;
    private static StreamWriter? _pipeWriter;
    private static readonly object PipeWriteLock = new();

    private static void StartNamedPipeClient()
    {
        string? pipeName = Environment.GetEnvironmentVariable("ZH_PIPE");
        if (string.IsNullOrWhiteSpace(pipeName))
        {
            return;
        }

        var pipeThread = new Thread(() =>
        {
            try
            {
                using var client = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
                client.Connect(4000);
                using var reader = new StreamReader(client, Encoding.UTF8);
                using var writer = new StreamWriter(client, Encoding.UTF8) { AutoFlush = true };
                _pipeWriter = writer;

                SendPipeReply($"PIPE_ONLINE pid={_pid}");

                string? line;
                while ((line = reader.ReadLine()) != null)
                {
                    HandleCommand(line.Trim(), viaPipe: true);
                }
            }
            catch
            {
            }
            finally
            {
                _pipeWriter = null;
            }
        })
        {
            IsBackground = true,
            Name = "NamedPipeClient"
        };
        pipeThread.Start();
    }

    private static void SendPipeReply(string reply)
    {
        lock (PipeWriteLock)
        {
            try
            {
                _pipeWriter?.WriteLine(reply);
            }
            catch
            {
                // Ignore closed pipe.
            }
        }
    }

    private static void HandleCommand(string command, bool viaPipe = false)
    {
        if (command.Length == 0)
        {
            return;
        }

        string channel = viaPipe ? "NamedPipe" : "STDIN";
        string[] parts = command.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        string verb = parts[0].ToLowerInvariant();
        Emit($"[CMD] <- \"{command}\" received over {channel}");

        switch (verb)
        {
            case "ping":
                Emit("[CMD] PONG");
                SendPipeReply($"PONG pid={_pid} throttleMs={_throttleDelayMs}");
                break;
            case "status":
                using (Process self = Process.GetCurrentProcess())
                {
                    string status = $"STATUS pid={_pid} threads={self.Threads.Count} workingSet={self.WorkingSet64 / (1024 * 1024)}MB retainedHeap={RetainedHeap.Sum(b => (long)b.Length) / (1024 * 1024)}MB";
                    Emit($"[CMD] {status}");
                    SendPipeReply(status);
                }
                break;
            case "throttle":
                _throttleDelayMs = parts.Length > 1 && int.TryParse(parts[1], out int ms) ? Math.Clamp(ms, 100, 5000) : 1200;
                Emit($"[CMD] Throttled execution pace (+{_throttleDelayMs}ms/step)");
                SendPipeReply($"THROTTLED delayMs={_throttleDelayMs}");
                if (_throttleDelayMs > 0)
                {
                    Thread.Sleep(_throttleDelayMs);
                }
                break;
            case "unthrottle":
                _throttleDelayMs = 0;
                Emit("[CMD] Restored normal execution pace (0ms throttle)");
                SendPipeReply("UNTHROTTLED");
                break;
            case "flush":
                try
                {
                    string dir = Path.Combine(_storageDir, "ipc_mailboxes");
                    Directory.CreateDirectory(dir);
                    string file = Path.Combine(dir, $"pipe_flush_{_pid}_{DateTime.Now:HHmmss}.txt");
                    File.WriteAllText(file, $"Flushed via NamedPipe at {DateTime.UtcNow:O} from PID {_pid}");
                    Emit($"[CMD] Flushed IPC state -> {Path.GetFileName(file)}");
                    SendPipeReply($"FLUSHED file={Path.GetFileName(file)}");
                }
                catch (Exception ex)
                {
                    SendPipeReply($"FLUSH_ERR {ex.Message}");
                }
                break;
            case "alloc":
                int mb = parts.Length > 1 && int.TryParse(parts[1], out int parsed) ? Math.Clamp(parsed, 1, 1024) : 100;
                AllocateAndTouch(mb);
                Emit($"[CMD] Allocated and committed {mb} MB on the heap");
                Telemetry($"MEM {RetainedHeap.Sum(b => (long)b.Length) / (1024 * 1024)}");
                SendPipeReply($"ALLOCATED mb={mb}");
                break;
            case "spawn":
                Process? child = SpawnWorkerChild("subchild");
                if (child != null)
                {
                    Emit($"[CMD] Spawned sub-child PID={child.Id}");
                    Telemetry($"CHILD {child.Id}");
                    SendPipeReply($"SPAWNED childPid={child.Id}");
                }
                break;
            case "crash":
                Emit("[CMD] Crash requested -> simulating fatal fault (ExitCode=3)");
                SendPipeReply("CRASHING exitCode=3");
                Environment.Exit(3);
                break;
            case "exit":
                int code = parts.Length > 1 && int.TryParse(parts[1], out int c) ? c : 0;
                Emit($"[CMD] Exit requested (ExitCode={code})");
                SendPipeReply($"EXITING exitCode={code}");
                Environment.Exit(code);
                break;
            default:
                Emit($"[CMD] Unknown command '{verb}'. Try: ping | status | throttle | unthrottle | flush | alloc <MB> | spawn | crash | exit <code>");
                break;
        }
    }

    private static int RunNormalWorkload()
    {
        const int totalSteps = 4;
        for (int step = 1; step <= totalSteps; step++)
        {
            int percent = step * 25;
            Emit($"[STEP {step}/{totalSteps}] Computing SHA-256 verification block ({percent}%)...");
            PerformBoundedCpuWork(iterations: 45_000, seed: step);
            Thread.Sleep(550);
        }

        Emit("[DONE] Normal workload completed cleanly (ExitCode=0).");
        Environment.Exit(0);
        return 0;
    }

    private static int RunSlowWorkload()
    {
        const int totalSteps = 6;
        for (int step = 1; step <= totalSteps; step++)
        {
            int percent = (int)Math.Round(step * (100.0 / totalSteps));
            Emit($"[IO-WAIT {step}/{totalSteps}] Streaming buffered I/O chunk ({percent}%)...");
            Thread.Sleep(780);
        }

        Emit("[DONE] Slow I/O workload finished within threshold (ExitCode=0).");
        Environment.Exit(0);
        return 0;
    }

    private static int RunStorageIoWorkload()
    {
        string mailboxDir = Path.Combine(_storageDir, "ipc_mailboxes");
        string locksDir = Path.Combine(_storageDir, "locks");
        Directory.CreateDirectory(mailboxDir);
        Directory.CreateDirectory(locksDir);

        string mailboxPath = Path.Combine(mailboxDir, $"mailbox_{_pid}.dat");
        string lockPath = Path.Combine(locksDir, $"lock_{_pid}.lck");

        Emit($"[STORAGE] Acquiring exclusive OS file lock -> {Path.GetFileName(lockPath)}");
        using var lockStream = new FileStream(lockPath, FileMode.Create, FileAccess.ReadWrite, FileShare.None);

        byte[] payload = new byte[64 * 1024];
        Random.Shared.NextBytes(payload);
        string writeHash = Convert.ToHexString(SHA256.HashData(payload))[..16];

        Emit($"[STORAGE] Writing 64 KB IPC mailbox (SHA256={writeHash}...)");
        File.WriteAllBytes(mailboxPath, payload);
        Thread.Sleep(900);

        Emit("[STORAGE] Flushing OS buffers & verifying readback checksum...");
        byte[] readBack = File.ReadAllBytes(mailboxPath);
        string readHash = Convert.ToHexString(SHA256.HashData(readBack))[..16];
        Thread.Sleep(900);

        if (writeHash != readHash)
        {
            Emit("[ERR] Checksum mismatch on KernelStorage readback!");
            Environment.Exit(1);
            return 1;
        }

        Emit($"[STORAGE] Verified 64 KB artifact ({readHash}) & releasing lock.");
        lockStream.Close();
        TryDelete(lockPath);

        Emit("[DONE] Storage I/O workload completed cleanly (ExitCode=0).");
        Environment.Exit(0);
        return 0;
    }

    private static int RunMultiThreadBurstWorkload()
    {
        const int workerThreads = 4;
        Emit($"[BURST] Spawning {workerThreads} OS worker threads for parallel SHA-256 compute...");

        var threads = new List<Thread>(workerThreads);
        for (int t = 0; t < workerThreads; t++)
        {
            int threadIdx = t + 1;
            var thread = new Thread(() =>
            {
                for (int round = 1; round <= 3; round++)
                {
                    PerformBoundedCpuWork(iterations: 35_000, seed: threadIdx * 100 + round);
                    Thread.Sleep(350);
                }
            })
            {
                IsBackground = false,
                Name = $"WorkerBurst-{threadIdx}"
            };
            threads.Add(thread);
            thread.Start();
        }

        for (int s = 1; s <= 3; s++)
        {
            Thread.Sleep(850);
            Emit($"[BURST {s}/3] Active OS Threads={Process.GetCurrentProcess().Threads.Count} executing parallel blocks...");
        }

        foreach (Thread thread in threads)
        {
            thread.Join();
        }

        Emit("[DONE] Multi-thread CPU burst finished (ExitCode=0).");
        Environment.Exit(0);
        return 0;
    }

    private static int RunHangWorkload()
    {
        Emit("[WARN] Entering blocking lock / spin-loop...");

        Process? subChild = SpawnWorkerChild("subchild");
        if (subChild != null)
        {
            Emit($"[TREE] Spawned helper sub-child PID={subChild.Id} for process-tree termination test.");
            Telemetry($"CHILD {subChild.Id}");
        }

        long tick = 0;
        while (true)
        {
            tick++;
            if (tick % 4 == 0)
            {
                Emit($"[DEADLOCK] Still blocked on mutex 0x7FFE00A8 (tick={tick})...");
            }

            Thread.Sleep(1000);
        }
    }

    private static int RunSubChildHold()
    {
        while (true)
        {
            Thread.Sleep(1500);
        }
    }

    private static int RunGrandchildTree()
    {
        Emit("[TREE] Spawning 2 Gen-2 Grandchildren (each spawns 1 Gen-3 Great-Grandchild)...");
        var children = new List<Process>();
        for (int i = 1; i <= 2; i++)
        {
            Process? gc = SpawnWorkerChild("gen2_worker");
            if (gc != null)
            {
                children.Add(gc);
                Emit($"[TREE] Gen-2 Grandchild #{i} online -> PID={gc.Id}");
                Telemetry($"CHILD {gc.Id}");
            }
        }

        long tick = 0;
        while (true)
        {
            tick++;
            if (tick % 4 == 0)
            {
                int alive = children.Count(c => !c.HasExited);
                Emit($"[TREE] Root child alive (tick={tick}) | Active Gen-2 grandchildren: {alive}/{children.Count}");
            }
            Thread.Sleep(1000);
        }
    }

    private static int RunGen2Worker()
    {
        // Gen-2 grandchild spawns a Gen-3 great-grandchild and stays alive.
        SpawnWorkerChild("subchild");
        while (true)
        {
            Thread.Sleep(1200);
        }
    }

    private static int RunErrorWorkload()
    {
        Emit("[STEP 1/2] Initializing sector read buffer...");
        Thread.Sleep(750);
        Emit("[STEP 2/2] Verifying memory page alignment...");
        Thread.Sleep(750);
        Emit("[ERR] Simulated fault: Segmentation/I/O failure at sector 0x04F");
        Environment.Exit(1);
        return 1;
    }

    // ── New OS labs ─────────────────────────────────────────────────────────

    /// <summary>Retains and touches heap pages every tick: working set grows linearly.</summary>
    private static int RunMemoryLeakWorkload()
    {
        const int chunkMb = 12;
        const int ticks = 18;
        Emit($"[LEAK] Allocating {chunkMb} MB per tick and never freeing it (simulated leak)...");
        for (int i = 1; i <= ticks; i++)
        {
            AllocateAndTouch(chunkMb);
            long retainedMb = RetainedHeap.Sum(b => (long)b.Length) / (1024 * 1024);
            Telemetry($"MEM {retainedMb}");
            if (i % 3 == 0)
            {
                Emit($"[LEAK {i}/{ticks}] Retained heap = {retainedMb} MB (page faults rising)");
            }
            Thread.Sleep(450);
        }

        Emit("[DONE] Leak run complete; OS reclaims every page on exit (ExitCode=0).");
        Environment.Exit(0);
        return 0;
    }

    /// <summary>Single-threaded CPU spin. Under contention the work units show the scheduler's share.</summary>
    private static int RunCpuSpinWorkload()
    {
        Emit("[SPIN] Burning one CPU thread for 5.5s; work units reveal scheduler share...");
        var sw = Stopwatch.StartNew();
        long units = 0;
        long lastReport = 0;
        byte[] buffer = Encoding.UTF8.GetBytes($"spin-{_pid}");
        while (sw.ElapsedMilliseconds < 5500)
        {
            for (int i = 0; i < 2000; i++)
            {
                buffer = SHA256.HashData(buffer);
            }
            units++;
            if (sw.ElapsedMilliseconds - lastReport >= 500)
            {
                lastReport = sw.ElapsedMilliseconds;
                Telemetry($"WORK {units}");
            }
        }

        Telemetry($"WORK {units}");
        Emit($"[DONE] Spin finished with {units} work units (ExitCode=0).");
        Environment.Exit(0);
        return 0;
    }

    /// <summary>
    /// Acquires exclusive OS file locks in the given order ("R1,R2"). Two workers with opposite orders
    /// form a genuine circular wait: each holds one lock and retries the other forever.
    /// </summary>
    private static int RunDeadlockWorkload(string order)
    {
        string[] resources = order.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (resources.Length < 2)
        {
            resources = new[] { "R1", "R2" };
        }

        string locksDir = Path.Combine(_storageDir, "locks");
        Directory.CreateDirectory(locksDir);
        var held = new List<FileStream>();

        foreach (string resource in resources)
        {
            string path = Path.Combine(locksDir, $"deadlock_{resource}.lck");
            bool announcedWait = false;
            while (true)
            {
                try
                {
                    var stream = new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
                    held.Add(stream);
                    Telemetry($"LOCK HOLD {resource}");
                    Emit($"[LOCK] Acquired exclusive file lock {resource}");
                    break;
                }
                catch (IOException)
                {
                    if (!announcedWait)
                    {
                        announcedWait = true;
                        Telemetry($"LOCK WAIT {resource}");
                        Emit($"[LOCK] {resource} is held by another process -> blocking...");
                    }
                    Thread.Sleep(250);
                }
            }

            // Give the competing process time to grab its first lock -> circular wait.
            Thread.Sleep(900);
        }

        Emit("[LOCK] Acquired every lock; critical section running...");
        Thread.Sleep(1200);
        foreach (FileStream stream in held)
        {
            stream.Dispose();
        }
        foreach (string resource in resources)
        {
            Telemetry($"LOCK FREE {resource}");
        }

        Emit("[DONE] Released all locks (ExitCode=0).");
        Environment.Exit(0);
        return 0;
    }

    private const int BufferCapacity = 5;
    private const int ItemsToTransfer = 14;

    private static int RunProducer(string session)
    {
        using var sync = BoundedBufferSync.Open(session, BufferCapacity, _storageDir);
        Emit($"[PRODUCER] Using {sync.Mechanism}; buffer capacity={BufferCapacity}");
        for (int item = 1; item <= ItemsToTransfer; item++)
        {
            if (!sync.TryWaitEmpty(0))
            {
                Emit("[PRODUCER] Buffer FULL -> blocked on 'empty' semaphore");
                sync.WaitEmpty();
            }

            sync.CriticalSection(+1, $"item#{item} by PID {_pid}");
            int count = sync.SignalFull();
            Telemetry($"BUF {count}/{BufferCapacity}");
            Emit($"[PRODUCER] Produced item #{item} -> buffer {count}/{BufferCapacity}");
            Thread.Sleep(380);
        }

        Emit("[DONE] Producer finished (ExitCode=0).");
        Environment.Exit(0);
        return 0;
    }

    private static int RunConsumer(string session)
    {
        using var sync = BoundedBufferSync.Open(session, BufferCapacity, _storageDir);
        Emit($"[CONSUMER] Using {sync.Mechanism}; buffer capacity={BufferCapacity}");
        Thread.Sleep(1200);
        for (int item = 1; item <= ItemsToTransfer; item++)
        {
            if (!sync.TryWaitFull(0))
            {
                Emit("[CONSUMER] Buffer EMPTY -> blocked on 'full' semaphore");
                sync.WaitFull();
            }

            sync.CriticalSection(-1, $"consumed by PID {_pid}");
            int count = sync.SignalEmpty();
            Telemetry($"BUF {count}/{BufferCapacity}");
            Emit($"[CONSUMER] Consumed item #{item} -> buffer {count}/{BufferCapacity}");
            Thread.Sleep(item < 8 ? 820 : 260);
        }

        Emit("[DONE] Consumer finished (ExitCode=0).");
        Environment.Exit(0);
        return 0;
    }

    /// <summary>Spawns a grandchild, then exits WITHOUT waiting for it: the grandchild becomes an orphan.</summary>
    private static int RunOrphanParent()
    {
        Process? child = SpawnWorkerChild("orphan_child");
        if (child != null)
        {
            Emit($"[ORPHAN] Spawned grandchild PID={child.Id}; it will outlive me.");
            Telemetry($"CHILD {child.Id}");
        }

        Thread.Sleep(2500);
        Emit("[ORPHAN] Parent exiting now WITHOUT waiting for its child (ExitCode=0).");
        Environment.Exit(0);
        return 0;
    }

    private static int RunOrphanChild()
    {
        // Contained: self-terminates after 20s even if nobody adopts or reaps it.
        Thread.Sleep(20_000);
        return 0;
    }

    // ── Helpers ─────────────────────────────────────────────────────────────

    private static void AllocateAndTouch(int megabytes)
    {
        for (int m = 0; m < megabytes; m++)
        {
            byte[] block = new byte[1024 * 1024];
            for (int i = 0; i < block.Length; i += 4096)
            {
                block[i] = 1; // touch each page so it is committed to the working set
            }
            RetainedHeap.Add(block);
        }
    }

    private static void PerformBoundedCpuWork(int iterations, int seed)
    {
        byte[] buffer = Encoding.UTF8.GetBytes($"zombie-hunter-block-{seed}");
        for (int i = 0; i < iterations; i++)
        {
            buffer = SHA256.HashData(buffer);
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
            // Ignore cleanup failure.
        }
    }

    private static Process? SpawnWorkerChild(string mode)
    {
        try
        {
            string? processPath = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(processPath))
            {
                return null;
            }

            bool viaDotnet = processPath.EndsWith("dotnet", StringComparison.OrdinalIgnoreCase) ||
                             processPath.EndsWith("dotnet.exe", StringComparison.OrdinalIgnoreCase);
            var psi = new ProcessStartInfo
            {
                FileName = processPath,
                Arguments = viaDotnet ? $"\"{typeof(Program).Assembly.Location}\" {mode}" : mode,
                UseShellExecute = false,
                CreateNoWindow = true,
                // Own stdin pipe so the grandchild never steals the parent's command channel.
                RedirectStandardInput = true,
                RedirectStandardOutput = false,
                RedirectStandardError = false
            };

            return Process.Start(psi);
        }
        catch (Exception ex)
        {
            Emit($"[WARN] Could not spawn sub-process: {ex.Message}");
            return null;
        }
    }
}

/// <summary>
/// Cross-process bounded buffer. Windows: named counting semaphores (empty/full) + named mutex.
/// Elsewhere (named semaphores unsupported in .NET): named mutex + shared count file with polling.
/// The shared count always lives in KernelStorage/ipc_mailboxes so both processes see one buffer.
/// </summary>
internal sealed class BoundedBufferSync : IDisposable
{
    private readonly Mutex _mutex;
    private readonly Semaphore? _empty;
    private readonly Semaphore? _full;
    private readonly string _countPath;
    private readonly int _capacity;

    public string Mechanism => _empty != null
        ? "named semaphores (empty/full) + named mutex"
        : "named mutex + shared count file (polling)";

    private BoundedBufferSync(string session, int capacity, string storageDir)
    {
        _capacity = capacity;
        string safe = new string(session.Where(char.IsLetterOrDigit).ToArray());
        if (safe.Length == 0)
        {
            safe = "default";
        }

        _mutex = new Mutex(false, $"ZH_PC_MUTEX_{safe}");

        if (OperatingSystem.IsWindows())
        {
            _empty = new Semaphore(capacity, capacity, $"ZH_PC_EMPTY_{safe}");
            _full = new Semaphore(0, capacity, $"ZH_PC_FULL_{safe}");
        }

        string dir = Path.Combine(storageDir, "ipc_mailboxes");
        try
        {
            Directory.CreateDirectory(dir);
        }
        catch
        {
            dir = Path.GetTempPath();
        }
        _countPath = Path.Combine(dir, $"pc_buffer_{safe}.count");
    }

    public static BoundedBufferSync Open(string session, int capacity, string storageDir) => new(session, capacity, storageDir);

    public bool TryWaitEmpty(int ms) => _empty?.WaitOne(ms) ?? (ReadCount() < _capacity);
    public bool TryWaitFull(int ms) => _full?.WaitOne(ms) ?? (ReadCount() > 0);

    public void WaitEmpty()
    {
        if (_empty != null)
        {
            _empty.WaitOne();
            return;
        }
        while (ReadCount() >= _capacity)
        {
            Thread.Sleep(80);
        }
    }

    public void WaitFull()
    {
        if (_full != null)
        {
            _full.WaitOne();
            return;
        }
        while (ReadCount() <= 0)
        {
            Thread.Sleep(80);
        }
    }

    /// <summary>Releases 'full'; Semaphore.Release returns the previous count, so occupancy is exact.</summary>
    public int SignalFull() => _full != null ? Math.Min(_full.Release() + 1, _capacity) : ReadCount();

    /// <summary>Releases 'empty'; occupancy = capacity - free slots.</summary>
    public int SignalEmpty() => _empty != null ? Math.Max(_capacity - (_empty.Release() + 1), 0) : ReadCount();

    /// <summary>Critical section guarded by the named mutex: update the shared buffer state.</summary>
    public int CriticalSection(int delta, string note)
    {
        try
        {
            _mutex.WaitOne();
        }
        catch (AbandonedMutexException)
        {
            // Previous owner was killed inside the critical section; ownership passes to us.
        }

        try
        {
            int count = Math.Clamp(ReadCount() + delta, 0, _capacity);
            File.WriteAllText(_countPath, count.ToString());
            return count;
        }
        finally
        {
            _mutex.ReleaseMutex();
        }
    }

    private int ReadCount()
    {
        for (int attempt = 0; attempt < 5; attempt++)
        {
            try
            {
                return File.Exists(_countPath) && int.TryParse(File.ReadAllText(_countPath), out int c) ? c : 0;
            }
            catch (IOException)
            {
                Thread.Sleep(15);
            }
        }
        return 0;
    }

    public void Dispose()
    {
        _mutex.Dispose();
        _empty?.Dispose();
        _full?.Dispose();
    }
}
