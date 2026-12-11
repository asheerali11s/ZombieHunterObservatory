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

        BuildFloorGrid();

        _supervisor.ChildSpawned += OnChildSpawned;
        _supervisor.ChildStdoutReceived += OnChildStdoutReceived;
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
        _kernelBadge.Text = $"KERNEL PARENT | PID: {_supervisor.ParentPid}\nActive Children: {activeTotal}";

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
        Vector3 initialPos = ComputeOrbitPosition(index, Math.Max(1, _spawnOrder.Count), isArchived: false);
        visual.Initialize(record, initialPos, index);
        _nodeVisuals[record.Pid] = visual;

        var tether = new TetherLink3D();
        _linksContainer.AddChild(tether);
        _tethers[record.Pid] = tether;

        // Auto-select newly spawned node if nothing is currently selected.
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
            if (_nodeVisuals.TryGetValue(activePids[i], out ProcessNodeVisual? visual))
            {
                visual.TargetPosition = ComputeOrbitPosition(i, activePids.Count, isArchived: false);
            }
        }

        for (int i = 0; i < archivedPids.Count; i++)
        {
            if (_nodeVisuals.TryGetValue(archivedPids[i], out ProcessNodeVisual? visual))
            {
                visual.TargetPosition = ComputeOrbitPosition(i, archivedPids.Count, isArchived: true);
            }
        }
    }

    private static Vector3 ComputeOrbitPosition(int index, int count, bool isArchived)
    {
        float baseRadius = isArchived ? 8.8f : (count <= 6 ? 4.4f : 5.2f + (index % 2) * 1.6f);
        float angleOffset = isArchived ? 0.4f : 0.0f;
        float angle = angleOffset + (Mathf.Tau * index / Math.Max(1, count));
        float height = isArchived ? -0.45f : Mathf.Sin(index * 1.9f) * 0.65f;
        return new Vector3(Mathf.Cos(angle) * baseRadius, height, Mathf.Sin(angle) * baseRadius);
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

    private void BuildFloorGrid()
    {
        var mesh = new ImmediateMesh();
        var mat = new StandardMaterial3D
        {
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
            AlbedoColor = ThemePalette.GridLine
        };

        const int halfExtent = 16;
        const float step = 2.0f;
        const float y = -1.6f;

        mesh.SurfaceBegin(Mesh.PrimitiveType.Lines, mat);
        for (int i = -halfExtent; i <= halfExtent; i += 2)
        {
            float coord = i * (step * 0.5f);
            mesh.SurfaceAddVertex(new Vector3(-halfExtent, y, coord));
            mesh.SurfaceAddVertex(new Vector3(halfExtent, y, coord));

            mesh.SurfaceAddVertex(new Vector3(coord, y, -halfExtent));
            mesh.SurfaceAddVertex(new Vector3(coord, y, halfExtent));
        }
        mesh.SurfaceEnd();

        _floorGrid.Mesh = mesh;
    }
}
