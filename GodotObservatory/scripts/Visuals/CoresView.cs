using Godot;
using ZombieHunterObservatory.Core;
using ZombieHunterObservatory.UI;

namespace ZombieHunterObservatory.Visuals;

/// <summary>
/// One tower per logical CPU core, height = live utilisation sampled from the kernel
/// (NtQuerySystemInformation / /proc/stat). Core-0-pinned processes orbit tower 0.
/// </summary>
public partial class CoresView : Node3D
{
    private const int MaxCores = 32;
    private const float MaxHeight = 4.2f;

    private readonly List<MeshInstance3D> _bars = new();
    private readonly List<StandardMaterial3D> _barMaterials = new();
    private readonly List<Label3D> _labels = new();
    private readonly List<float> _heights = new();
    private ProcessSupervisor _supervisor = null!;
    private MeshInstance3D _core0Ring = null!;

    public void Initialize(ProcessSupervisor supervisor)
    {
        _supervisor = supervisor;
        int count = Math.Clamp(System.Environment.ProcessorCount, 1, MaxCores);

        for (int i = 0; i < count; i++)
        {
            Vector3 basePos = CoreBasePosition(i, count);

            var plinth = new MeshInstance3D
            {
                Mesh = new BoxMesh { Size = new Vector3(0.62f, 0.06f, 0.62f) },
                MaterialOverride = FxFactory.Glow(ThemePalette.BorderStrong, 0.6f, transparent: false),
                Position = basePos,
                CastShadow = GeometryInstance3D.ShadowCastingSetting.Off
            };
            AddChild(plinth);

            StandardMaterial3D material = FxFactory.Glow(ThemePalette.RunningNormal, 1.8f);
            var bar = new MeshInstance3D
            {
                Mesh = new BoxMesh { Size = new Vector3(0.46f, 1f, 0.46f) },
                MaterialOverride = material,
                Position = basePos,
                CastShadow = GeometryInstance3D.ShadowCastingSetting.Off
            };
            AddChild(bar);
            _bars.Add(bar);
            _barMaterials.Add(material);
            _heights.Add(0.05f);

            Label3D label = FxFactory.CreateLabel($"CPU{i}", 16, ThemePalette.TextSecondary);
            label.Position = basePos + Vector3.Up * 0.4f;
            AddChild(label);
            _labels.Add(label);
        }

        _core0Ring = new MeshInstance3D
        {
            Mesh = new TorusMesh { InnerRadius = 1.05f, OuterRadius = 1.1f, Rings = 64, RingSegments = 4 },
            MaterialOverride = FxFactory.Additive(ThemePalette.PriorityAccent.WithAlpha(0.7f)),
            Position = CoreBasePosition(0, count) + Vector3.Up * 0.05f,
            Scale = new Vector3(1, 0.2f, 1),
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off
        };
        AddChild(_core0Ring);
    }

    public static Vector3 CoreBasePosition(int index, int count)
    {
        float span = Mathf.Min(count, 16) * 0.95f;
        int perRow = Math.Min(count, 16);
        int row = index / perRow;
        int col = index % perRow;
        float x = -span * 0.5f + col * 0.95f + 0.475f;
        return new Vector3(x, ObservatoryGraphController.FloorY + 0.03f, -10.5f - row * 1.4f);
    }

    /// <summary>Orbit slot for the n-th process pinned to core 0.</summary>
    public Vector3 PinnedOrbitPosition(int slot, int total, double time)
    {
        int count = Math.Clamp(System.Environment.ProcessorCount, 1, MaxCores);
        Vector3 basePos = CoreBasePosition(0, count);
        float angle = Mathf.Tau * slot / Math.Max(1, total) + (float)time * 0.6f;
        float radius = 1.35f + 0.15f * total;
        return basePos + new Vector3(Mathf.Cos(angle) * radius, 2.2f + 0.3f * (slot % 2), Mathf.Sin(angle) * radius);
    }

    public override void _Process(double delta)
    {
        if (!Visible)
        {
            return;
        }

        float[] loads = _supervisor.CoreLoad.Loads;
        int count = _bars.Count;
        for (int i = 0; i < count; i++)
        {
            float load = i < loads.Length ? loads[i] : 0f;
            float target = 0.05f + load * MaxHeight;
            _heights[i] = Mathf.Lerp(_heights[i], target, (float)Math.Clamp(delta * 6.0, 0, 1));
            float h = _heights[i];

            MeshInstance3D bar = _bars[i];
            Vector3 basePos = CoreBasePosition(i, count);
            bar.Scale = new Vector3(1, h, 1);
            bar.Position = basePos + Vector3.Up * (h * 0.5f + 0.03f);

            Color color = load < 0.5f
                ? ThemePalette.RunningNormal.Lerp(ThemePalette.PriorityAccent, load * 2f)
                : ThemePalette.PriorityAccent.Lerp(ThemePalette.HungCrimson, (load - 0.5f) * 2f);
            _barMaterials[i].AlbedoColor = color.WithAlpha(0.85f);
            _barMaterials[i].Emission = color;

            _labels[i].Position = basePos + Vector3.Up * (h + 0.38f);
            _labels[i].Text = $"CPU{i}\n{load * 100f:F0}%";
            _labels[i].Modulate = i == 0 ? ThemePalette.PriorityAccent : ThemePalette.TextSecondary;
        }

        _core0Ring.RotateY((float)delta * 0.8f);
    }
}
