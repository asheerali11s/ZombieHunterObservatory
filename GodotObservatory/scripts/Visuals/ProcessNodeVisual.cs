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
    private MeshInstance3D _dropLine = null!;
    private StandardMaterial3D _dropLineMaterial = null!;
    private MeshInstance3D _floorMarker = null!;
    private StandardMaterial3D _floorMarkerMaterial = null!;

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

        _infoLabel.Font = UiFonts.SansSemibold;
        _infoLabel.FontSize = 26;
        _infoLabel.OutlineSize = 9;
        _infoLabel.LineSpacing = 2;
        _infoLabel.Position = new Vector3(0, 1.0f, 0);

        BuildDepthCues();
    }

    /// <summary>Vertical drop-line + floor marker so each node's height reads clearly in 2.5D.</summary>
    private void BuildDepthCues()
    {
        _dropLineMaterial = new StandardMaterial3D
        {
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
            Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
            BlendMode = BaseMaterial3D.BlendModeEnum.Add,
            AlbedoColor = ThemePalette.RunningNormal.WithAlpha(0.3f)
        };
        _dropLine = new MeshInstance3D
        {
            Mesh = new CylinderMesh { TopRadius = 0.008f, BottomRadius = 0.008f, Height = 1.0f, RadialSegments = 6, Rings = 1 },
            MaterialOverride = _dropLineMaterial,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off
        };
        AddChild(_dropLine);

        _floorMarkerMaterial = new StandardMaterial3D
        {
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
            Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
            BlendMode = BaseMaterial3D.BlendModeEnum.Add,
            AlbedoColor = ThemePalette.RunningNormal.WithAlpha(0.45f)
        };
        _floorMarker = new MeshInstance3D
        {
            Mesh = new TorusMesh { InnerRadius = 0.30f, OuterRadius = 0.34f, Rings = 48, RingSegments = 4 },
            MaterialOverride = _floorMarkerMaterial,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
            Scale = new Vector3(1, 0.1f, 1)
        };
        AddChild(_floorMarker);
    }

    private void UpdateDepthCues(Color stateColor, bool isSelected)
    {
        float floorLocalY = ObservatoryGraphController.FloorY + 0.01f - GlobalPosition.Y;
        float top = _coreMesh.Position.Y - 0.46f;
        float height = top - floorLocalY;

        _dropLine.Visible = height > 0.05f;
        if (_dropLine.Visible)
        {
            _dropLine.Position = new Vector3(0, (top + floorLocalY) * 0.5f, 0);
            _dropLine.Scale = new Vector3(isSelected ? 1.8f : 1.0f, height, isSelected ? 1.8f : 1.0f);
        }

        _floorMarker.Position = new Vector3(0, floorLocalY, 0);
        float markerScale = isSelected ? 1.35f + 0.08f * Mathf.Sin((float)Time.GetTicksMsec() * 0.004f) : 1.0f;
        _floorMarker.Scale = new Vector3(markerScale, 0.1f, markerScale);

        _dropLineMaterial.AlbedoColor = stateColor.WithAlpha((isSelected ? 0.55f : 0.22f) * _currentDim);
        _floorMarkerMaterial.AlbedoColor = stateColor.WithAlpha((isSelected ? 0.85f : 0.4f) * _currentDim);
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

        float targetScale = isSelected ? 1.18f : 1.0f;
        _coreMesh.Scale = _coreMesh.Scale.Lerp(Vector3.One * targetScale, (float)Math.Clamp(delta * 8.0, 0.0, 1.0));

        if (_pulseBoost > 0.0)
        {
            _pulseBoost = Math.Max(0.0, _pulseBoost - delta * 2.5);
        }

        Color stateColor = ThemePalette.GetStateColor(record);
        float pulseSpeed = record.State switch
        {
            ProcessState.Hung => 11.0f,
            ProcessState.Zombie => 4.2f,
            ProcessState.Running => record.Mode == WorkerMode.Burst ? 6.5f : (record.Mode == WorkerMode.Slow ? 1.6f : 3.0f),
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
        UpdateDepthCues(stateColor, isSelected);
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
            ProcessState.Running => record.Mode == WorkerMode.Error ? "RUNNING (FAULT)" : "RUNNING",
            ProcessState.Zombie => record.Mode == WorkerMode.Error ? "FAULT ZOMBIE · click to reap" : "ZOMBIE · click to reap",
            ProcessState.Hung => "HUNG > 6.0s · terminate tree",
            ProcessState.Exited => $"EXITED · code {record.ExitCode?.ToString() ?? "?"}",
            ProcessState.Terminated => "TERMINATED · SIGKILL",
            _ => record.State.ToString().ToUpperInvariant()
        };

        string pinTag = record.IsCorePinned ? "  ·  CORE0" : string.Empty;
        string prioTag = record.PriorityLabel != "Normal" ? $"  ·  {record.PriorityLabel.ToUpperInvariant()}" : string.Empty;
        string latest = FormatShortStdout(record.LatestStdout);

        string text = $"PID {record.Pid}  ·  {record.Mode.ToDisplayName()}{prioTag}{pinTag}\n" +
                      $"{stateTag}  ·  {record.ElapsedSeconds:F1}s  ·  {record.ThreadCount} thr  ·  {record.WorkingSetMb:F1} MB\n" +
                      $"{latest}";
        if (_infoLabel.Text != text)
        {
            _infoLabel.Text = text;
        }

        Color labelCol = ThemePalette.GetStateColor(record).Lightened(0.25f);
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
