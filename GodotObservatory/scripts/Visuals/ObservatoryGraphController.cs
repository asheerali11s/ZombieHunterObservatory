using Godot;
using ZombieHunterObservatory.Core;
using ZombieHunterObservatory.UI;

namespace ZombieHunterObservatory.Visuals;

public enum TopologyFilter
{
    All,
    Running,
    Zombie,
    Hung,
    Exited
}

public partial class ObservatoryGraphController : Node3D
{
    private readonly Dictionary<int, ProcessNodeVisual> _nodeVisuals = new();
    private readonly Dictionary<int, TetherLink3D> _tethers = new();
    private readonly List<int> _spawnOrder = new();

    private ProcessSupervisor _supervisor = null!;
    private PackedScene _childNodeScene = null!;
    private Node3D _parentKernelNode = null!;
    private MeshInstance3D _crimsonRing = null!;
    private MeshInstance3D _outerRing = null!;
    private Label3D _kernelBadge = null!;
    private Node3D _nodesContainer = null!;
    private Node3D _linksContainer = null!;
    private MeshInstance3D _floorGrid = null!;

    public const float FloorY = -1.6f;
    private const double StorageRefreshInterval = 0.5;
    private double _storageRefreshTimer;
    private int _cachedStorageFiles;

    public int? SelectedPid { get; private set; }
    public TopologyFilter ActiveFilter { get; set; } = TopologyFilter.All;

    public event Action<int?>? SelectionChanged;

    public override void _Ready()
    {
        _supervisor = GetParent().GetNode<ProcessSupervisor>("ProcessSupervisor");
        _childNodeScene = GD.Load<PackedScene>("res://scenes/ChildProcessNode.tscn");

        _parentKernelNode = GetNode<Node3D>("ParentKernelNode");
        _crimsonRing = _parentKernelNode.GetNode<MeshInstance3D>("CrimsonRing");
        _outerRing = _parentKernelNode.GetNode<MeshInstance3D>("OuterRing");
        _kernelBadge = _parentKernelNode.GetNode<Label3D>("KernelBadge");
        _nodesContainer = GetNode<Node3D>("NodesContainer");
        _linksContainer = GetNode<Node3D>("LinksContainer");
        _floorGrid = GetNode<MeshInstance3D>("FloorGrid");

        _kernelBadge.Font = UiFonts.SansSemibold;
        _kernelBadge.FontSize = 30;
        _kernelBadge.OutlineSize = 10;
        _kernelBadge.Modulate = ThemePalette.TextPrimary;

        _parentKernelNode.Position = new Vector3(0, 1.35f, 0);
        BuildFloorGridAndOrbits();

        _supervisor.ChildSpawned += OnChildSpawned;
        _supervisor.ChildStdoutReceived += OnChildStdoutReceived;
        _supervisor.ChildPipePacket += OnChildPipePacket;
    }

    public void SelectNode(int? pid)
    {
        SelectedPid = pid;
        SelectionChanged?.Invoke(pid);
    }

    public Vector3? GetNodeWorldPosition(int pid)
    {
        return _nodeVisuals.TryGetValue(pid, out ProcessNodeVisual? visual)
            ? visual.GlobalPosition
            : null;
    }

    public override void _Process(double delta)
    {
        _crimsonRing.RotateY((float)delta * 0.75f);
        _crimsonRing.RotateZ((float)delta * 0.25f);
        _outerRing.RotateY((float)-delta * 0.45f);

        (int running, int zombie, int hung, _) = _supervisor.GetStateCounts();
        int activeTotal = running + zombie + hung;
        // Storage stats walk the disk; refresh on an interval instead of every frame.
        _storageRefreshTimer -= delta;
        if (_storageRefreshTimer <= 0)
        {
            _storageRefreshTimer = StorageRefreshInterval;
            (_cachedStorageFiles, _) = _supervisor.Storage.GetStorageStats();
        }

        string badge = $"KERNEL PARENT  ·  PID {_supervisor.ParentPid}\n{activeTotal} active  ·  {_cachedStorageFiles} stored file(s)";
        if (_kernelBadge.Text != badge)
        {
            _kernelBadge.Text = badge;
        }

        UpdateOrbitalLayout();

        foreach (int pid in _spawnOrder)
        {
            ProcessRecord? record = _supervisor.GetRecord(pid);
            if (record == null)
            {
                continue;
            }

            if (_nodeVisuals.TryGetValue(pid, out ProcessNodeVisual? nodeVisual))
            {
                bool isSelected = SelectedPid == pid;
                bool matches = MatchesFilter(record, ActiveFilter);
                nodeVisual.UpdateVisual(record, isSelected, matches, delta);

                if (_tethers.TryGetValue(pid, out TetherLink3D? tether))
                {
                    tether.UpdateLink(_parentKernelNode.GlobalPosition, nodeVisual.GlobalPosition, record, isSelected, matches, delta);
                }
            }
        }
    }

    private void OnChildSpawned(ProcessRecord record)
    {
        var visual = _childNodeScene.Instantiate<ProcessNodeVisual>();
        _nodesContainer.AddChild(visual);

        int index = _spawnOrder.Count;
        _spawnOrder.Add(record.Pid);
        Vector3 initialPos = Compute3DProcessPosition(record, index, Math.Max(1, _spawnOrder.Count), isArchived: false);
        visual.Initialize(record, initialPos, index);
        _nodeVisuals[record.Pid] = visual;

        var tether = new TetherLink3D();
        _linksContainer.AddChild(tether);
        _tethers[record.Pid] = tether;

        if (SelectedPid == null)
        {
            SelectNode(record.Pid);
        }
    }

    private void OnChildStdoutReceived(int pid, string line)
    {
        if (_nodeVisuals.TryGetValue(pid, out ProcessNodeVisual? visual))
        {
            visual.TriggerStdoutPulse();
        }

        ProcessRecord? record = _supervisor.GetRecord(pid);
        if (record != null && _tethers.TryGetValue(pid, out TetherLink3D? tether))
        {
            tether.SpawnDataPacketPulse(ThemePalette.GetStateColor(record));
        }
    }

    private void OnChildPipePacket(int pid, string packet, bool isTx)
    {
        if (_nodeVisuals.TryGetValue(pid, out ProcessNodeVisual? visual))
        {
            visual.TriggerStdoutPulse();
        }

        if (_tethers.TryGetValue(pid, out TetherLink3D? tether))
        {
            if (isTx)
            {
                tether.SpawnTxPacketPulse(ThemePalette.PriorityAccent);
            }
            else
            {
                tether.SpawnDataPacketPulse(ThemePalette.RunningStorage);
            }
        }
    }

    private void UpdateOrbitalLayout()
    {
        var activePids = new List<int>();
        var archivedPids = new List<int>();

        foreach (int pid in _spawnOrder)
        {
            ProcessRecord? record = _supervisor.GetRecord(pid);
            if (record == null)
            {
                continue;
            }

            if (record.State is ProcessState.Exited or ProcessState.Terminated)
            {
                archivedPids.Add(pid);
            }
            else
            {
                activePids.Add(pid);
            }
        }

        for (int i = 0; i < activePids.Count; i++)
        {
            if (_nodeVisuals.TryGetValue(activePids[i], out ProcessNodeVisual? visual) &&
                _supervisor.GetRecord(activePids[i]) is ProcessRecord rec)
            {
                visual.TargetPosition = Compute3DProcessPosition(rec, i, activePids.Count, isArchived: false);
            }
        }

        for (int i = 0; i < archivedPids.Count; i++)
        {
            if (_nodeVisuals.TryGetValue(archivedPids[i], out ProcessNodeVisual? visual) &&
                _supervisor.GetRecord(archivedPids[i]) is ProcessRecord rec)
            {
                visual.TargetPosition = Compute3DProcessPosition(rec, i, archivedPids.Count, isArchived: true);
            }
        }
    }

    private static Vector3 Compute3DProcessPosition(ProcessRecord record, int index, int count, bool isArchived)
    {
        if (isArchived)
        {
            float archAngle = 0.4f + (Mathf.Tau * index / Math.Max(1, count));
            float archY = -0.75f + Mathf.Sin(index * 1.4f) * 0.35f;
            return new Vector3(Mathf.Cos(archAngle) * 8.8f, archY, Mathf.Sin(archAngle) * 8.8f);
        }

        // True 3D multi-plane distribution by workload/state tier + helical vertical spread.
        float tierY = record.State == ProcessState.Hung
            ? 3.1f
            : record.State == ProcessState.Zombie
                ? 0.25f
                : record.Mode switch
                {
                    WorkerMode.Burst or WorkerMode.Spin or WorkerMode.GrandchildTree or WorkerMode.Deadlock => 2.65f,
                    WorkerMode.IoStorage or WorkerMode.Slow or WorkerMode.Leak or WorkerMode.Error => 0.15f,
                    _ => 1.45f
                };

        float baseRadius = count <= 6 ? 4.4f : 4.8f + (index % 3) * 1.15f;
        float angle = (Mathf.Tau * index / Math.Max(1, count)) + (index % 2) * 0.18f;
        float helixOffset = Mathf.Sin(index * 2.1f) * 0.55f;
        return new Vector3(Mathf.Cos(angle) * baseRadius, tierY + helixOffset, Mathf.Sin(angle) * baseRadius);
    }

    private static bool MatchesFilter(ProcessRecord record, TopologyFilter filter) => filter switch
    {
        TopologyFilter.All => true,
        TopologyFilter.Running => record.State == ProcessState.Running,
        TopologyFilter.Zombie => record.State == ProcessState.Zombie,
        TopologyFilter.Hung => record.State == ProcessState.Hung,
        TopologyFilter.Exited => record.State is ProcessState.Exited or ProcessState.Terminated,
        _ => true
    };

    private void BuildFloorGridAndOrbits()
    {
        // Procedural floor grid (anti-aliased, distance-faded, with a kernel glow + ripple).
        var floorShader = GD.Load<Shader>("res://assets/shaders/FloorGrid.gdshader");
        var floorMaterial = new ShaderMaterial { Shader = floorShader };
        _floorGrid.Mesh = new PlaneMesh { Size = new Vector2(56, 56) };
        _floorGrid.MaterialOverride = floorMaterial;
        _floorGrid.Position = new Vector3(0, FloorY, 0);
        _floorGrid.CastShadow = GeometryInstance3D.ShadowCastingSetting.Off;

        // Multi-elevation 3D orbit rings: high-compute, mid-kernel, low-I/O, and outer archive.
        var ringShader = GD.Load<Shader>("res://assets/shaders/OrbitRing.gdshader");
        AddOrbitRing(ringShader, 4.4f, 2.65f, ThemePalette.RunningBurst, 0.34f, 0.07f);
        AddOrbitRing(ringShader, 5.2f, 1.45f, ThemePalette.RunningNormal, 0.42f, -0.055f);
        AddOrbitRing(ringShader, 6.2f, 0.15f, ThemePalette.RunningStorage, 0.28f, 0.04f);
        AddOrbitRing(ringShader, 8.8f, -0.75f, ThemePalette.TerminatedMuted, 0.30f, 0.025f);

        BuildAmbientDust();
    }

    private void AddOrbitRing(Shader shader, float radius, float y, Color color, float intensity, float sweepSpeed)
    {
        var material = new ShaderMaterial { Shader = shader };
        material.SetShaderParameter("ring_color", color);
        material.SetShaderParameter("intensity", intensity);
        material.SetShaderParameter("sweep_speed", sweepSpeed);
        material.SetShaderParameter("dash_count", Mathf.Round(radius * 18.0f));

        var ring = new MeshInstance3D
        {
            Mesh = new TorusMesh
            {
                InnerRadius = radius - 0.018f,
                OuterRadius = radius + 0.018f,
                Rings = 160,
                RingSegments = 4
            },
            MaterialOverride = material,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
            Position = new Vector3(0, y, 0),
            Scale = new Vector3(1, 0.15f, 1)
        };
        AddChild(ring);
    }

    private void BuildAmbientDust()
    {
        var dustMaterial = new StandardMaterial3D
        {
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
            Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
            BlendMode = BaseMaterial3D.BlendModeEnum.Add,
            BillboardMode = BaseMaterial3D.BillboardModeEnum.Particles,
            VertexColorUseAsAlbedo = true,
            AlbedoTexture = new GradientTexture2D
            {
                Width = 32,
                Height = 32,
                Fill = GradientTexture2D.FillEnum.Radial,
                FillFrom = new Vector2(0.5f, 0.5f),
                FillTo = new Vector2(1.0f, 0.5f),
                Gradient = new Gradient
                {
                    Offsets = new[] { 0.0f, 0.35f, 1.0f },
                    Colors = new[] { Colors.White, new Color(1, 1, 1, 0.35f), new Color(1, 1, 1, 0) }
                }
            }
        };

        var ramp = new Gradient();
        ramp.SetColor(0, new Color(0.5f, 0.75f, 1.0f, 0.0f));
        ramp.SetColor(1, new Color(0.5f, 0.75f, 1.0f, 0.0f));
        ramp.AddPoint(0.25f, new Color(0.55f, 0.8f, 1.0f, 0.55f));
        ramp.AddPoint(0.75f, new Color(0.45f, 0.6f, 1.0f, 0.4f));

        var dust = new CpuParticles3D
        {
            Amount = 220,
            Lifetime = 16.0,
            Preprocess = 16.0,
            Mesh = new QuadMesh { Size = new Vector2(0.07f, 0.07f), Material = dustMaterial },
            EmissionShape = CpuParticles3D.EmissionShapeEnum.Box,
            EmissionBoxExtents = new Vector3(13, 4, 13),
            Direction = Vector3.Up,
            Spread = 180.0f,
            Gravity = Vector3.Zero,
            InitialVelocityMin = 0.04f,
            InitialVelocityMax = 0.18f,
            ScaleAmountMin = 0.5f,
            ScaleAmountMax = 1.3f,
            ColorRamp = ramp,
            Position = new Vector3(0, 2.0f, 0),
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off
        };
        AddChild(dust);
    }
}
