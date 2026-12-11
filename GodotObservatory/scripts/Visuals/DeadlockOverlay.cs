using Godot;
using ZombieHunterObservatory.Core;
using ZombieHunterObservatory.UI;

namespace ZombieHunterObservatory.Visuals;

/// <summary>
/// 3D resource-allocation graph: resources are cubes above the kernel; assignment edges run
/// resource -> holder, request edges run waiter -> resource. Edges on a circular wait pulse red.
/// </summary>
public partial class DeadlockOverlay : Node3D
{
    private readonly Dictionary<string, (MeshInstance3D Cube, StandardMaterial3D Material, Label3D Label)> _resources = new();
    private readonly List<(MeshInstance3D Beam, StandardMaterial3D Material, MeshInstance3D Head)> _edges = new();
    private Label3D _banner = null!;
    private double _time;

    public override void _Ready()
    {
        _banner = FxFactory.CreateLabel("", 30, ThemePalette.DeadlockRed);
        _banner.Position = new Vector3(0, 4.4f, 0);
        _banner.Visible = false;
        AddChild(_banner);
    }

    public static string DisplayName(string resource)
    {
        // "L3R1" -> "R1 · lab 3"
        int r = resource.IndexOf('R');
        return resource.StartsWith('L') && r > 1 ? $"{resource[r..]} · lab {resource[1..r]}" : resource;
    }

    public void UpdateOverlay(DeadlockReport report, Func<int, Vector3?> processPosition, double delta)
    {
        _time += delta;
        Visible = report.HasActivity;
        if (!Visible)
        {
            return;
        }

        // Resource cubes on a ring above the kernel.
        var wanted = report.Resources;
        foreach (string stale in _resources.Keys.Except(wanted).ToList())
        {
            _resources[stale].Cube.QueueFree();
            _resources[stale].Label.QueueFree();
            _resources.Remove(stale);
        }

        var cycleResources = new HashSet<string>(report.CycleResources);
        var cyclePids = new HashSet<int>(report.CyclePids);
        var resourcePos = new Dictionary<string, Vector3>();
        for (int i = 0; i < wanted.Count; i++)
        {
            string res = wanted[i];
            if (!_resources.TryGetValue(res, out var entry))
            {
                StandardMaterial3D mat = FxFactory.Glow(ThemePalette.RunningLocker, 2.4f);
                var cube = new MeshInstance3D
                {
                    Mesh = new BoxMesh { Size = Vector3.One * 0.44f },
                    MaterialOverride = mat,
                    CastShadow = GeometryInstance3D.ShadowCastingSetting.Off
                };
                AddChild(cube);
                Label3D label = FxFactory.CreateLabel(DisplayName(res), 20, ThemePalette.RunningLocker);
                AddChild(label);
                entry = (cube, mat, label);
                _resources[res] = entry;
            }

            float angle = Mathf.Tau * i / Math.Max(1, wanted.Count) + 0.4f;
            float radius = wanted.Count == 1 ? 0f : 1.9f;
            var pos = new Vector3(Mathf.Cos(angle) * radius, 2.9f, Mathf.Sin(angle) * radius);
            resourcePos[res] = pos;

            entry.Cube.Position = entry.Cube.Position.Lerp(pos, (float)Math.Clamp(delta * 5, 0, 1));
            entry.Cube.RotateY((float)delta * 0.9f);
            entry.Cube.RotateX((float)delta * 0.5f);
            entry.Label.Position = entry.Cube.Position + Vector3.Up * 0.5f;

            bool onCycle = cycleResources.Contains(res);
            Color c = onCycle ? ThemePalette.DeadlockRed : ThemePalette.RunningLocker;
            float pulse = onCycle ? 1.5f + 1.5f * Mathf.Abs(Mathf.Sin((float)_time * 6f)) : 2.2f;
            entry.Material.AlbedoColor = c;
            entry.Material.Emission = c;
            entry.Material.EmissionEnergyMultiplier = pulse;
            entry.Label.Modulate = c.Lightened(0.25f);
        }

        // Edges
        var edges = new List<(Vector3 From, Vector3 To, Color Color, float Thickness)>();
        foreach ((string res, int pid) in report.Holds)
        {
            if (processPosition(pid) is Vector3 p && resourcePos.TryGetValue(res, out Vector3 r))
            {
                bool hot = cyclePids.Contains(pid) && cycleResources.Contains(res);
                edges.Add((_resources[res].Cube.Position, p, hot ? ThemePalette.DeadlockRed : ThemePalette.RunningProducer, hot ? 2.2f : 1.4f));
            }
        }
        foreach ((int pid, string res) in report.Waits)
        {
            if (processPosition(pid) is Vector3 p && resourcePos.ContainsKey(res))
            {
                bool hot = cyclePids.Contains(pid);
                edges.Add((p, _resources[res].Cube.Position, hot ? ThemePalette.DeadlockRed : ThemePalette.PriorityAccent, hot ? 2.2f : 1.2f));
            }
        }

        while (_edges.Count < edges.Count)
        {
            StandardMaterial3D mat = FxFactory.Additive(Colors.White);
            MeshInstance3D beam = FxFactory.CreateBeam(mat, 0.03f);
            var head = new MeshInstance3D
            {
                Mesh = new CylinderMesh { TopRadius = 0f, BottomRadius = 0.11f, Height = 0.26f, RadialSegments = 10 },
                MaterialOverride = mat,
                CastShadow = GeometryInstance3D.ShadowCastingSetting.Off
            };
            AddChild(beam);
            AddChild(head);
            _edges.Add((beam, mat, head));
        }

        for (int i = 0; i < _edges.Count; i++)
        {
            (MeshInstance3D beam, StandardMaterial3D mat, MeshInstance3D head) = _edges[i];
            if (i >= edges.Count)
            {
                beam.Visible = false;
                head.Visible = false;
                continue;
            }

            (Vector3 from, Vector3 to, Color color, float thickness) = edges[i];
            Vector3 dir = (to - from).Normalized();
            Vector3 end = to - dir * 0.32f;
            FxFactory.OrientBeam(beam, ToGlobal(from), ToGlobal(end), thickness);
            float flicker = color == ThemePalette.DeadlockRed ? 0.55f + 0.45f * Mathf.Abs(Mathf.Sin((float)_time * 6f)) : 0.75f;
            mat.AlbedoColor = color.WithAlpha(flicker);

            head.Visible = true;
            Vector3 up = Mathf.Abs(dir.Dot(Vector3.Up)) > 0.99f ? Vector3.Forward : Vector3.Up;
            head.GlobalTransform = new Transform3D(Basis.LookingAt(dir, up) * new Basis(Vector3.Right, -Mathf.Pi * 0.5f), ToGlobal(end));
        }

        _banner.Visible = report.HasCycle;
        if (report.HasCycle)
        {
            _banner.Text = "DEADLOCK · CIRCULAR WAIT\n" + string.Join("  →  ", report.CyclePids.Select((p, i) => $"PID {p} ⟶ {DisplayName(report.CycleResources[i])}"));
            _banner.Modulate = ThemePalette.DeadlockRed.Lightened(0.15f).WithAlpha(0.7f + 0.3f * Mathf.Abs(Mathf.Sin((float)_time * 3f)));
        }
    }
}
