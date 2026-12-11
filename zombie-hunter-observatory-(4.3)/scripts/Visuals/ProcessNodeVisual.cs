using Godot;
using ZombieHunterObservatory.Core;
using ZombieHunterObservatory.UI;

namespace ZombieHunterObservatory.Visuals;

public partial class ProcessNodeVisual : Node3D
{
    private MeshInstance3D _coreMesh = null!;
    private MeshInstance3D _haloRing = null!;
    private MeshInstance3D _selectionRing = null!;
    private Label3D _infoLabel = null!;
    private ShaderMaterial _coreMaterial = null!;
    private StandardMaterial3D _haloMaterial = null!;
    private StandardMaterial3D _selectionMaterial = null!;

    private double _pulseBoost;
    private double _bobPhase;
    private float _currentDim = 1.0f;
    private float _targetDim = 1.0f;

    public int Pid { get; private set; }
    public Vector3 TargetPosition { get; set; }

    public override void _Ready()
    {
        _coreMesh = GetNode<MeshInstance3D>("CoreMesh");
        _haloRing = GetNode<MeshInstance3D>("HaloRing");
        _selectionRing = GetNode<MeshInstance3D>("SelectionRing");
        _infoLabel = GetNode<Label3D>("InfoLabel");

        // Duplicate materials per instance so each node animates independently.
        _coreMaterial = (ShaderMaterial)_coreMesh.GetSurfaceOverrideMaterial(0).Duplicate();
        _coreMesh.SetSurfaceOverrideMaterial(0, _coreMaterial);

        _haloMaterial = new StandardMaterial3D
        {
            AlbedoColor = ThemePalette.ZombieViolet,
            EmissionEnabled = true,
            Emission = ThemePalette.ZombieViolet,
            EmissionEnergyMultiplier = 2.4f,
            Transparency = BaseMaterial3D.TransparencyEnum.Alpha
        };
        _haloRing.SetSurfaceOverrideMaterial(0, _haloMaterial);

        _selectionMaterial = new StandardMaterial3D
        {
            AlbedoColor = Colors.White,
            EmissionEnabled = true,
            Emission = ThemePalette.RunningNormal,
            EmissionEnergyMultiplier = 2.8f,
            Transparency = BaseMaterial3D.TransparencyEnum.Alpha
        };
        _selectionRing.SetSurfaceOverrideMaterial(0, _selectionMaterial);
    }

    public void Initialize(ProcessRecord record, Vector3 initialPosition, int index)
    {
        Pid = record.Pid;
        TargetPosition = initialPosition;
        Position = initialPosition * 0.25f;
        _bobPhase = index * 1.17;
        Name = $"ProcessNode_{Pid}";
    }

    public void TriggerStdoutPulse()
    {
        _pulseBoost = 1.0;
    }

    public void UpdateVisual(ProcessRecord record, bool isSelected, bool matchesFilter, double delta)
    {
        Position = Position.Lerp(TargetPosition, (float)Math.Clamp(delta * 5.5, 0.0, 1.0));
        _targetDim = matchesFilter ? 1.0f : 0.14f;
        _currentDim = Mathf.Lerp(_currentDim, _targetDim, (float)Math.Clamp(delta * 8.0, 0.0, 1.0));

        _bobPhase += delta * (record.State == ProcessState.Hung ? 5.0 : 1.8);
        float bobY = (float)Math.Sin(_bobPhase) * (record.State == ProcessState.Exited ? 0.02f : 0.09f);
        _coreMesh.Position = new Vector3(0, bobY, 0);

        if (_pulseBoost > 0.0)
        {
            _pulseBoost = Math.Max(0.0, _pulseBoost - delta * 2.5);
        }

        Color stateColor = ThemePalette.GetStateColor(record);
        float pulseSpeed = record.State switch
        {
            ProcessState.Hung => 11.0f,
            ProcessState.Zombie => 4.2f,
            ProcessState.Running => record.Mode == WorkerMode.Slow ? 1.6f : 3.0f,
            _ => 0.4f
        };

        float pulseIntensity = record.State switch
        {
            ProcessState.Hung => 3.2f,
            ProcessState.Zombie => 2.1f,
            ProcessState.Running => 1.3f + (float)_pulseBoost * 1.8f,
            _ => 0.35f
        };

        _coreMaterial.SetShaderParameter("base_color", stateColor);
        _coreMaterial.SetShaderParameter("glow_color", stateColor);
        _coreMaterial.SetShaderParameter("pulse_speed", pulseSpeed);
        _coreMaterial.SetShaderParameter("pulse_intensity", pulseIntensity);
        _coreMaterial.SetShaderParameter("dim_factor", _currentDim);

        UpdateHalo(record, stateColor, delta);
        UpdateSelectionRing(isSelected, stateColor, delta);
        UpdateLabel(record);
    }

    private void UpdateHalo(ProcessRecord record, Color stateColor, double delta)
    {
        bool showHalo = record.State is ProcessState.Zombie or ProcessState.Hung;
        _haloRing.Visible = showHalo;
        if (!showHalo)
        {
            return;
        }

        _haloRing.RotateY((float)delta * (record.State == ProcessState.Hung ? 4.5f : 1.8f));
        _haloRing.RotateX((float)delta * 1.1f);

        float scalePulse = record.State == ProcessState.Hung
            ? 1.0f + 0.25f * Mathf.Abs(Mathf.Sin((float)Time.GetTicksMsec() * 0.008f))
            : 1.0f + 0.1f * Mathf.Sin((float)Time.GetTicksMsec() * 0.004f);

        _haloRing.Scale = Vector3.One * scalePulse;
        Color haloCol = stateColor;
        haloCol.A = _currentDim;
        _haloMaterial.AlbedoColor = haloCol;
        _haloMaterial.Emission = stateColor;
    }

    private void UpdateSelectionRing(bool isSelected, Color stateColor, double delta)
    {
        _selectionRing.Visible = isSelected;
        if (!isSelected)
        {
            return;
        }

        _selectionRing.RotateY((float)-delta * 1.4f);
        _selectionMaterial.Emission = stateColor;
    }

    private void UpdateLabel(ProcessRecord record)
    {
        string stateTag = record.State switch
        {
            ProcessState.Running => "RUNNING",
            ProcessState.Zombie => "ZOMBIE - CLICK TO REAP",
            ProcessState.Hung => "HUNG > 6.0s - TERMINATE TREE",
            ProcessState.Exited => $"EXITED (Code={record.ExitCode?.ToString() ?? "?"})",
            ProcessState.Terminated => "TERMINATED (SIGKILL)",
            _ => record.State.ToString().ToUpperInvariant()
        };

        string latest = FormatShortStdout(record.LatestStdout);
        _infoLabel.Text = $"PID: {record.Pid} | {record.Mode.ToDisplayName()}\n" +
                          $"{record.ElapsedSeconds:F1}s | [{stateTag}]\n" +
                          $"{latest}";

        Color labelCol = ThemePalette.GetStateColor(record);
        labelCol.A = _currentDim;
        _infoLabel.Modulate = labelCol;
    }

    private static string FormatShortStdout(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return "";
        }

        string[] lines = raw.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        for (int i = 0; i < lines.Length; i++)
        {
            string line = lines[i].Trim();
            if (line.Length > 48)
            {
                lines[i] = line[..45] + "...";
            }
        }
        return string.Join("\n", lines);
    }
}
