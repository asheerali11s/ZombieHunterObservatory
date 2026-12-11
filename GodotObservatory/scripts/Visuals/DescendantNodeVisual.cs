using Godot;
using ZombieHunterObservatory.Core;
using ZombieHunterObservatory.UI;

namespace ZombieHunterObservatory.Visuals;

/// <summary>A grandchild (or deeper) OS process discovered via parent-PID links, tethered to its parent.</summary>
public partial class DescendantNodeVisual : Node3D
{
    private MeshInstance3D _core = null!;
    private StandardMaterial3D _coreMaterial = null!;
    private MeshInstance3D _tether = null!;
    private StandardMaterial3D _tetherMaterial = null!;
    private MeshInstance3D _orphanRing = null!;
    private StandardMaterial3D _orphanRingMaterial = null!;
    private Label3D _label = null!;
    private double _phase;

    public int Pid { get; private set; }
    public Vector3 TargetPosition { get; set; }

    public override void _Ready()
    {
        _coreMaterial = FxFactory.Glow(ThemePalette.DescendantGlow, 2.6f);
        _core = new MeshInstance3D
        {
            Mesh = new SphereMesh { Radius = 0.2f, Height = 0.4f, RadialSegments = 16, Rings = 8 },
            MaterialOverride = _coreMaterial,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off
        };
        AddChild(_core);

        _orphanRingMaterial = FxFactory.Additive(ThemePalette.OrphanAmber);
        _orphanRing = new MeshInstance3D
        {
            Mesh = new TorusMesh { InnerRadius = 0.3f, OuterRadius = 0.34f, Rings = 32, RingSegments = 6 },
            MaterialOverride = _orphanRingMaterial,
            Visible = false,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off
        };
        AddChild(_orphanRing);

        _tetherMaterial = FxFactory.Additive(ThemePalette.DescendantGlow.WithAlpha(0.45f));
        _tether = FxFactory.CreateBeam(_tetherMaterial, 0.012f);
        _tether.TopLevel = true;
        AddChild(_tether);

        _label = FxFactory.CreateLabel("", 18, ThemePalette.DescendantGlow);
        _label.Position = new Vector3(0, 0.45f, 0);
        AddChild(_label);
    }

    public void Initialize(DescendantInfo info, Vector3 spawnAt)
    {
        Pid = info.Pid;
        Name = $"Descendant_{info.Pid}";
        Position = spawnAt;
        TargetPosition = spawnAt;
        _phase = info.Pid % 7;
    }

    public void UpdateVisual(DescendantInfo info, Vector3? parentWorldPos, float dim, bool lowDetail, double delta)
    {
        Position = Position.Lerp(TargetPosition, (float)Math.Clamp(delta * 4.0, 0, 1));
        _phase += delta;

        Color color = info.IsOrphan ? ThemePalette.OrphanAmber : ThemePalette.DescendantGlow;
        float pulse = info.IsOrphan ? 0.6f + 0.4f * Mathf.Abs(Mathf.Sin((float)_phase * 4f)) : 1f;
        _coreMaterial.AlbedoColor = color.WithAlpha(dim);
        _coreMaterial.Emission = color;
        _coreMaterial.EmissionEnergyMultiplier = 2.6f * pulse * dim;
        _core.Position = new Vector3(0, Mathf.Sin((float)_phase * 2f) * 0.05f, 0);

        _orphanRing.Visible = info.IsOrphan;
        if (info.IsOrphan)
        {
            _orphanRing.RotateY((float)delta * 2f);
            _orphanRing.RotateX((float)delta * 1.3f);
            _orphanRing.Scale = Vector3.One * (1f + 0.25f * Mathf.Sin((float)_phase * 5f));
            _orphanRingMaterial.AlbedoColor = ThemePalette.OrphanAmber.WithAlpha(0.8f * dim);
        }

        if (parentWorldPos is Vector3 parent && !info.IsOrphan)
        {
            _tether.Visible = true;
            FxFactory.OrientBeam(_tether, GlobalPosition, parent);
            _tetherMaterial.AlbedoColor = color.WithAlpha(0.4f * dim);
        }
        else
        {
            _tether.Visible = false;
        }

        _label.Visible = !lowDetail || info.IsOrphan;
        string text = info.IsOrphan
            ? $"ORPHAN · PID {info.Pid}\nparent {info.ParentPid} died" +
              (info.CurrentParentPid != info.ParentPid && info.CurrentParentPid > 0 ? $" → ppid {info.CurrentParentPid}" : "")
            : $"PID {info.Pid} · {info.Name}\nchild of {info.ParentPid}";
        if (_label.Text != text)
        {
            _label.Text = text;
        }
        _label.Modulate = color.Lightened(0.2f).WithAlpha(dim);
    }
}
