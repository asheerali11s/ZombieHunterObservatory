using Godot;
using ZombieHunterObservatory.Core;
using ZombieHunterObservatory.UI;

namespace ZombieHunterObservatory.Visuals;

public partial class TetherLink3D : Node3D
{
    private readonly List<MeshInstance3D> _pulses = new();
    private readonly List<float> _pulseProgress = new();

    private MeshInstance3D _beamMesh = null!;
    private StandardMaterial3D _beamMaterial = null!;
    private SphereMesh _pulseMesh = null!;
    private float _currentDim = 1.0f;

    public override void _Ready()
    {
        var cylinder = new CylinderMesh
        {
            TopRadius = 0.025f,
            BottomRadius = 0.025f,
            Height = 1.0f,
            RadialSegments = 8
        };

        _beamMaterial = new StandardMaterial3D
        {
            AlbedoColor = ThemePalette.RunningNormal,
            EmissionEnabled = true,
            Emission = ThemePalette.RunningNormal,
            EmissionEnergyMultiplier = 1.6f,
            Transparency = BaseMaterial3D.TransparencyEnum.Alpha
        };

        _beamMesh = new MeshInstance3D
        {
            Mesh = cylinder,
            MaterialOverride = _beamMaterial
        };
        AddChild(_beamMesh);

        _pulseMesh = new SphereMesh
        {
            Radius = 0.075f,
            Height = 0.15f,
            RadialSegments = 10,
            Rings = 6
        };
    }

    public void SpawnDataPacketPulse(Color color)
    {
        if (_pulses.Count >= 6)
        {
            return;
        }

        var mat = new StandardMaterial3D
        {
            AlbedoColor = Colors.White,
            EmissionEnabled = true,
            Emission = color,
            EmissionEnergyMultiplier = 3.5f,
            Transparency = BaseMaterial3D.TransparencyEnum.Alpha
        };

        var packet = new MeshInstance3D
        {
            Mesh = _pulseMesh,
            MaterialOverride = mat
        };
        AddChild(packet);
        _pulses.Add(packet);
        _pulseProgress.Add(0.0f);
    }

    public void UpdateLink(Vector3 parentPos, Vector3 childPos, ProcessRecord record, bool isSelected, bool matchesFilter, double delta)
    {
        Vector3 diff = childPos - parentPos;
        float length = diff.Length();
        if (length < 0.05f)
        {
            _beamMesh.Visible = false;
            return;
        }

        _beamMesh.Visible = true;
        Vector3 mid = (parentPos + childPos) * 0.5f;
        _beamMesh.GlobalPosition = mid;

        // Align Cylinder Y-axis along the link vector.
        Vector3 dir = diff / length;
        Vector3 up = Mathf.Abs(dir.Dot(Vector3.Up)) > 0.99f ? Vector3.Forward : Vector3.Up;
        Basis basis = Basis.LookingAt(dir, up);
        _beamMesh.Basis = basis * new Basis(Vector3.Right, Mathf.Pi * 0.5f);

        float thickness = isSelected ? 1.85f : 1.0f;
        if (record.State is ProcessState.Exited or ProcessState.Terminated)
        {
            thickness *= 0.45f;
        }
        _beamMesh.Scale = new Vector3(thickness, length, thickness);

        float targetDim = matchesFilter ? 1.0f : 0.12f;
        if (record.State is ProcessState.Exited or ProcessState.Terminated)
        {
            targetDim *= 0.35f;
        }
        _currentDim = Mathf.Lerp(_currentDim, targetDim, (float)Math.Clamp(delta * 8.0, 0.0, 1.0));

        Color color = ThemePalette.GetStateColor(record);
        color.A = _currentDim * 0.85f;
        _beamMaterial.AlbedoColor = color;
        _beamMaterial.Emission = color;
        _beamMaterial.EmissionEnergyMultiplier = isSelected ? 2.6f : 1.4f;

        // Animate traveling IPC data-packet pulses from child toward parent kernel.
        for (int i = _pulses.Count - 1; i >= 0; i--)
        {
            _pulseProgress[i] += (float)delta * 1.45f;
            if (_pulseProgress[i] >= 1.0f)
            {
                _pulses[i].QueueFree();
                _pulses.RemoveAt(i);
                _pulseProgress.RemoveAt(i);
                continue;
            }

            _pulses[i].GlobalPosition = childPos.Lerp(parentPos, _pulseProgress[i]);
        }
    }
}
