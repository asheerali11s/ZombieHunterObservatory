using Godot;
using ZombieHunterObservatory.Core;
using ZombieHunterObservatory.UI;

namespace ZombieHunterObservatory.Visuals;

/// <summary>
/// Whole-system galaxy: every OS process as a star, laid out as a forest by parent PID.
/// The observatory and everything it spawned glow brighter.
/// </summary>
public partial class GalaxyView : Node3D
{
    private const int MaxLabels = 14;

    private MultiMeshInstance3D _stars = null!;
    private MeshInstance3D _links = null!;
    private readonly List<Label3D> _labels = new();
    private ProcessSupervisor _supervisor = null!;
    private double _lastLayoutSnapshotTime = -1;

    public int ProcessCount { get; private set; }
    public int RootCount { get; private set; }
    public int OwnTreeCount { get; private set; }

    public void Initialize(ProcessSupervisor supervisor)
    {
        _supervisor = supervisor;

        var starMaterial = new StandardMaterial3D
        {
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
            VertexColorUseAsAlbedo = true
        };
        _stars = new MultiMeshInstance3D
        {
            Multimesh = new MultiMesh
            {
                TransformFormat = MultiMesh.TransformFormatEnum.Transform3D,
                UseColors = true,
                Mesh = new SphereMesh { Radius = 0.11f, Height = 0.22f, RadialSegments = 8, Rings = 4, Material = starMaterial }
            },
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off
        };
        AddChild(_stars);

        _links = new MeshInstance3D { CastShadow = GeometryInstance3D.ShadowCastingSetting.Off };
        AddChild(_links);

        for (int i = 0; i < MaxLabels; i++)
        {
            Label3D label = FxFactory.CreateLabel("", 20, ThemePalette.TextSecondary);
            label.Visible = false;
            AddChild(label);
            _labels.Add(label);
        }
    }

    public override void _Process(double delta)
    {
        if (!Visible)
        {
            return;
        }

        RotateY((float)delta * 0.025f);
        if (_supervisor.Tree.LastSnapshotSessionTime - _lastLayoutSnapshotTime >= 1.0)
        {
            _lastLayoutSnapshotTime = _supervisor.Tree.LastSnapshotSessionTime;
            Rebuild(_supervisor.Tree.LastSnapshot);
        }
    }

    private void Rebuild(IReadOnlyList<OsProcessInfo> snapshot)
    {
        if (snapshot.Count == 0)
        {
            return;
        }

        var byPid = snapshot.GroupBy(p => p.Pid).ToDictionary(g => g.Key, g => g.First());
        var children = new Dictionary<int, List<int>>();
        var roots = new List<int>();
        foreach (OsProcessInfo p in byPid.Values)
        {
            if (p.ParentPid == p.Pid || !byPid.ContainsKey(p.ParentPid))
            {
                roots.Add(p.Pid);
                continue;
            }
            if (!children.TryGetValue(p.ParentPid, out List<int>? list))
            {
                children[p.ParentPid] = list = new List<int>();
            }
            list.Add(p.Pid);
        }

        var subtree = new Dictionary<int, int>();
        int Size(int pid, int depth)
        {
            if (depth > 32)
            {
                return 1;
            }
            int s = 1;
            if (children.TryGetValue(pid, out List<int>? kids))
            {
                foreach (int k in kids)
                {
                    s += Size(k, depth + 1);
                }
            }
            subtree[pid] = s;
            return s;
        }
        foreach (int r in roots)
        {
            Size(r, 0);
        }
        roots = roots.OrderByDescending(r => subtree.GetValueOrDefault(r, 1)).ToList();

        // Our own tree: the observatory process and everything below it.
        int self = _supervisor.ParentPid;
        var own = new HashSet<int>();
        var stack = new Stack<int>();
        stack.Push(self);
        while (stack.Count > 0)
        {
            int pid = stack.Pop();
            if (!own.Add(pid))
            {
                continue;
            }
            if (children.TryGetValue(pid, out List<int>? kids))
            {
                foreach (int k in kids)
                {
                    stack.Push(k);
                }
            }
        }
        foreach (DescendantInfo d in _supervisor.Tree.Descendants.Where(d => d.Alive))
        {
            own.Add(d.Pid);
        }

        var positions = new Dictionary<int, Vector3>();
        var depths = new Dictionary<int, int>();
        void Place(int pid, Vector3 at, int depth, float spread)
        {
            if (positions.ContainsKey(pid) || depth > 12)
            {
                return;
            }
            positions[pid] = at;
            depths[pid] = depth;
            if (!children.TryGetValue(pid, out List<int>? kids))
            {
                return;
            }

            float radius = spread * (0.9f + 0.18f * Mathf.Sqrt(kids.Count));
            for (int i = 0; i < kids.Count; i++)
            {
                float angle = Mathf.Tau * i / kids.Count + depth * 0.7f;
                Vector3 offset = new(Mathf.Cos(angle) * radius, 0.55f, Mathf.Sin(angle) * radius);
                Place(kids[i], at + offset, depth + 1, Mathf.Max(0.35f, spread * 0.6f));
            }
        }

        for (int i = 0; i < roots.Count; i++)
        {
            float r = 9.5f + 2.1f * Mathf.Sqrt(i);
            float a = i * 2.39996f;
            float y = -1.0f + (i % 5) * 0.25f;
            Place(roots[i], new Vector3(Mathf.Cos(a) * r, y, Mathf.Sin(a) * r), 0, 1.1f);
        }

        // Stars
        MultiMesh mm = _stars.Multimesh;
        mm.InstanceCount = positions.Count;
        int index = 0;
        foreach ((int pid, Vector3 pos) in positions)
        {
            bool mine = own.Contains(pid);
            float scale = pid == self ? 3.2f : mine ? 1.9f : 1f + Mathf.Min(1.5f, Mathf.Log(subtree.GetValueOrDefault(pid, 1)) * 0.35f);
            Color color = pid == self
                ? ThemePalette.ParentCrimson
                : mine
                    ? ThemePalette.RunningNormal.Lightened(0.2f)
                    : new Color(0.35f, 0.45f, 0.7f).Lerp(new Color(0.6f, 0.5f, 0.9f), Mathf.Min(1f, depths[pid] / 5f));
            mm.SetInstanceTransform(index, new Transform3D(Basis.Identity.Scaled(Vector3.One * scale), pos));
            mm.SetInstanceColor(index, color);
            index++;
        }

        // Parent-child links
        var mesh = new ImmediateMesh();
        var linkMaterial = new StandardMaterial3D
        {
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
            VertexColorUseAsAlbedo = true,
            Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
            BlendMode = BaseMaterial3D.BlendModeEnum.Add
        };
        mesh.SurfaceBegin(Mesh.PrimitiveType.Lines, linkMaterial);
        int lineCount = 0;
        foreach ((int pid, Vector3 pos) in positions)
        {
            OsProcessInfo info = byPid[pid];
            if (positions.TryGetValue(info.ParentPid, out Vector3 parentPos) && info.ParentPid != pid)
            {
                Color c = own.Contains(pid) ? ThemePalette.RunningNormal.WithAlpha(0.8f) : new Color(0.3f, 0.4f, 0.65f, 0.28f);
                mesh.SurfaceSetColor(c);
                mesh.SurfaceAddVertex(parentPos);
                mesh.SurfaceSetColor(c);
                mesh.SurfaceAddVertex(pos);
                lineCount++;
            }
        }
        if (lineCount == 0)
        {
            mesh.SurfaceAddVertex(Vector3.Zero);
            mesh.SurfaceAddVertex(Vector3.Zero);
        }
        mesh.SurfaceEnd();
        _links.Mesh = mesh;

        // Labels: the observatory first, then the largest process families.
        var labelled = new List<int>();
        if (positions.ContainsKey(self))
        {
            labelled.Add(self);
        }
        labelled.AddRange(roots.Where(r => r != self).Take(MaxLabels - labelled.Count));
        for (int i = 0; i < _labels.Count; i++)
        {
            Label3D label = _labels[i];
            if (i >= labelled.Count)
            {
                label.Visible = false;
                continue;
            }

            int pid = labelled[i];
            label.Visible = true;
            label.Position = positions[pid] + Vector3.Up * (pid == self ? 0.9f : 0.55f);
            int family = subtree.GetValueOrDefault(pid, 1);
            label.Text = pid == self
                ? $"THIS OBSERVATORY · PID {pid}\n{own.Count - 1} descendant process(es)"
                : $"{byPid[pid].Name}{(family > 1 ? $"  ({family})" : "")}";
            label.Modulate = pid == self ? ThemePalette.ParentCrimson.Lightened(0.3f) : ThemePalette.TextSecondary;
            label.FontSize = pid == self ? 26 : 18;
        }

        ProcessCount = positions.Count;
        RootCount = roots.Count;
        OwnTreeCount = own.Count;
    }
}
