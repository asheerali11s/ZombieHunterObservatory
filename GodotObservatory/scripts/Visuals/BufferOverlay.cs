using Godot;
using ZombieHunterObservatory.Core;
using ZombieHunterObservatory.UI;

namespace ZombieHunterObservatory.Visuals;

/// <summary>The shared bounded buffer between producer and consumer: one glowing slot per item.</summary>
public partial class BufferOverlay : Node3D
{
    private readonly List<(MeshInstance3D Slot, StandardMaterial3D Material, float Fill)> _slots = new();
    private Label3D _label = null!;
    private MeshInstance3D _toProducer = null!;
    private MeshInstance3D _toConsumer = null!;
    private StandardMaterial3D _linkMaterial = null!;

    public override void _Ready()
    {
        _label = FxFactory.CreateLabel("", 20, ThemePalette.RunningProducer);
        AddChild(_label);

        _linkMaterial = FxFactory.Additive(ThemePalette.RunningProducer.WithAlpha(0.35f));
        _toProducer = FxFactory.CreateBeam(_linkMaterial, 0.015f);
        _toConsumer = FxFactory.CreateBeam(_linkMaterial, 0.015f);
        _toProducer.TopLevel = true;
        _toConsumer.TopLevel = true;
        AddChild(_toProducer);
        AddChild(_toConsumer);
    }

    public void UpdateOverlay(ProcessRecord? producer, ProcessRecord? consumer, Vector3? producerPos, Vector3? consumerPos, double delta)
    {
        ProcessRecord? latest = new[] { producer, consumer }
            .Where(r => r != null && r.BufferCount >= 0)
            .OrderByDescending(r => r!.BufferUpdatedAt)
            .FirstOrDefault();

        Visible = latest != null && (producer?.IsLive == true || consumer?.IsLive == true);
        if (!Visible || latest == null)
        {
            return;
        }

        int capacity = Math.Max(1, latest.BufferCapacity);
        int count = latest.BufferCount;

        Vector3 a = producerPos ?? Vector3.Zero;
        Vector3 b = consumerPos ?? a;
        Vector3 center = (a + b) * 0.5f + Vector3.Up * 2.1f;
        Position = Position.Lerp(center, (float)Math.Clamp(delta * 4, 0, 1));

        while (_slots.Count < capacity)
        {
            StandardMaterial3D mat = FxFactory.Glow(ThemePalette.RunningProducer, 2f);
            var slot = new MeshInstance3D
            {
                Mesh = new BoxMesh { Size = new Vector3(0.34f, 0.34f, 0.34f) },
                MaterialOverride = mat,
                CastShadow = GeometryInstance3D.ShadowCastingSetting.Off
            };
            AddChild(slot);
            _slots.Add((slot, mat, 0f));
        }

        for (int i = 0; i < _slots.Count; i++)
        {
            (MeshInstance3D slot, StandardMaterial3D mat, float fill) = _slots[i];
            slot.Visible = i < capacity;
            float target = i < count ? 1f : 0f;
            fill = Mathf.Lerp(fill, target, (float)Math.Clamp(delta * 10, 0, 1));
            _slots[i] = (slot, mat, fill);

            slot.Position = new Vector3((i - (capacity - 1) * 0.5f) * 0.46f, 0, 0);
            slot.Scale = Vector3.One * Mathf.Lerp(0.55f, 1f, fill);
            Color c = count >= capacity ? ThemePalette.PriorityAccent : ThemePalette.RunningProducer;
            mat.AlbedoColor = c.WithAlpha(Mathf.Lerp(0.14f, 0.95f, fill));
            mat.Emission = c;
            mat.EmissionEnergyMultiplier = Mathf.Lerp(0.2f, 2.6f, fill);
        }

        string status = count >= capacity ? "FULL · producer blocks" : count == 0 ? "EMPTY · consumer blocks" : "";
        _label.Text = $"BOUNDED BUFFER  {count}/{capacity}\n{status}";
        _label.Position = new Vector3(0, 0.55f, 0);
        _label.Modulate = (count >= capacity ? ThemePalette.PriorityAccent : ThemePalette.RunningProducer).Lightened(0.2f);

        Vector3 g = GlobalPosition;
        _toProducer.Visible = producerPos.HasValue;
        _toConsumer.Visible = consumerPos.HasValue;
        if (producerPos is Vector3 pp)
        {
            FxFactory.OrientBeam(_toProducer, pp, g);
        }
        if (consumerPos is Vector3 cp)
        {
            FxFactory.OrientBeam(_toConsumer, g, cp);
        }
    }
}
