using Godot;
using ZombieHunterObservatory.UI;

namespace ZombieHunterObservatory.Visuals;

/// <summary>Shared 3D helpers: glowing materials, beams between points, and one-shot death effects.</summary>
public static class FxFactory
{
    public static StandardMaterial3D Glow(Color color, float energy = 2.2f, bool transparent = true) => new()
    {
        AlbedoColor = color,
        EmissionEnabled = true,
        Emission = color,
        EmissionEnergyMultiplier = energy,
        Transparency = transparent ? BaseMaterial3D.TransparencyEnum.Alpha : BaseMaterial3D.TransparencyEnum.Disabled
    };

    public static StandardMaterial3D Additive(Color color) => new()
    {
        ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
        Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
        BlendMode = BaseMaterial3D.BlendModeEnum.Add,
        AlbedoColor = color,
        CullMode = BaseMaterial3D.CullModeEnum.Disabled
    };

    public static MeshInstance3D CreateBeam(Material material, float radius = 0.02f)
    {
        return new MeshInstance3D
        {
            Mesh = new CylinderMesh { TopRadius = radius, BottomRadius = radius, Height = 1f, RadialSegments = 6, Rings = 1 },
            MaterialOverride = material,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off
        };
    }

    /// <summary>Stretch a unit Y-cylinder (global space) so it spans from a to b.</summary>
    public static void OrientBeam(MeshInstance3D beam, Vector3 a, Vector3 b, float thickness = 1f)
    {
        Vector3 diff = b - a;
        float length = diff.Length();
        if (length < 0.01f)
        {
            beam.Visible = false;
            return;
        }

        beam.Visible = true;
        Vector3 dir = diff / length;
        Vector3 up = Mathf.Abs(dir.Dot(Vector3.Up)) > 0.99f ? Vector3.Forward : Vector3.Up;
        Basis basis = Basis.LookingAt(dir, up) * new Basis(Vector3.Right, Mathf.Pi * 0.5f);
        beam.GlobalTransform = new Transform3D(basis.Scaled(new Vector3(thickness, length, thickness)), (a + b) * 0.5f);
    }

    public static Label3D CreateLabel(string text, int fontSize, Color color)
    {
        return new Label3D
        {
            Text = text,
            Font = UiFonts.SansSemibold,
            FontSize = fontSize,
            OutlineSize = Math.Max(6, fontSize / 3),
            OutlineModulate = ThemePalette.VoidBackground,
            Modulate = color,
            Billboard = BaseMaterial3D.BillboardModeEnum.Enabled,
            NoDepthTest = true,
            FixedSize = false
        };
    }

    /// <summary>Particle shatter + expanding shockwave ring. Frees itself.</summary>
    public static void SpawnShatter(Node3D parent, Vector3 position, Color color, float scale = 1f)
    {
        if (!parent.IsInsideTree())
        {
            return;
        }

        var material = new StandardMaterial3D
        {
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
            VertexColorUseAsAlbedo = true,
            Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
            BlendMode = BaseMaterial3D.BlendModeEnum.Add
        };

        var ramp = new Gradient();
        ramp.SetColor(0, Colors.White);
        ramp.SetColor(1, color.WithAlpha(0f));
        ramp.AddPoint(0.18f, color.Lightened(0.3f));

        var particles = new CpuParticles3D
        {
            Amount = (int)(70 * scale),
            Lifetime = 1.1,
            OneShot = true,
            Explosiveness = 0.95f,
            Mesh = new BoxMesh { Size = Vector3.One * 0.07f * scale, Material = material },
            EmissionShape = CpuParticles3D.EmissionShapeEnum.Sphere,
            EmissionSphereRadius = 0.35f * scale,
            Direction = Vector3.Up,
            Spread = 180f,
            InitialVelocityMin = 2.0f * scale,
            InitialVelocityMax = 5.5f * scale,
            Gravity = new Vector3(0, -3.5f, 0),
            DampingMin = 1.5f,
            DampingMax = 3f,
            AngularVelocityMin = -360f,
            AngularVelocityMax = 360f,
            ScaleAmountMin = 0.6f,
            ScaleAmountMax = 1.6f,
            ColorRamp = ramp,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off
        };
        parent.AddChild(particles);
        particles.GlobalPosition = position;
        particles.Emitting = true;

        var ring = new MeshInstance3D
        {
            Mesh = new TorusMesh { InnerRadius = 0.42f, OuterRadius = 0.5f, Rings = 48, RingSegments = 6 },
            MaterialOverride = Additive(color.Lightened(0.2f)),
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off
        };
        parent.AddChild(ring);
        ring.GlobalPosition = position;
        ring.Scale = new Vector3(0.6f, 0.25f, 0.6f) * scale;

        var mat = (StandardMaterial3D)ring.MaterialOverride;
        Tween tween = ring.CreateTween().SetParallel();
        tween.TweenProperty(ring, "scale", new Vector3(5f, 0.25f, 5f) * scale, 0.7).SetEase(Tween.EaseType.Out).SetTrans(Tween.TransitionType.Expo);
        tween.TweenProperty(mat, "albedo_color:a", 0f, 0.7);
        tween.Chain().TweenCallback(Callable.From(ring.QueueFree));

        parent.GetTree().CreateTimer(1.6).Timeout += particles.QueueFree;
    }

    /// <summary>Reaping: a ghost orb is pulled along an arc into the kernel core, then the core flashes.</summary>
    public static void SpawnReapGhost(Node3D parent, Vector3 from, Vector3 to, Color color, Action? onArrive = null)
    {
        if (!parent.IsInsideTree())
        {
            return;
        }

        var ghost = new MeshInstance3D
        {
            Mesh = new SphereMesh { Radius = 0.32f, Height = 0.64f, RadialSegments = 16, Rings = 8 },
            MaterialOverride = Glow(color.WithAlpha(0.85f), 3.5f),
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off
        };
        parent.AddChild(ghost);
        ghost.GlobalPosition = from;

        var trailMaterial = Additive(color.WithAlpha(0.6f));
        Vector3 control = (from + to) * 0.5f + Vector3.Up * 2.4f;
        Tween tween = ghost.CreateTween();
        tween.TweenMethod(Callable.From<float>(t =>
        {
            float u = 1f - t;
            ghost.GlobalPosition = u * u * from + 2f * u * t * control + t * t * to;
            float s = Mathf.Lerp(1f, 0.15f, t);
            ghost.Scale = Vector3.One * s;
        }), 0f, 1f, 0.75).SetEase(Tween.EaseType.In).SetTrans(Tween.TransitionType.Cubic);
        tween.TweenCallback(Callable.From(() =>
        {
            ghost.QueueFree();
            onArrive?.Invoke();
        }));

        // A short sparkle trail.
        var sparkle = new CpuParticles3D
        {
            Amount = 24,
            Lifetime = 0.5,
            Mesh = new SphereMesh { Radius = 0.03f, Height = 0.06f, RadialSegments = 4, Rings = 2, Material = trailMaterial },
            Direction = Vector3.Up,
            Spread = 180f,
            InitialVelocityMin = 0.2f,
            InitialVelocityMax = 0.6f,
            Gravity = Vector3.Zero,
            LocalCoords = false,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off
        };
        ghost.AddChild(sparkle);
    }
}
