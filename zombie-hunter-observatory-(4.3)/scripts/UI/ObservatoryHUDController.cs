using System.Text;
using Godot;
using ZombieHunterObservatory.Core;
using ZombieHunterObservatory.Visuals;

namespace ZombieHunterObservatory.UI;

public partial class ObservatoryHUDController : CanvasLayer
{
    private ProcessSupervisor _supervisor = null!;
    private ObservatoryGraphController _graph = null!;
    private OrbitCameraController _camera = null!;

    private Font _monoFont = null!;
    private Theme _hudTheme = null!;

    // Top telemetry labels
    private Label _parentPidLabel = null!;
    private Label _totalSpawnedLabel = null!;
    private Label _runningCountLabel = null!;
    private Label _zombieCountLabel = null!;
    private Label _hungCountLabel = null!;

    // Filter buttons
    private readonly Dictionary<TopologyFilter, Button> _filterButtons = new();

    // Right inspector drawer
    private PanelContainer _inspectorPanel = null!;
    private Label _inspPidLabel = null!;
    private Label _inspModeLabel = null!;
    private Label _inspStateLabel = null!;
    private Label _inspElapsedLabel = null!;
    private Label _inspMemoryLabel = null!;
    private Label _inspHasExitedLabel = null!;
    private Label _inspExitCodeLabel = null!;
    private Button _harvestButton = null!;
    private Button _killTreeButton = null!;
    private RichTextLabel _inspStdoutLog = null!;

    // Bottom kernel console
    private RichTextLabel _kernelConsole = null!;
    private int _lastStdoutCount = -1;
    private int? _lastInspectedPid;

    public override void _Ready()
    {
        _supervisor = GetParent().GetNode<ProcessSupervisor>("ProcessSupervisor");
        _graph = GetParent().GetNode<ObservatoryGraphController>("ObservatoryGraph");
        _camera = GetParent().GetNode<OrbitCameraController>("CameraRig");

        BuildTheme();
        BuildLayout();

        _supervisor.KernelLogEmitted += OnKernelLogEmitted;
        _supervisor.ChildStdoutReceived += OnChildStdoutReceived;
        _graph.SelectionChanged += OnSelectionChanged;

        AppendKernelLog("INFO", $"Observatory HUD initialized | Parent PID={_supervisor.ParentPid}");
    }

    public override void _Process(double delta)
    {
        UpdateTelemetryBar();
        UpdateInspectorDrawer();
    }

    private void BuildTheme()
    {
        var mono = new SystemFont();
        mono.FontNames = new[] { "Cascadia Mono", "Consolas", "DejaVu Sans Mono", "Liberation Mono", "monospace" };
        _monoFont = mono;

        _hudTheme = new Theme();
        _hudTheme.SetFont("font", "Label", _monoFont);
        _hudTheme.SetFont("font", "Button", _monoFont);
        _hudTheme.SetFont("normal_font", "RichTextLabel", _monoFont);
        _hudTheme.SetFontSize("font_size", "Label", 13);
        _hudTheme.SetFontSize("font_size", "Button", 12);
        _hudTheme.SetFontSize("normal_font_size", "RichTextLabel", 12);
        _hudTheme.SetColor("font_color", "Label", ThemePalette.TextPrimary);
        _hudTheme.SetColor("font_color", "Button", ThemePalette.TextPrimary);
    }

    private void BuildLayout()
    {
        var root = new Control
        {
            AnchorsPreset = (int)Control.LayoutPreset.FullRect,
            MouseFilter = Control.MouseFilterEnum.Ignore,
            Theme = _hudTheme
        };
        root.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        AddChild(root);

        BuildTopTelemetryBar(root);
        BuildFilterBar(root);
        BuildLeftSpawnDrawer(root);
        BuildRightInspectorDrawer(root);
        BuildBottomKernelConsole(root);
    }

    private void BuildTopTelemetryBar(Control root)
    {
        PanelContainer panel = CreateGlassPanel();
        panel.AnchorLeft = 0;
        panel.AnchorRight = 1;
        panel.AnchorTop = 0;
        panel.AnchorBottom = 0;
        panel.OffsetLeft = 12;
        panel.OffsetRight = -12;
        panel.OffsetTop = 10;
        panel.OffsetBottom = 56;
        root.AddChild(panel);

        var hbox = new HBoxContainer();
        hbox.AddThemeConstantOverride("separation", 14);
        panel.AddChild(hbox);

        var title = new Label { Text = "ZOMBIE HUNTER // OS PROCESS OBSERVATORY" };
        title.AddThemeColorOverride("font_color", ThemePalette.ParentCrimson);
        title.AddThemeFontSizeOverride("font_size", 14);
        hbox.AddChild(title);

        hbox.AddChild(new VSeparator());

        _parentPidLabel = new Label { Text = $"Parent PID: {_supervisor.ParentPid}" };
        _parentPidLabel.AddThemeColorOverride("font_color", ThemePalette.RunningNormal);
        hbox.AddChild(_parentPidLabel);

        Button copyPidBtn = CreateStyledButton("Copy PID", ThemePalette.HairlineBorder);
        copyPidBtn.Pressed += () =>
        {
            DisplayServer.ClipboardSet(_supervisor.ParentPid.ToString());
            AppendKernelLog("INFO", $"Copied Parent PID {_supervisor.ParentPid} to clipboard.");
        };
        hbox.AddChild(copyPidBtn);

        hbox.AddChild(new VSeparator());

        _totalSpawnedLabel = CreateMetricLabel("Spawned: 0", ThemePalette.TextPrimary);
        _runningCountLabel = CreateMetricLabel("Running: 0", ThemePalette.RunningNormal);
        _zombieCountLabel = CreateMetricLabel("Zombies: 0", ThemePalette.ZombieViolet);
        _hungCountLabel = CreateMetricLabel("Hung: 0", ThemePalette.HungCrimson);
        hbox.AddChild(_totalSpawnedLabel);
        hbox.AddChild(_runningCountLabel);
        hbox.AddChild(_zombieCountLabel);
        hbox.AddChild(_hungCountLabel);

        var spacer = new Control { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, MouseFilter = Control.MouseFilterEnum.Ignore };
        hbox.AddChild(spacer);

        var orphanBadge = new Label { Text = "0 Orphans Guaranteed" };
        orphanBadge.AddThemeColorOverride("font_color", ThemePalette.ExitedEmerald);
        hbox.AddChild(orphanBadge);

        Button resetViewBtn = CreateStyledButton("Reset View (R)", ThemePalette.HairlineBorder);
        resetViewBtn.Pressed += () => _camera.ResetView();
        hbox.AddChild(resetViewBtn);
    }

    private void BuildFilterBar(Control root)
    {
        PanelContainer panel = CreateGlassPanel();
        panel.AnchorLeft = 0.5f;
        panel.AnchorRight = 0.5f;
        panel.AnchorTop = 0;
        panel.AnchorBottom = 0;
        panel.OffsetLeft = -230;
        panel.OffsetRight = 230;
        panel.OffsetTop = 64;
        panel.OffsetBottom = 102;
        root.AddChild(panel);

        var hbox = new HBoxContainer { Alignment = BoxContainer.AlignmentMode.Center };
        hbox.AddThemeConstantOverride("separation", 6);
        panel.AddChild(hbox);

        AddFilterButton(hbox, "All", TopologyFilter.All, ThemePalette.TextPrimary);
        AddFilterButton(hbox, "Running", TopologyFilter.Running, ThemePalette.RunningNormal);
        AddFilterButton(hbox, "Zombie", TopologyFilter.Zombie, ThemePalette.ZombieViolet);
        AddFilterButton(hbox, "Hung", TopologyFilter.Hung, ThemePalette.HungCrimson);
        AddFilterButton(hbox, "Exited", TopologyFilter.Exited, ThemePalette.ExitedEmerald);
        UpdateFilterButtonVisuals();
    }

    private void AddFilterButton(HBoxContainer parent, string label, TopologyFilter filter, Color accent)
    {
        Button btn = CreateStyledButton(label, accent);
        btn.CustomMinimumSize = new Vector2(80, 26);
        btn.Pressed += () =>
        {
            _graph.ActiveFilter = filter;
            UpdateFilterButtonVisuals();
        };
        parent.AddChild(btn);
        _filterButtons[filter] = btn;
    }

    private void UpdateFilterButtonVisuals()
    {
        foreach ((TopologyFilter filter, Button btn) in _filterButtons)
        {
            btn.Modulate = filter == _graph.ActiveFilter ? Colors.White : new Color(0.65f, 0.7f, 0.78f, 0.75f);
        }
    }

    private void BuildLeftSpawnDrawer(Control root)
    {
        PanelContainer panel = CreateGlassPanel();
        panel.AnchorLeft = 0;
        panel.AnchorRight = 0;
        panel.AnchorTop = 0;
        panel.AnchorBottom = 0;
        panel.OffsetLeft = 12;
        panel.OffsetRight = 304;
        panel.OffsetTop = 66;
        panel.OffsetBottom = 560;
        root.AddChild(panel);

        var vbox = new VBoxContainer();
        vbox.AddThemeConstantOverride("separation", 8);
        panel.AddChild(vbox);

        vbox.AddChild(CreateSectionHeader("SPAWN OS CHILD PROCESS"));

        AddActionButton(vbox, "+ Spawn Normal Worker (2-3s, Exit 0)", ThemePalette.RunningNormal,
            () => _supervisor.SpawnChild(WorkerMode.Normal));
        AddActionButton(vbox, "+ Spawn Slow I/O Worker (4-5s, Exit 0)", ThemePalette.RunningSlow,
            () => _supervisor.SpawnChild(WorkerMode.Slow));
        AddActionButton(vbox, "+ Spawn Hung / Deadlock (>6s, Inf)", ThemePalette.HungCrimson,
            () => _supervisor.SpawnChild(WorkerMode.Hang));
        AddActionButton(vbox, "+ Spawn Fault Worker (1.5s, Exit 1)", ThemePalette.ParentCrimson,
            () => _supervisor.SpawnChild(WorkerMode.Error));

        vbox.AddChild(new HSeparator());
        vbox.AddChild(CreateSectionHeader("CONCURRENCY WAVE PRESETS"));

        AddActionButton(vbox, "Wave: Concurrent Mix (2N + 1S + 1E)", ThemePalette.RunningNormal, () =>
        {
            _supervisor.SpawnChild(WorkerMode.Normal);
            _supervisor.SpawnChild(WorkerMode.Normal);
            _supervisor.SpawnChild(WorkerMode.Slow);
            _supervisor.SpawnChild(WorkerMode.Error);
        });

        AddActionButton(vbox, "Wave: Zombie Accumulation (4N)", ThemePalette.ZombieViolet, () =>
        {
            for (int i = 0; i < 4; i++)
            {
                _supervisor.SpawnChild(WorkerMode.Normal);
            }
        });

        AddActionButton(vbox, "Wave: Runaway Tree Test (1H + 2N)", ThemePalette.HungCrimson, () =>
        {
            _supervisor.SpawnChild(WorkerMode.Hang);
            _supervisor.SpawnChild(WorkerMode.Normal);
            _supervisor.SpawnChild(WorkerMode.Normal);
        });

        vbox.AddChild(new HSeparator());
        vbox.AddChild(CreateSectionHeader("GLOBAL KERNEL OPERATIONS"));

        AddActionButton(vbox, "Reap All Zombies (WaitForExit)", ThemePalette.ZombieViolet,
            () => _supervisor.ReapAllZombies());
        AddActionButton(vbox, "Kill All Hung Trees (SIGKILL)", ThemePalette.HungCrimson,
            () => _supervisor.KillAllHungTrees());

        var controlsHint = new Label
        {
            Text = "Orbit: RMB | Pan: MMB / Shift+RMB\nZoom: Wheel | Select: LMB | Reset: R",
            AutowrapMode = TextServer.AutowrapMode.WordSmart
        };
        controlsHint.AddThemeColorOverride("font_color", ThemePalette.TextMuted);
        controlsHint.AddThemeFontSizeOverride("font_size", 11);
        vbox.AddChild(controlsHint);
    }

    private void BuildRightInspectorDrawer(Control root)
    {
        _inspectorPanel = CreateGlassPanel();
        _inspectorPanel.AnchorLeft = 1;
        _inspectorPanel.AnchorRight = 1;
        _inspectorPanel.AnchorTop = 0;
        _inspectorPanel.AnchorBottom = 1;
        _inspectorPanel.OffsetLeft = -362;
        _inspectorPanel.OffsetRight = -12;
        _inspectorPanel.OffsetTop = 66;
        _inspectorPanel.OffsetBottom = -212;
        _inspectorPanel.Visible = false;
        root.AddChild(_inspectorPanel);

        var vbox = new VBoxContainer();
        vbox.AddThemeConstantOverride("separation", 7);
        _inspectorPanel.AddChild(vbox);

        var headerRow = new HBoxContainer();
        vbox.AddChild(headerRow);
        Label header = CreateSectionHeader("NODE OS INSPECTOR");
        header.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        headerRow.AddChild(header);

        Button closeBtn = CreateStyledButton("X", ThemePalette.HairlineBorder);
        closeBtn.CustomMinimumSize = new Vector2(28, 24);
        closeBtn.Pressed += () => _graph.SelectNode(null);
        headerRow.AddChild(closeBtn);

        _inspPidLabel = CreateInspectorRow(vbox, "OS PID: -");
        _inspModeLabel = CreateInspectorRow(vbox, "Mode: -");
        _inspStateLabel = CreateInspectorRow(vbox, "State: -");
        _inspElapsedLabel = CreateInspectorRow(vbox, "Elapsed: -");
        _inspMemoryLabel = CreateInspectorRow(vbox, "Working Set: -");
        _inspHasExitedLabel = CreateInspectorRow(vbox, "HasExited: -");
        _inspExitCodeLabel = CreateInspectorRow(vbox, "ExitCode: -");

        _harvestButton = CreateStyledButton("Harvest Exit Status (WaitForExit)", ThemePalette.ZombieViolet);
        _harvestButton.CustomMinimumSize = new Vector2(0, 32);
        _harvestButton.Pressed += () =>
        {
            if (_graph.SelectedPid is int pid)
            {
                _supervisor.HarvestZombie(pid);
            }
        };
        vbox.AddChild(_harvestButton);

        _killTreeButton = CreateStyledButton("Terminate Process Tree (Kill(true))", ThemePalette.HungCrimson);
        _killTreeButton.CustomMinimumSize = new Vector2(0, 32);
        _killTreeButton.Pressed += () =>
        {
            if (_graph.SelectedPid is int pid)
            {
                _supervisor.TerminateProcessTree(pid);
            }
        };
        vbox.AddChild(_killTreeButton);

        vbox.AddChild(new HSeparator());
        vbox.AddChild(CreateSectionHeader("PER-PID LIVE STDOUT STREAM"));

        _inspStdoutLog = new RichTextLabel
        {
            BbcodeEnabled = true,
            ScrollFollowing = true,
            SelectionEnabled = true,
            SizeFlagsVertical = Control.SizeFlags.ExpandFill
        };
        vbox.AddChild(_inspStdoutLog);
    }

    private void BuildBottomKernelConsole(Control root)
    {
        PanelContainer panel = CreateGlassPanel();
        panel.AnchorLeft = 0;
        panel.AnchorRight = 1;
        panel.AnchorTop = 1;
        panel.AnchorBottom = 1;
        panel.OffsetLeft = 12;
        panel.OffsetRight = -12;
        panel.OffsetTop = -202;
        panel.OffsetBottom = -10;
        root.AddChild(panel);

        var vbox = new VBoxContainer();
        vbox.AddThemeConstantOverride("separation", 4);
        panel.AddChild(vbox);

        vbox.AddChild(CreateSectionHeader("KERNEL EVENT CONSOLE (ASYNC IPC & LIFECYCLE)"));

        _kernelConsole = new RichTextLabel
        {
            BbcodeEnabled = true,
            ScrollFollowing = true,
            SelectionEnabled = true,
            SizeFlagsVertical = Control.SizeFlags.ExpandFill
        };
        vbox.AddChild(_kernelConsole);
    }

    private void UpdateTelemetryBar()
    {
        (int running, int zombie, int hung, _) = _supervisor.GetStateCounts();
        _totalSpawnedLabel.Text = $"Spawned: {_supervisor.TotalSpawnedCount}";
        _runningCountLabel.Text = $"Running: {running}";
        _zombieCountLabel.Text = $"Zombies: {zombie}";
        _hungCountLabel.Text = $"Hung: {hung}";
    }

    private void UpdateInspectorDrawer()
    {
        if (_graph.SelectedPid is not int pid)
        {
            _inspectorPanel.Visible = false;
            return;
        }

        ProcessRecord? record = _supervisor.GetRecord(pid);
        if (record == null)
        {
            _inspectorPanel.Visible = false;
            return;
        }

        _inspectorPanel.Visible = true;
        _inspPidLabel.Text = $"OS PID: {record.Pid}";
        _inspModeLabel.Text = $"Mode: {record.Mode.ToDisplayName()}";
        _inspStateLabel.Text = $"State: {record.State.ToString().ToUpperInvariant()}";
        _inspStateLabel.AddThemeColorOverride("font_color", ThemePalette.GetStateColor(record));
        _inspElapsedLabel.Text = $"Elapsed: {record.ElapsedSeconds * 1000.0:F0} ms ({record.ElapsedSeconds:F2}s)";
        _inspMemoryLabel.Text = $"Working Set: {record.WorkingSetMb:F2} MB";
        _inspHasExitedLabel.Text = $"HasExited: {record.HasExited}";
        _inspExitCodeLabel.Text = $"ExitCode: {(record.ExitCode.HasValue ? record.ExitCode.Value.ToString() : "N/A (unharvested)")}";

        _harvestButton.Visible = record.State == ProcessState.Zombie;
        _killTreeButton.Visible = record.State is ProcessState.Hung or ProcessState.Running;

        if (_lastInspectedPid != pid || _lastStdoutCount != record.StdoutBuffer.Count)
        {
            _lastInspectedPid = pid;
            _lastStdoutCount = record.StdoutBuffer.Count;
            var sb = new StringBuilder();
            foreach (string line in record.StdoutBuffer)
            {
                sb.AppendLine(EscapeBbCode(line));
            }
            _inspStdoutLog.Text = sb.ToString();
        }
    }

    private void OnSelectionChanged(int? pid)
    {
        _lastInspectedPid = null;
        _lastStdoutCount = -1;
        UpdateInspectorDrawer();
    }

    private void OnChildStdoutReceived(int pid, string line)
    {
        if (_graph.SelectedPid == pid)
        {
            _lastStdoutCount = -1;
        }
    }

    private void OnKernelLogEmitted(string category, string message)
    {
        AppendKernelLog(category, message);
    }

    private void AppendKernelLog(string category, string message)
    {
        string timestamp = DateTime.Now.ToString("HH:mm:ss.fff");
        string colorHex = category switch
        {
            "SPAWN" => "#06B6D4",
            "IPC" => "#94A3B8",
            "ZOMBIE" => "#9333EA",
            "REAP" => "#10B981",
            "HUNG" => "#DC2626",
            "KILL" => "#F43F5E",
            "ERROR" => "#EF4444",
            _ => "#E2E8F0"
        };

        _kernelConsole.AppendText($"[color=#64748B][{timestamp}][/color] [color={colorHex}][{category}][/color] {EscapeBbCode(message)}\n");
    }

    private static string EscapeBbCode(string text) =>
        text.Replace("[", "[lb]").Replace("]", "[rb]");

    private static PanelContainer CreateGlassPanel()
    {
        var style = new StyleBoxFlat
        {
            BgColor = ThemePalette.GlassPanel,
            BorderColor = ThemePalette.HairlineBorder,
            BorderWidthLeft = 1,
            BorderWidthRight = 1,
            BorderWidthTop = 1,
            BorderWidthBottom = 1,
            CornerRadiusTopLeft = 6,
            CornerRadiusTopRight = 6,
            CornerRadiusBottomLeft = 6,
            CornerRadiusBottomRight = 6,
            ContentMarginLeft = 10,
            ContentMarginRight = 10,
            ContentMarginTop = 8,
            ContentMarginBottom = 8
        };

        var panel = new PanelContainer { MouseFilter = Control.MouseFilterEnum.Stop };
        panel.AddThemeStyleboxOverride("panel", style);
        return panel;
    }

    private static Button CreateStyledButton(string text, Color accent)
    {
        var normal = new StyleBoxFlat
        {
            BgColor = new Color(accent.R, accent.G, accent.B, 0.14f),
            BorderColor = accent,
            BorderWidthLeft = 1,
            BorderWidthRight = 1,
            BorderWidthTop = 1,
            BorderWidthBottom = 1,
            CornerRadiusTopLeft = 4,
            CornerRadiusTopRight = 4,
            CornerRadiusBottomLeft = 4,
            CornerRadiusBottomRight = 4,
            ContentMarginLeft = 8,
            ContentMarginRight = 8,
            ContentMarginTop = 4,
            ContentMarginBottom = 4
        };

        var hover = (StyleBoxFlat)normal.Duplicate();
        hover.BgColor = new Color(accent.R, accent.G, accent.B, 0.28f);

        var pressed = (StyleBoxFlat)normal.Duplicate();
        pressed.BgColor = new Color(accent.R, accent.G, accent.B, 0.42f);

        var btn = new Button { Text = text };
        btn.AddThemeStyleboxOverride("normal", normal);
        btn.AddThemeStyleboxOverride("hover", hover);
        btn.AddThemeStyleboxOverride("pressed", pressed);
        return btn;
    }

    private static void AddActionButton(VBoxContainer parent, string text, Color accent, Action onClick)
    {
        Button btn = CreateStyledButton(text, accent);
        btn.Alignment = HorizontalAlignment.Left;
        btn.CustomMinimumSize = new Vector2(0, 30);
        btn.Pressed += onClick;
        parent.AddChild(btn);
    }

    private static Label CreateMetricLabel(string text, Color color)
    {
        var lbl = new Label { Text = text };
        lbl.AddThemeColorOverride("font_color", color);
        return lbl;
    }

    private static Label CreateSectionHeader(string text)
    {
        var lbl = new Label { Text = text };
        lbl.AddThemeColorOverride("font_color", ThemePalette.TextSecondary);
        lbl.AddThemeFontSizeOverride("font_size", 11);
        return lbl;
    }

    private static Label CreateInspectorRow(VBoxContainer parent, string text)
    {
        var lbl = new Label { Text = text };
        parent.AddChild(lbl);
        return lbl;
    }
}
