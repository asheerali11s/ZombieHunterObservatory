using System.Diagnostics;
using System.Text;
using Godot;
using ZombieHunterObservatory.Core;
using ZombieHunterObservatory.Visuals;

namespace ZombieHunterObservatory.UI;

public partial class ObservatoryHUDController : CanvasLayer
{
    // ── Layout metrics ────────────────────────────────────────────────────────
    private const float Margin = 14f;
    private const float TopBarHeight = 60f;
    private const float ConsoleHeight = 196f;
    private const float SideTop = Margin + TopBarHeight + 12f;
    private const float SideBottom = -(ConsoleHeight + Margin + 10f);
    private const float LeftDrawerWidth = 318f;
    private const float InspectorWidth = 384f;
    private const double StorageRefreshInterval = 0.5;

    private ProcessSupervisor _supervisor = null!;
    private ObservatoryGraphController _graph = null!;
    private OrbitCameraController _camera = null!;

    private Theme _hudTheme = null!;

    // Top telemetry
    private Label _parentPidLabel = null!;
    private Label _totalSpawnedLabel = null!;
    private Label _runningCountLabel = null!;
    private Label _zombieCountLabel = null!;
    private Label _hungCountLabel = null!;
    private Label _storageStatsLabel = null!;
    private Control _liveDot = null!;
    private Control _zombieDot = null!;
    private Control _hungDot = null!;
    private double _storageRefreshTimer;
    private (int Files, long Bytes) _cachedStorageStats;

    // Filter bar
    private readonly Dictionary<TopologyFilter, Button> _filterButtons = new();
    private readonly Dictionary<TopologyFilter, (string Label, Color Accent)> _filterMeta = new();

    // Right inspector drawer
    private PanelContainer _inspectorPanel = null!;
    private bool _inspectorShown;
    private Tween? _inspectorTween;
    private Label _inspPidLabel = null!;
    private Label _inspModeLabel = null!;
    private Label _inspStateLabel = null!;
    private PanelContainer _inspStateBadge = null!;
    private StyleBoxFlat _inspStateBadgeStyle = null!;
    private Label _inspPriorityLabel = null!;
    private Label _inspAffinityLabel = null!;
    private Label _inspThreadsHandlesLabel = null!;
    private Label _inspCpuTimeLabel = null!;
    private Label _inspMemoryLabel = null!;
    private Label _inspElapsedLabel = null!;
    private Label _inspHasExitedLabel = null!;
    private Label _inspExitCodeLabel = null!;
    private ProgressBar _inspLifetimeBar = null!;
    private StyleBoxFlat _inspLifetimeFill = null!;
    private Label _inspLifetimeCaption = null!;
    private Label _inspStdoutCountLabel = null!;
    private Control _schedulerSection = null!;
    private HBoxContainer _priorityRow = null!;
    private readonly Dictionary<string, Button> _priorityButtons = new();
    private readonly Dictionary<SchedulerPolicy, Button> _schedulerPolicyButtons = new();
    private Label _schedulerMetricsLabel = null!;
    private HBoxContainer _quotaRow = null!;
    private HBoxContainer _pipeRow = null!;
    private PanelContainer _osVerifyModal = null!;
    private RichTextLabel _osVerifyText = null!;
    private string? _lastPriorityLabel;
    private HBoxContainer _kernelOpsRow = null!;
    private Button _pinCoreBtn = null!;
    private Button _harvestButton = null!;
    private Button _killTreeButton = null!;
    private Control _descendantsSection = null!;
    private VBoxContainer _descendantsList = null!;
    private string _lastDescendantSignature = "";
    private RichTextLabel _inspStdoutLog = null!;
    private Color? _lastBadgeColor;

    // Bottom kernel console & live graph
    private RichTextLabel _kernelConsole = null!;
    private Label _consoleCountLabel = null!;
    private LiveTelemetryGraph _telemetryGraph = null!;
    private Button _graphModeBtn = null!;
    private int _consoleEventCount;
    private int _lastStdoutCount = -1;
    private int? _lastInspectedPid;

    // Empty-state hint
    private Control _emptyState = null!;

    private enum ButtonVariant
    {
        Ghost,
        Tinted,
        Solid
    }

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
        AppendKernelLog("STORAGE", $"KernelStorage ready -> {_supervisor.Storage.RootDirectory}");
    }


    public override void _Process(double delta)
    {
        UpdateTelemetryBar(delta);
        UpdateFilterCounts();
        UpdateInspectorDrawer();
        AnimateIndicators();
    }

    // ══════════════════════════════════════════════════════════════════════════
    //  Theme
    // ══════════════════════════════════════════════════════════════════════════

    private void BuildTheme()
    {
        _hudTheme = new Theme { DefaultFont = UiFonts.Sans, DefaultFontSize = 13 };

        _hudTheme.SetFont("font", "Label", UiFonts.Sans);
        _hudTheme.SetFont("font", "Button", UiFonts.SansSemibold);
        _hudTheme.SetFont("normal_font", "RichTextLabel", UiFonts.Mono);
        _hudTheme.SetFont("bold_font", "RichTextLabel", UiFonts.MonoBold);
        _hudTheme.SetFontSize("font_size", "Label", 13);
        _hudTheme.SetFontSize("font_size", "Button", 12);
        _hudTheme.SetFontSize("normal_font_size", "RichTextLabel", 12);
        _hudTheme.SetFontSize("bold_font_size", "RichTextLabel", 12);
        _hudTheme.SetColor("font_color", "Label", ThemePalette.TextPrimary);
        _hudTheme.SetColor("font_color", "Button", ThemePalette.TextPrimary);
        _hudTheme.SetColor("default_color", "RichTextLabel", ThemePalette.TextPrimary);
        _hudTheme.SetColor("selection_color", "RichTextLabel", ThemePalette.RunningNormal.WithAlpha(0.3f));
        _hudTheme.SetConstant("line_separation", "RichTextLabel", 3);
        _hudTheme.SetStylebox("focus", "Button", new StyleBoxEmpty());

        // Slim, rounded scrollbars
        var grabber = Box(ThemePalette.BorderStrong, Colors.Transparent, 0, 3, 0, 0);
        var grabberHover = Box(ThemePalette.TextMuted.WithAlpha(0.8f), Colors.Transparent, 0, 3, 0, 0);
        var track = Box(Colors.Transparent, Colors.Transparent, 0, 3, 0, 0);
        track.ContentMarginLeft = 3;
        track.ContentMarginRight = 3;
        foreach (string type in new[] { "VScrollBar", "HScrollBar" })
        {
            _hudTheme.SetStylebox("scroll", type, track);
            _hudTheme.SetStylebox("scroll_focus", type, track);
            _hudTheme.SetStylebox("grabber", type, grabber);
            _hudTheme.SetStylebox("grabber_highlight", type, grabberHover);
            _hudTheme.SetStylebox("grabber_pressed", type, grabberHover);
        }

        _hudTheme.SetStylebox("separator", "HSeparator", new StyleBoxLine { Color = ThemePalette.BorderSoft, Thickness = 1 });
        _hudTheme.SetConstant("separation", "HSeparator", 10);

        // Tooltips
        var tip = Box(ThemePalette.SurfaceRaised.WithAlpha(0.98f), ThemePalette.BorderStrong, 1, 6, 10, 6);
        _hudTheme.SetStylebox("panel", "TooltipPanel", tip);
        _hudTheme.SetColor("font_color", "TooltipLabel", ThemePalette.TextPrimary);
        _hudTheme.SetFont("font", "TooltipLabel", UiFonts.Sans);
        _hudTheme.SetFontSize("font_size", "TooltipLabel", 12);
    }

    // ══════════════════════════════════════════════════════════════════════════
    //  Layout
    // ══════════════════════════════════════════════════════════════════════════

    private void BuildLayout()
    {
        var root = new Control
        {
            MouseFilter = Control.MouseFilterEnum.Ignore,
            Theme = _hudTheme
        };
        root.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        AddChild(root);

        BuildVignette(root);
        BuildEmptyState(root);
        BuildControlHints(root);
        BuildTopTelemetryBar(root);
        BuildFilterBar(root);
        BuildLeftSpawnDrawer(root);
        BuildRightInspectorDrawer(root);
        BuildBottomKernelConsole(root);
        BuildOsVerifyModal(root);
    }

    private static void BuildVignette(Control root)
    {
        var shader = new Shader
        {
            Code = """
                shader_type canvas_item;
                uniform float strength = 0.62;
                void fragment() {
                    vec2 uv = UV - 0.5;
                    uv.x *= 1.35;
                    float v = smoothstep(0.32, 0.95, length(uv));
                    COLOR = vec4(0.0, 0.0, 0.01, v * strength);
                }
                """
        };

        var vignette = new ColorRect
        {
            MouseFilter = Control.MouseFilterEnum.Ignore,
            Material = new ShaderMaterial { Shader = shader }
        };
        vignette.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        root.AddChild(vignette);
    }

    private void BuildEmptyState(Control root)
    {
        var backdrop = new PanelContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        StyleBoxFlat backdropStyle = Box(ThemePalette.SurfacePanel.WithAlpha(0.7f), ThemePalette.BorderSoft, 1, 12, 22, 12);
        backdropStyle.ShadowColor = ThemePalette.PanelShadow;
        backdropStyle.ShadowSize = 18;
        backdrop.AddThemeStyleboxOverride("panel", backdropStyle);
        backdrop.AnchorLeft = 0.5f;
        backdrop.AnchorRight = 0.5f;
        backdrop.AnchorTop = 0.5f;
        backdrop.AnchorBottom = 0.5f;
        backdrop.OffsetLeft = -250;
        backdrop.OffsetRight = 250;
        backdrop.OffsetTop = 118;
        backdrop.OffsetBottom = 178;
        backdrop.GrowHorizontal = Control.GrowDirection.Both;
        root.AddChild(backdrop);

        var box = new VBoxContainer
        {
            MouseFilter = Control.MouseFilterEnum.Ignore,
            Alignment = BoxContainer.AlignmentMode.Center
        };
        box.AddThemeConstantOverride("separation", 4);
        backdrop.AddChild(box);

        var title = new Label
        {
            Text = "NO CHILD PROCESSES ATTACHED",
            HorizontalAlignment = HorizontalAlignment.Center
        };
        title.AddThemeFontOverride("font", UiFonts.Caption);
        title.AddThemeFontSizeOverride("font_size", 12);
        title.AddThemeColorOverride("font_color", ThemePalette.TextSecondary);
        box.AddChild(title);

        var sub = new Label
        {
            Text = "Spawn a worker or launch a wave from the left panel to begin observing.",
            HorizontalAlignment = HorizontalAlignment.Center
        };
        sub.AddThemeColorOverride("font_color", ThemePalette.TextMuted);
        sub.AddThemeFontSizeOverride("font_size", 12);
        box.AddChild(sub);

        _emptyState = backdrop;
    }

    private void BuildTopTelemetryBar(Control root)
    {
        PanelContainer panel = CreateGlassPanel(14, 8);
        panel.AnchorLeft = 0;
        panel.AnchorRight = 1;
        panel.AnchorTop = 0;
        panel.AnchorBottom = 0;
        panel.OffsetLeft = Margin;
        panel.OffsetRight = -Margin;
        panel.OffsetTop = Margin;
        panel.OffsetBottom = Margin + TopBarHeight;
        root.AddChild(panel);

        var hbox = new HBoxContainer { Alignment = BoxContainer.AlignmentMode.Begin };
        hbox.AddThemeConstantOverride("separation", 10);
        panel.AddChild(hbox);

        // Brand block
        var brand = new HBoxContainer();
        brand.AddThemeConstantOverride("separation", 10);
        hbox.AddChild(brand);

        _liveDot = CreateDot(ThemePalette.ParentCrimson, 10);
        brand.AddChild(Centered(_liveDot));

        var brandText = new VBoxContainer();
        brandText.AddThemeConstantOverride("separation", -2);
        brand.AddChild(brandText);

        var title = new Label { Text = "ZOMBIE HUNTER" };
        title.AddThemeFontOverride("font", UiFonts.SansBold);
        title.AddThemeFontSizeOverride("font_size", 16);
        title.AddThemeColorOverride("font_color", ThemePalette.TextPrimary);
        brandText.AddChild(title);

        var subtitle = new Label { Text = "KERNEL OBSERVATORY" };
        subtitle.AddThemeFontOverride("font", UiFonts.Caption);
        subtitle.AddThemeFontSizeOverride("font_size", 9);
        subtitle.AddThemeColorOverride("font_color", ThemePalette.ParentCrimson);
        brandText.AddChild(subtitle);

        hbox.AddChild(CreateVDivider());

        // Parent PID
        (PanelContainer pidChip, _parentPidLabel, _) = CreateStatChip("PARENT PID", ThemePalette.RunningNormal);
        _parentPidLabel.Text = _supervisor.ParentPid.ToString();
        hbox.AddChild(pidChip);

        Button copyPidBtn = CreateButton("Copy PID", ThemePalette.RunningNormal, ButtonVariant.Ghost);
        copyPidBtn.TooltipText = "Copy the observatory's own PID to locate it in Task Manager / ps";
        copyPidBtn.Pressed += () =>
        {
            DisplayServer.ClipboardSet(_supervisor.ParentPid.ToString());
            AppendKernelLog("INFO", $"Copied Parent PID {_supervisor.ParentPid} to clipboard.");
        };
        hbox.AddChild(Centered(copyPidBtn));

        hbox.AddChild(CreateVDivider());

        // Lifecycle metrics
        (PanelContainer spawnedChip, _totalSpawnedLabel, _) = CreateStatChip("SPAWNED", ThemePalette.TextSecondary);
        (PanelContainer runChip, _runningCountLabel, _) = CreateStatChip("RUNNING", ThemePalette.RunningNormal);
        (PanelContainer zombieChip, _zombieCountLabel, _zombieDot) = CreateStatChip("ZOMBIES", ThemePalette.ZombieViolet);
        (PanelContainer hungChip, _hungCountLabel, _hungDot) = CreateStatChip("HUNG", ThemePalette.HungCrimson);
        hbox.AddChild(spawnedChip);
        hbox.AddChild(runChip);
        hbox.AddChild(zombieChip);
        hbox.AddChild(hungChip);

        hbox.AddChild(CreateVDivider());

        // Storage
        (PanelContainer storageChip, _storageStatsLabel, _) = CreateStatChip("KERNEL STORAGE", ThemePalette.StorageAccent, 150);
        hbox.AddChild(storageChip);

        Button openStorageBtn = CreateButton("Open", ThemePalette.StorageAccent, ButtonVariant.Tinted);
        openStorageBtn.TooltipText = "Open the KernelStorage sandbox in your file explorer";
        openStorageBtn.Pressed += () => _supervisor.Storage.OpenInFileExplorer();
        hbox.AddChild(Centered(openStorageBtn));

        Button purgeStorageBtn = CreateButton("Purge", ThemePalette.TextSecondary, ButtonVariant.Ghost);
        purgeStorageBtn.TooltipText = "Delete transient files from KernelStorage";
        purgeStorageBtn.Pressed += () => _supervisor.PurgeKernelStorage();
        hbox.AddChild(Centered(purgeStorageBtn));

        Button exportHtmlBtn = CreateButton("Export HTML", ThemePalette.ExitedEmerald, ButtonVariant.Tinted);
        exportHtmlBtn.TooltipText = "Generate and open an HTML lab report now (also auto-generated on session exit)";
        exportHtmlBtn.Pressed += () =>
        {
            string? path = _supervisor.ExportSessionHtmlReport();
            if (!string.IsNullOrEmpty(path))
            {
                OS.ShellOpen(path);
            }
        };
        hbox.AddChild(Centered(exportHtmlBtn));

        hbox.AddChild(new Control { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, MouseFilter = Control.MouseFilterEnum.Ignore });

        // Orphan guarantee badge + OS table verification
        hbox.AddChild(Centered(CreatePill("0 ORPHANS", ThemePalette.ExitedEmerald, withDot: true)));

        Button verifyOsBtn = CreateButton("Verify OS", ThemePalette.PriorityAccent, ButtonVariant.Tinted);
        verifyOsBtn.TooltipText = "Run tasklist / ps to verify 1:1 OS PID parity";
        verifyOsBtn.Pressed += ShowOsVerifyModal;
        hbox.AddChild(Centered(verifyOsBtn));

        Button autoReapBtn = CreateButton("Auto-Reap: OFF", ThemePalette.ZombieViolet, ButtonVariant.Ghost);
        autoReapBtn.TooltipText = "Toggle automatic WaitForExit() harvesting when children exit";
        autoReapBtn.Pressed += () =>
        {
            _supervisor.AutoReapEnabled = !_supervisor.AutoReapEnabled;
            autoReapBtn.Text = _supervisor.AutoReapEnabled ? "Auto-Reap: ON" : "Auto-Reap: OFF";
            ApplyButtonStyle(autoReapBtn, ThemePalette.ExitedEmerald,
                _supervisor.AutoReapEnabled ? ButtonVariant.Tinted : ButtonVariant.Ghost);
        };
        hbox.AddChild(Centered(autoReapBtn));

        Button resetViewBtn = CreateButton("Reset View  R", ThemePalette.TextSecondary, ButtonVariant.Ghost);
        resetViewBtn.TooltipText = "Reset the orbit camera (R)";
        resetViewBtn.Pressed += () => _camera.ResetView();
        hbox.AddChild(Centered(resetViewBtn));
    }

    private void BuildFilterBar(Control root)
    {
        var panel = new PanelContainer { MouseFilter = Control.MouseFilterEnum.Stop };
        StyleBoxFlat style = Box(ThemePalette.SurfacePanel, ThemePalette.BorderSoft, 1, 20, 5, 5);
        style.ShadowColor = ThemePalette.PanelShadow;
        style.ShadowSize = 14;
        style.ShadowOffset = new Vector2(0, 4);
        panel.AddThemeStyleboxOverride("panel", style);
        panel.AnchorLeft = 0.5f;
        panel.AnchorRight = 0.5f;
        panel.AnchorTop = 0;
        panel.AnchorBottom = 0;
        panel.OffsetLeft = -270;
        panel.OffsetRight = 270;
        panel.OffsetTop = SideTop;
        panel.OffsetBottom = SideTop + 40;
        panel.GrowHorizontal = Control.GrowDirection.Both;
        root.AddChild(panel);

        var hbox = new HBoxContainer { Alignment = BoxContainer.AlignmentMode.Center };
        hbox.AddThemeConstantOverride("separation", 4);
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
        var btn = new Button { Text = label, CustomMinimumSize = new Vector2(100, 28) };
        btn.AddThemeFontSizeOverride("font_size", 12);
        btn.MouseDefaultCursorShape = Control.CursorShape.PointingHand;
        btn.Pressed += () =>
        {
            _graph.ActiveFilter = filter;
            UpdateFilterButtonVisuals();
        };
        parent.AddChild(btn);
        _filterButtons[filter] = btn;
        _filterMeta[filter] = (label, accent);
    }

    private void UpdateFilterButtonVisuals()
    {
        foreach ((TopologyFilter filter, Button btn) in _filterButtons)
        {
            Color accent = _filterMeta[filter].Accent;
            bool active = filter == _graph.ActiveFilter;

            StyleBoxFlat normal = active
                ? Box(accent.WithAlpha(0.18f), accent.WithAlpha(0.65f), 1, 14, 12, 4)
                : Box(Colors.Transparent, Colors.Transparent, 1, 14, 12, 4);
            StyleBoxFlat hover = active
                ? Box(accent.WithAlpha(0.24f), accent.WithAlpha(0.85f), 1, 14, 12, 4)
                : Box(Colors.White.WithAlpha(0.05f), ThemePalette.BorderSoft, 1, 14, 12, 4);
            StyleBoxFlat pressed = Box(accent.WithAlpha(0.32f), accent, 1, 14, 12, 4);

            btn.AddThemeStyleboxOverride("normal", normal);
            btn.AddThemeStyleboxOverride("hover", hover);
            btn.AddThemeStyleboxOverride("pressed", pressed);

            Color textColor = active ? accent.Lightened(0.25f) : ThemePalette.TextMuted;
            btn.AddThemeColorOverride("font_color", textColor);
            btn.AddThemeColorOverride("font_hover_color", active ? textColor : ThemePalette.TextPrimary);
            btn.AddThemeColorOverride("font_pressed_color", accent.Lightened(0.3f));
            btn.AddThemeColorOverride("font_focus_color", textColor);
        }
    }

    private void UpdateFilterCounts()
    {
        (int running, int zombie, int hung, int exited) = _supervisor.GetStateCounts();
        int all = running + zombie + hung + exited;

        foreach ((TopologyFilter filter, Button btn) in _filterButtons)
        {
            int count = filter switch
            {
                TopologyFilter.All => all,
                TopologyFilter.Running => running,
                TopologyFilter.Zombie => zombie,
                TopologyFilter.Hung => hung,
                TopologyFilter.Exited => exited,
                _ => 0
            };
            string text = $"{_filterMeta[filter].Label}  {count}";
            if (btn.Text != text)
            {
                btn.Text = text;
            }
        }
    }

    private void BuildLeftSpawnDrawer(Control root)
    {
        PanelContainer panel = CreateGlassPanel(12, 12);
        panel.AnchorLeft = 0;
        panel.AnchorRight = 0;
        panel.AnchorTop = 0;
        panel.AnchorBottom = 1;
        panel.OffsetLeft = Margin;
        panel.OffsetRight = Margin + LeftDrawerWidth;
        panel.OffsetTop = SideTop;
        panel.OffsetBottom = SideBottom;
        root.AddChild(panel);

        var outerVBox = new VBoxContainer { SizeFlagsVertical = Control.SizeFlags.ExpandFill };
        outerVBox.AddThemeConstantOverride("separation", 8);
        panel.AddChild(outerVBox);

        var scroll = new ScrollContainer
        {
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
            SizeFlagsVertical = Control.SizeFlags.ExpandFill
        };
        outerVBox.AddChild(scroll);

        var vbox = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        vbox.AddThemeConstantOverride("separation", 5);
        scroll.AddChild(vbox);

        vbox.AddChild(CreateSectionHeader("SPAWN CHILD PROCESS", ThemePalette.RunningNormal, "Process.Start()"));

        AddSpawnCard(vbox, "Normal Worker", "2–3s runtime  ·  exit 0", ThemePalette.RunningNormal,
            () => _supervisor.SpawnChild(WorkerMode.Normal));
        AddSpawnCard(vbox, "Slow I/O Worker", "4–5s runtime  ·  exit 0", ThemePalette.RunningSlow,
            () => _supervisor.SpawnChild(WorkerMode.Slow));
        AddSpawnCard(vbox, "Storage I/O", "file IPC via KernelStorage", ThemePalette.RunningStorage,
            () => _supervisor.SpawnChild(WorkerMode.IoStorage));
        AddSpawnCard(vbox, "Multi-Thread Burst (×4)", "spawns 4 parallel workers (4 threads each)", ThemePalette.RunningBurst, () =>
        {
            for (int i = 0; i < 4; i++)
            {
                _supervisor.SpawnChild(WorkerMode.Burst);
            }
        });
        AddSpawnCard(vbox, "Hung / Deadlock", "> 6s  ·  never exits  ·  spawns sub-child", ThemePalette.HungCrimson,
            () => _supervisor.SpawnChild(WorkerMode.Hang));
        AddSpawnCard(vbox, "3-Gen Grandchild Tree", "child → 2 grandchildren → 2 great-grand", ThemePalette.RunningBurst,
            () => _supervisor.SpawnChild(WorkerMode.GrandchildTree));
        AddSpawnCard(vbox, "Orphan Maker", "spawns grandchild then exits immediately", ThemePalette.PriorityAccent,
            () => _supervisor.SpawnChild(WorkerMode.OrphanParent));
        AddSpawnCard(vbox, "Memory Leak", "grows heap (+16 MB/step) for quota test", ThemePalette.HungCrimson,
            () => _supervisor.SpawnChild(WorkerMode.Leak));
        AddSpawnCard(vbox, "CPU Spin", "100% single-core spin for CPU cap test", ThemePalette.RunningSlow,
            () => _supervisor.SpawnChild(WorkerMode.Spin));
        AddSpawnCard(vbox, "Fault Worker", "1.5s runtime  ·  exit 1", ThemePalette.ParentCrimson,
            () => _supervisor.SpawnChild(WorkerMode.Error));

        vbox.AddChild(new Control { CustomMinimumSize = new Vector2(0, 4) });
        vbox.AddChild(CreateSectionHeader("CPU SCHEDULER POLICY", ThemePalette.PriorityAccent, "live dispatch"));

        var schedGrid = new GridContainer { Columns = 2, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        schedGrid.AddThemeConstantOverride("h_separation", 6);
        schedGrid.AddThemeConstantOverride("v_separation", 6);
        vbox.AddChild(schedGrid);

        AddSchedulerPolicyButton(schedGrid, "OS Default", SchedulerPolicy.OsDefault);
        AddSchedulerPolicyButton(schedGrid, "Round-Robin", SchedulerPolicy.RoundRobin);
        AddSchedulerPolicyButton(schedGrid, "Priority", SchedulerPolicy.PriorityPreemptive);
        AddSchedulerPolicyButton(schedGrid, "SJF", SchedulerPolicy.ShortestJobFirst);
        UpdateSchedulerPolicyVisuals();

        _schedulerMetricsLabel = new Label { Text = "Ctx/s: 0.0 · Wait: 0.0s · TAT: 0.0s" };
        _schedulerMetricsLabel.AddThemeFontOverride("font", UiFonts.Mono);
        _schedulerMetricsLabel.AddThemeFontSizeOverride("font_size", 10);
        _schedulerMetricsLabel.AddThemeColorOverride("font_color", ThemePalette.TextMuted);
        vbox.AddChild(_schedulerMetricsLabel);

        vbox.AddChild(new Control { CustomMinimumSize = new Vector2(0, 4) });
        vbox.AddChild(CreateSectionHeader("CONCURRENCY WAVES", ThemePalette.RunningBurst, "batch spawn"));

        var waveGrid = new GridContainer { Columns = 2, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        waveGrid.AddThemeConstantOverride("h_separation", 6);
        waveGrid.AddThemeConstantOverride("v_separation", 6);
        vbox.AddChild(waveGrid);

        AddWaveCard(waveGrid, "Concurrent Mix", "2N+1S+1E", 4, ThemePalette.RunningNormal, () =>
        {
            _supervisor.SpawnChild(WorkerMode.Normal);
            _supervisor.SpawnChild(WorkerMode.Normal);
            _supervisor.SpawnChild(WorkerMode.Slow);
            _supervisor.SpawnChild(WorkerMode.Error);
        });

        AddWaveCard(waveGrid, "Zombie Pile-up", "4N", 4, ThemePalette.ZombieViolet, () =>
        {
            for (int i = 0; i < 4; i++)
            {
                _supervisor.SpawnChild(WorkerMode.Normal);
            }
        });

        AddWaveCard(waveGrid, "Runaway Tree", "1H+2N", 3, ThemePalette.HungCrimson, () =>
        {
            _supervisor.SpawnChild(WorkerMode.Hang);
            _supervisor.SpawnChild(WorkerMode.Normal);
            _supervisor.SpawnChild(WorkerMode.Normal);
        });

        AddWaveCard(waveGrid, "Kernel Stress", "N·S·IO·MT·E", 5, ThemePalette.RunningBurst, () =>
        {
            _supervisor.SpawnChild(WorkerMode.Normal);
            _supervisor.SpawnChild(WorkerMode.Slow);
            _supervisor.SpawnChild(WorkerMode.IoStorage);
            _supervisor.SpawnChild(WorkerMode.Burst);
            _supervisor.SpawnChild(WorkerMode.Error);
        });

        // Pinned footer so global Reap / Kill controls are always visible without scrolling
        outerVBox.AddChild(new HSeparator());
        outerVBox.AddChild(CreateSectionHeader("GLOBAL KERNEL OPS", ThemePalette.ExitedEmerald, "all PIDs"));

        var opsGrid = new GridContainer { Columns = 2, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        opsGrid.AddThemeConstantOverride("h_separation", 6);
        opsGrid.AddThemeConstantOverride("v_separation", 6);
        outerVBox.AddChild(opsGrid);

        AddOpButton(opsGrid, "Reap Zombies", "WaitForExit()", ThemePalette.ZombieViolet,
            () => _supervisor.ReapAllZombies());
        AddOpButton(opsGrid, "Kill Hung Trees", "SIGKILL tree", ThemePalette.HungCrimson,
            () => _supervisor.KillAllHungTrees());
        AddOpButton(opsGrid, "Clean All", "reap + kill hung", ThemePalette.ExitedEmerald, () =>
        {
            _supervisor.ReapAllZombies();
            _supervisor.KillAllHungTrees();
        });
        AddOpButton(opsGrid, "Dump All PCBs", "→ KernelStorage", ThemePalette.StorageAccent,
            () => _supervisor.DumpAllProcessSnapshots());

    }

    private static void BuildControlHints(Control root)
    {
        var pill = new PanelContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        pill.AddThemeStyleboxOverride("panel", Box(ThemePalette.SurfacePanel.WithAlpha(0.72f), ThemePalette.BorderSoft, 1, 14, 14, 4));
        pill.AnchorLeft = 0.5f;
        pill.AnchorRight = 0.5f;
        pill.AnchorTop = 1;
        pill.AnchorBottom = 1;
        pill.OffsetLeft = -250;
        pill.OffsetRight = 250;
        pill.OffsetTop = SideBottom - 32;
        pill.OffsetBottom = SideBottom - 2;
        pill.GrowHorizontal = Control.GrowDirection.Both;
        pill.GrowVertical = Control.GrowDirection.Begin;
        root.AddChild(pill);

        var hints = new HBoxContainer { MouseFilter = Control.MouseFilterEnum.Ignore, Alignment = BoxContainer.AlignmentMode.Center };
        hints.AddThemeConstantOverride("separation", 14);
        pill.AddChild(hints);

        hints.AddChild(CreateKeyHint("RMB", "Orbit"));
        hints.AddChild(CreateKeyHint("MMB", "Pan"));
        hints.AddChild(CreateKeyHint("Shift+RMB", "Pan"));
        hints.AddChild(CreateKeyHint("Wheel", "Zoom"));
        hints.AddChild(CreateKeyHint("LMB", "Select"));
        hints.AddChild(CreateKeyHint("R", "Reset"));
    }

    private void BuildRightInspectorDrawer(Control root)
    {
        _inspectorPanel = CreateGlassPanel(14, 12);
        _inspectorPanel.AnchorLeft = 1;
        _inspectorPanel.AnchorRight = 1;
        _inspectorPanel.AnchorTop = 0;
        _inspectorPanel.AnchorBottom = 1;
        _inspectorPanel.OffsetLeft = -(InspectorWidth + Margin);
        _inspectorPanel.OffsetRight = -Margin;
        _inspectorPanel.OffsetTop = SideTop;
        _inspectorPanel.OffsetBottom = SideBottom;
        _inspectorPanel.Visible = false;
        root.AddChild(_inspectorPanel);

        var vbox = new VBoxContainer();
        vbox.AddThemeConstantOverride("separation", 8);
        _inspectorPanel.AddChild(vbox);

        // Header
        var headerRow = new HBoxContainer();
        headerRow.AddThemeConstantOverride("separation", 6);
        vbox.AddChild(headerRow);
        Control header = CreateSectionHeader("PROCESS INSPECTOR", ThemePalette.ZombieViolet, "PCB");
        header.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        headerRow.AddChild(header);

        Button focusBtn = CreateButton("Focus", ThemePalette.RunningNormal, ButtonVariant.Tinted);
        focusBtn.TooltipText = "Fly the camera to this node";
        focusBtn.Pressed += () =>
        {
            if (_graph.SelectedPid is int pid)
            {
                _camera.FocusOnNode(pid);
            }
        };
        headerRow.AddChild(focusBtn);

        Button closeBtn = CreateButton("×", ThemePalette.TextSecondary, ButtonVariant.Ghost);
        closeBtn.CustomMinimumSize = new Vector2(28, 0);
        closeBtn.AddThemeFontSizeOverride("font_size", 15);
        closeBtn.TooltipText = "Deselect";
        closeBtn.Pressed += () => _graph.SelectNode(null);
        headerRow.AddChild(closeBtn);

        // Hero: PID + state badge
        var heroPanel = new PanelContainer();
        heroPanel.AddThemeStyleboxOverride("panel", Box(ThemePalette.SurfaceInset, ThemePalette.BorderSoft, 1, 10, 14, 10));
        vbox.AddChild(heroPanel);

        var heroVBox = new VBoxContainer();
        heroVBox.AddThemeConstantOverride("separation", 8);
        heroPanel.AddChild(heroVBox);

        var hero = new HBoxContainer();
        heroVBox.AddChild(hero);

        var pidCol = new VBoxContainer();
        pidCol.AddThemeConstantOverride("separation", -2);
        pidCol.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        hero.AddChild(pidCol);
        pidCol.AddChild(CreateCaption("OS PID"));
        _inspPidLabel = new Label { Text = "-" };
        _inspPidLabel.AddThemeFontOverride("font", UiFonts.MonoBold);
        _inspPidLabel.AddThemeFontSizeOverride("font_size", 26);
        pidCol.AddChild(_inspPidLabel);

        var stateCol = new VBoxContainer { Alignment = BoxContainer.AlignmentMode.Center };
        stateCol.AddThemeConstantOverride("separation", 4);
        hero.AddChild(stateCol);

        _inspStateBadgeStyle = Box(ThemePalette.RunningNormal.WithAlpha(0.16f), ThemePalette.RunningNormal.WithAlpha(0.6f), 1, 10, 10, 2);
        _inspStateBadge = new PanelContainer { SizeFlagsHorizontal = Control.SizeFlags.ShrinkEnd };
        _inspStateBadge.AddThemeStyleboxOverride("panel", _inspStateBadgeStyle);
        stateCol.AddChild(_inspStateBadge);
        _inspStateLabel = new Label { Text = "-", HorizontalAlignment = HorizontalAlignment.Center };
        _inspStateLabel.AddThemeFontOverride("font", UiFonts.Caption);
        _inspStateLabel.AddThemeFontSizeOverride("font_size", 11);
        _inspStateBadge.AddChild(_inspStateLabel);

        _inspModeLabel = new Label { Text = "-", HorizontalAlignment = HorizontalAlignment.Right };
        _inspModeLabel.AddThemeFontOverride("font", UiFonts.Mono);
        _inspModeLabel.AddThemeFontSizeOverride("font_size", 11);
        _inspModeLabel.AddThemeColorOverride("font_color", ThemePalette.TextSecondary);
        stateCol.AddChild(_inspModeLabel);

        // Lifetime vs. hung threshold
        var lifetimeRow = new HBoxContainer();
        heroVBox.AddChild(lifetimeRow);
        Label lifeCaption = CreateCaption("LIFETIME");
        lifeCaption.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        lifetimeRow.AddChild(lifeCaption);
        _inspLifetimeCaption = new Label { Text = "" };
        _inspLifetimeCaption.AddThemeFontOverride("font", UiFonts.Mono);
        _inspLifetimeCaption.AddThemeFontSizeOverride("font_size", 10);
        _inspLifetimeCaption.AddThemeColorOverride("font_color", ThemePalette.TextMuted);
        lifetimeRow.AddChild(_inspLifetimeCaption);

        _inspLifetimeFill = Box(ThemePalette.RunningNormal, Colors.Transparent, 0, 3, 0, 0);
        _inspLifetimeBar = new ProgressBar
        {
            MinValue = 0,
            MaxValue = 1,
            Step = 0,
            ShowPercentage = false,
            CustomMinimumSize = new Vector2(0, 6),
            MouseFilter = Control.MouseFilterEnum.Ignore
        };
        _inspLifetimeBar.AddThemeStyleboxOverride("background", Box(Colors.White.WithAlpha(0.06f), Colors.Transparent, 0, 3, 0, 0));
        _inspLifetimeBar.AddThemeStyleboxOverride("fill", _inspLifetimeFill);
        heroVBox.AddChild(_inspLifetimeBar);

        // Key/value telemetry
        var grid = new GridContainer { Columns = 2 };
        grid.AddThemeConstantOverride("h_separation", 12);
        grid.AddThemeConstantOverride("v_separation", 5);
        vbox.AddChild(grid);

        _inspPriorityLabel = CreateKeyValueRow(grid, "Priority class");
        _inspAffinityLabel = CreateKeyValueRow(grid, "CPU affinity");
        _inspThreadsHandlesLabel = CreateKeyValueRow(grid, "Threads / handles");
        _inspCpuTimeLabel = CreateKeyValueRow(grid, "CPU time");
        _inspMemoryLabel = CreateKeyValueRow(grid, "Working set");
        _inspElapsedLabel = CreateKeyValueRow(grid, "Elapsed");
        _inspHasExitedLabel = CreateKeyValueRow(grid, "HasExited");
        _inspExitCodeLabel = CreateKeyValueRow(grid, "ExitCode");

        // Scheduler & storage controls
        var schedulerBox = new VBoxContainer();
        schedulerBox.AddThemeConstantOverride("separation", 6);
        vbox.AddChild(schedulerBox);
        _schedulerSection = schedulerBox;

        schedulerBox.AddChild(CreateSectionHeader("SCHEDULER & STORAGE", ThemePalette.PriorityAccent, null));

        _priorityRow = new HBoxContainer();
        _priorityRow.AddThemeConstantOverride("separation", 4);
        schedulerBox.AddChild(_priorityRow);

        AddPriorityButton("Low", nameof(ProcessPriorityClass.BelowNormal), ProcessPriorityClass.BelowNormal);
        AddPriorityButton("Normal", nameof(ProcessPriorityClass.Normal), ProcessPriorityClass.Normal);
        AddPriorityButton("High", nameof(ProcessPriorityClass.AboveNormal), ProcessPriorityClass.AboveNormal);

        _kernelOpsRow = new HBoxContainer();
        _kernelOpsRow.AddThemeConstantOverride("separation", 6);
        vbox.AddChild(_kernelOpsRow);

        _pinCoreBtn = CreateButton("Pin Core 0", ThemePalette.PriorityAccent, ButtonVariant.Tinted);
        _pinCoreBtn.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        _pinCoreBtn.TooltipText = "Toggle ProcessorAffinity between Core 0 and all cores";
        _pinCoreBtn.Pressed += () =>
        {
            if (_graph.SelectedPid is int pid && _supervisor.GetRecord(pid) is ProcessRecord rec)
            {
                _supervisor.SetCoreAffinity(pid, !rec.IsCorePinned);
            }
        };

        Button dumpPcbBtn = CreateButton("Dump PCB", ThemePalette.StorageAccent, ButtonVariant.Tinted);
        dumpPcbBtn.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        dumpPcbBtn.TooltipText = "Write this process's PCB snapshot as JSON into KernelStorage";
        dumpPcbBtn.Pressed += () =>
        {
            if (_graph.SelectedPid is int pid)
            {
                _supervisor.DumpProcessSnapshot(pid);
            }
        };

        _kernelOpsRow.AddChild(_pinCoreBtn);
        _kernelOpsRow.AddChild(dumpPcbBtn);

        // Windows Job Object Quotas
        _quotaRow = new HBoxContainer();
        _quotaRow.AddThemeConstantOverride("separation", 4);
        schedulerBox.AddChild(_quotaRow);

        Button capRamBtn = CreateButton("Cap 48MB", ThemePalette.HungCrimson, ButtonVariant.Ghost);
        capRamBtn.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        capRamBtn.TooltipText = "Enforce Windows Job Object 48 MB hard RAM limit";
        capRamBtn.Pressed += () => ApplyQuotaToSelected(48, null);

        Button capCpuBtn = CreateButton("Cap 20% CPU", ThemePalette.PriorityAccent, ButtonVariant.Ghost);
        capCpuBtn.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        capCpuBtn.TooltipText = "Enforce Windows Job Object 20% hard CPU rate cap";
        capCpuBtn.Pressed += () => ApplyQuotaToSelected(null, 20);

        Button capBothBtn = CreateButton("Cap Both", ThemePalette.ParentCrimson, ButtonVariant.Ghost);
        capBothBtn.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        capBothBtn.TooltipText = "Enforce 48 MB RAM + 20% CPU Job Object quota";
        capBothBtn.Pressed += () => ApplyQuotaToSelected(48, 20);

        _quotaRow.AddChild(capRamBtn);
        _quotaRow.AddChild(capCpuBtn);
        _quotaRow.AddChild(capBothBtn);

        // Bidirectional Named-Pipe IPC
        _pipeRow = new HBoxContainer();
        _pipeRow.AddThemeConstantOverride("separation", 4);
        schedulerBox.AddChild(_pipeRow);

        AddPipeCmdButton("Ping", "ping", "Send PING over NamedPipe");
        AddPipeCmdButton("Throttle", "throttle 1200", "Throttle worker loop via NamedPipe");
        AddPipeCmdButton("Resume", "unthrottle", "Restore normal pace via NamedPipe");
        AddPipeCmdButton("Flush", "flush", "Flush IPC state to KernelStorage via NamedPipe");

        _harvestButton = CreateButton("Harvest Exit Status  ·  WaitForExit()", ThemePalette.ZombieViolet, ButtonVariant.Solid);
        _harvestButton.CustomMinimumSize = new Vector2(0, 36);
        _harvestButton.Pressed += () =>
        {
            if (_graph.SelectedPid is int pid)
            {
                _supervisor.HarvestZombie(pid);
            }
        };
        vbox.AddChild(_harvestButton);

        _killTreeButton = CreateButton("Terminate Process Tree  ·  Kill(true)", ThemePalette.HungCrimson, ButtonVariant.Solid);
        _killTreeButton.CustomMinimumSize = new Vector2(0, 36);
        _killTreeButton.Pressed += () =>
        {
            if (_graph.SelectedPid is int pid)
            {
                _supervisor.TerminateProcessTree(pid);
            }
        };
        vbox.AddChild(_killTreeButton);

        // Grandchildren / Descendants
        _descendantsSection = CreateSectionHeader("GRANDCHILDREN / TREE", ThemePalette.PriorityAccent, "PPID links");
        vbox.AddChild(_descendantsSection);

        _descendantsList = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        _descendantsList.AddThemeConstantOverride("separation", 4);
        vbox.AddChild(_descendantsList);

        // Live stdout
        var stdoutHeader = new HBoxContainer();
        vbox.AddChild(stdoutHeader);
        Control stdoutTitle = CreateSectionHeader("LIVE STDOUT", ThemePalette.RunningNormal, null);
        stdoutTitle.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        stdoutHeader.AddChild(stdoutTitle);
        _inspStdoutCountLabel = new Label { Text = "" };
        _inspStdoutCountLabel.AddThemeFontOverride("font", UiFonts.Mono);
        _inspStdoutCountLabel.AddThemeFontSizeOverride("font_size", 10);
        _inspStdoutCountLabel.AddThemeColorOverride("font_color", ThemePalette.TextMuted);
        stdoutHeader.AddChild(_inspStdoutCountLabel);

        var stdoutInset = new PanelContainer { SizeFlagsVertical = Control.SizeFlags.ExpandFill };
        stdoutInset.AddThemeStyleboxOverride("panel", Box(ThemePalette.SurfaceInset, ThemePalette.BorderSoft, 1, 8, 10, 8));
        vbox.AddChild(stdoutInset);

        _inspStdoutLog = new RichTextLabel
        {
            BbcodeEnabled = true,
            ScrollFollowing = true,
            SelectionEnabled = true,
            SizeFlagsVertical = Control.SizeFlags.ExpandFill
        };
        _inspStdoutLog.AddThemeFontSizeOverride("normal_font_size", 11);
        _inspStdoutLog.AddThemeColorOverride("default_color", ThemePalette.TextSecondary);
        stdoutInset.AddChild(_inspStdoutLog);
    }

    private void AddPriorityButton(string text, string priorityKey, ProcessPriorityClass priority)
    {
        Button btn = CreateButton(text, ThemePalette.PriorityAccent, ButtonVariant.Ghost);
        btn.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        btn.TooltipText = $"Set PriorityClass = {priority}";
        btn.Pressed += () => SetSelectedPriority(priority);
        _priorityRow.AddChild(btn);
        _priorityButtons[priorityKey] = btn;
    }

    private void BuildBottomKernelConsole(Control root)
    {
        var row = new HBoxContainer
        {
            AnchorLeft = 0,
            AnchorRight = 1,
            AnchorTop = 1,
            AnchorBottom = 1,
            OffsetLeft = Margin,
            OffsetRight = -Margin,
            OffsetTop = -(ConsoleHeight + Margin),
            OffsetBottom = -Margin
        };
        row.AddThemeConstantOverride("separation", 10);
        root.AddChild(row);

        PanelContainer panel = CreateGlassPanel(14, 10);
        panel.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        panel.SizeFlagsStretchRatio = 1.55f;
        row.AddChild(panel);

        var vbox = new VBoxContainer();
        vbox.AddThemeConstantOverride("separation", 8);
        panel.AddChild(vbox);

        var headerRow = new HBoxContainer();
        headerRow.AddThemeConstantOverride("separation", 10);
        vbox.AddChild(headerRow);

        Control header = CreateSectionHeader("KERNEL EVENT CONSOLE", ThemePalette.ParentCrimson, "async IPC  ·  lifecycle  ·  storage");
        header.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        headerRow.AddChild(header);

        _consoleCountLabel = new Label { Text = "0 events", VerticalAlignment = VerticalAlignment.Center };
        _consoleCountLabel.AddThemeFontOverride("font", UiFonts.Mono);
        _consoleCountLabel.AddThemeFontSizeOverride("font_size", 10);
        _consoleCountLabel.AddThemeColorOverride("font_color", ThemePalette.TextMuted);
        headerRow.AddChild(_consoleCountLabel);

        Button clearBtn = CreateButton("Clear", ThemePalette.TextSecondary, ButtonVariant.Ghost);
        clearBtn.Pressed += () =>
        {
            _kernelConsole.Clear();
            _consoleEventCount = 0;
            _consoleCountLabel.Text = "0 events";
        };
        headerRow.AddChild(clearBtn);

        var inset = new PanelContainer { SizeFlagsVertical = Control.SizeFlags.ExpandFill };
        inset.AddThemeStyleboxOverride("panel", Box(ThemePalette.SurfaceInset, ThemePalette.BorderSoft, 1, 8, 12, 8));
        vbox.AddChild(inset);

        _kernelConsole = new RichTextLabel
        {
            BbcodeEnabled = true,
            ScrollFollowing = true,
            SelectionEnabled = true,
            SizeFlagsVertical = Control.SizeFlags.ExpandFill
        };
        inset.AddChild(_kernelConsole);

        // Live Telemetry Graph Panel
        PanelContainer graphPanel = CreateGlassPanel(14, 10);
        graphPanel.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        graphPanel.SizeFlagsStretchRatio = 1.0f;
        row.AddChild(graphPanel);

        var graphVBox = new VBoxContainer();
        graphVBox.AddThemeConstantOverride("separation", 6);
        graphPanel.AddChild(graphVBox);

        var graphHeader = new HBoxContainer();
        graphHeader.AddThemeConstantOverride("separation", 8);
        graphVBox.AddChild(graphHeader);

        Control graphTitle = CreateSectionHeader("LIVE TELEMETRY GRAPH", ThemePalette.RunningNormal, "real-time");
        graphTitle.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        graphHeader.AddChild(graphTitle);

        _graphModeBtn = CreateButton("States", ThemePalette.RunningStorage, ButtonVariant.Tinted);
        _graphModeBtn.TooltipText = "Switch between Process/Grandchild counts and CPU/RAM usage";
        _graphModeBtn.Pressed += () =>
        {
            _telemetryGraph.Mode = _telemetryGraph.Mode == LiveTelemetryGraph.GraphMode.ProcessStates
                ? LiveTelemetryGraph.GraphMode.CpuAndMemory
                : LiveTelemetryGraph.GraphMode.ProcessStates;
            _graphModeBtn.Text = _telemetryGraph.Mode == LiveTelemetryGraph.GraphMode.ProcessStates ? "States" : "CPU·RAM";
            _telemetryGraph.QueueRedraw();
        };
        graphHeader.AddChild(_graphModeBtn);

        _telemetryGraph = new LiveTelemetryGraph
        {
            SizeFlagsVertical = Control.SizeFlags.ExpandFill,
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill
        };
        _telemetryGraph.Bind(_supervisor);
        graphVBox.AddChild(_telemetryGraph);
    }

    private void AddSchedulerPolicyButton(GridContainer parent, string label, SchedulerPolicy policy)
    {
        Button btn = CreateButton(label, ThemePalette.PriorityAccent, ButtonVariant.Ghost);
        btn.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        btn.Pressed += () =>
        {
            _supervisor.Scheduler.SetPolicy(policy, _supervisor);
            UpdateSchedulerPolicyVisuals();
        };
        parent.AddChild(btn);
        _schedulerPolicyButtons[policy] = btn;
    }

    private void UpdateSchedulerPolicyVisuals()
    {
        foreach ((SchedulerPolicy pol, Button btn) in _schedulerPolicyButtons)
        {
            ApplyButtonStyle(btn, ThemePalette.PriorityAccent,
                pol == _supervisor.Scheduler.Policy ? ButtonVariant.Tinted : ButtonVariant.Ghost);
        }
    }

    private void ApplyQuotaToSelected(int? ramMb, int? cpuPct)
    {
        if (_graph.SelectedPid is int pid)
        {
            _supervisor.ApplyProcessQuota(pid, ramMb, cpuPct);
        }
    }

    private void AddPipeCmdButton(string label, string command, string tooltip)
    {
        Button btn = CreateButton(label, ThemePalette.RunningStorage, ButtonVariant.Ghost);
        btn.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        btn.TooltipText = tooltip;
        btn.Pressed += () =>
        {
            if (_graph.SelectedPid is int pid)
            {
                _supervisor.SendPipeCommand(pid, command);
            }
        };
        _pipeRow.AddChild(btn);
    }

    private void BuildOsVerifyModal(Control root)
    {
        _osVerifyModal = CreateGlassPanel(16, 14);
        _osVerifyModal.AnchorLeft = 0.5f;
        _osVerifyModal.AnchorRight = 0.5f;
        _osVerifyModal.AnchorTop = 0.5f;
        _osVerifyModal.AnchorBottom = 0.5f;
        _osVerifyModal.OffsetLeft = -420;
        _osVerifyModal.OffsetRight = 420;
        _osVerifyModal.OffsetTop = -260;
        _osVerifyModal.OffsetBottom = 260;
        _osVerifyModal.Visible = false;
        root.AddChild(_osVerifyModal);

        var vbox = new VBoxContainer();
        vbox.AddThemeConstantOverride("separation", 10);
        _osVerifyModal.AddChild(vbox);

        var headerRow = new HBoxContainer();
        headerRow.AddThemeConstantOverride("separation", 8);
        vbox.AddChild(headerRow);

        Control header = CreateSectionHeader("LIVE OS PROCESS TABLE VERIFICATION", ThemePalette.PriorityAccent, "tasklist / ps");
        header.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        headerRow.AddChild(header);

        Button refreshBtn = CreateButton("Refresh", ThemePalette.RunningNormal, ButtonVariant.Tinted);
        refreshBtn.Pressed += ShowOsVerifyModal;
        headerRow.AddChild(refreshBtn);

        Button closeBtn = CreateButton("Close", ThemePalette.TextSecondary, ButtonVariant.Ghost);
        closeBtn.Pressed += () => _osVerifyModal.Visible = false;
        headerRow.AddChild(closeBtn);

        var inset = new PanelContainer { SizeFlagsVertical = Control.SizeFlags.ExpandFill };
        inset.AddThemeStyleboxOverride("panel", Box(ThemePalette.SurfaceInset, ThemePalette.BorderSoft, 1, 10, 12, 10));
        vbox.AddChild(inset);

        _osVerifyText = new RichTextLabel
        {
            BbcodeEnabled = false,
            ScrollFollowing = false,
            SelectionEnabled = true,
            SizeFlagsVertical = Control.SizeFlags.ExpandFill
        };
        _osVerifyText.AddThemeFontOverride("normal_font", UiFonts.Mono);
        _osVerifyText.AddThemeFontSizeOverride("normal_font_size", 11);
        _osVerifyText.AddThemeColorOverride("default_color", ThemePalette.TextPrimary);
        inset.AddChild(_osVerifyText);
    }

    private void ShowOsVerifyModal()
    {
        _osVerifyModal.Visible = true;
        string rawOs = ProcessSupervisor.GetRawOsProcessTable();
        int liveTracked = _supervisor.GetAllRecords().Count(r => r.IsLive);
        int liveDescendants = _supervisor.Tree.Descendants.Count(d => d.Alive);
        _osVerifyText.Text =
            $"Parent Observatory PID: {_supervisor.ParentPid}\n" +
            $"Tracked Live Children: {liveTracked} | Tracked Live Grandchildren/Descendants: {liveDescendants}\n" +
            $"────────────────────────────────────────────────────────────────────────\n" +
            rawOs;
    }

    // ══════════════════════════════════════════════════════════════════════════
    //  Per-frame updates
    // ══════════════════════════════════════════════════════════════════════════

    private void SetSelectedPriority(ProcessPriorityClass priority)
    {
        if (_graph.SelectedPid is int pid)
        {
            _supervisor.SetProcessPriority(pid, priority);
        }
    }

    private void UpdateTelemetryBar(double delta)
    {
        (int running, int zombie, int hung, _) = _supervisor.GetStateCounts();
        SetTextIfChanged(_totalSpawnedLabel, _supervisor.TotalSpawnedCount.ToString());
        SetTextIfChanged(_runningCountLabel, running.ToString());
        SetTextIfChanged(_zombieCountLabel, zombie.ToString());
        SetTextIfChanged(_hungCountLabel, hung.ToString());

        // Storage stats walk the disk; refresh the readout on an interval instead of every frame.
        _storageRefreshTimer -= delta;
        if (_storageRefreshTimer <= 0)
        {
            _storageRefreshTimer = StorageRefreshInterval;
            _cachedStorageStats = _supervisor.Storage.GetStorageStats();
        }

        (int files, long bytes) = _cachedStorageStats;
        double kb = bytes / 1024.0;
        SetTextIfChanged(_storageStatsLabel, $"{files} files · {kb:F1} KB");

        CpuSchedulerSimulator sched = _supervisor.Scheduler;
        SetTextIfChanged(_schedulerMetricsLabel,
            $"Ctx/s: {sched.ContextSwitchesPerSec:F1} · Wait: {sched.AverageWaitSeconds:F1}s · TAT: {sched.AverageTurnaroundSeconds:F1}s");

        _emptyState.Visible = _supervisor.TotalSpawnedCount == 0;
    }

    private void AnimateIndicators()
    {
        float t = Time.GetTicksMsec() / 1000f;
        _liveDot.Modulate = new Color(1, 1, 1, 0.55f + 0.45f * (0.5f + 0.5f * Mathf.Sin(t * 3.2f)));

        (_, int zombie, int hung, _) = _supervisor.GetStateCounts();
        _zombieDot.Modulate = zombie > 0
            ? new Color(1, 1, 1, 0.45f + 0.55f * (0.5f + 0.5f * Mathf.Sin(t * 5.0f)))
            : new Color(1, 1, 1, 0.35f);
        _hungDot.Modulate = hung > 0
            ? new Color(1, 1, 1, 0.35f + 0.65f * Mathf.Abs(Mathf.Sin(t * 8.0f)))
            : new Color(1, 1, 1, 0.35f);
    }

    private void UpdateInspectorDrawer()
    {
        if (_graph.SelectedPid is not int pid)
        {
            SetInspectorShown(false);
            return;
        }

        ProcessRecord? record = _supervisor.GetRecord(pid);
        if (record == null)
        {
            SetInspectorShown(false);
            return;
        }

        SetInspectorShown(true);

        Color stateColor = ThemePalette.GetStateColor(record);
        SetTextIfChanged(_inspPidLabel, record.Pid.ToString());
        SetTextIfChanged(_inspModeLabel, record.Mode.ToDisplayName());
        SetTextIfChanged(_inspStateLabel, record.State.ToString().ToUpperInvariant());
        _inspStateLabel.AddThemeColorOverride("font_color", stateColor.Lightened(0.2f));

        if (_lastBadgeColor != stateColor)
        {
            _lastBadgeColor = stateColor;
            _inspStateBadgeStyle.BgColor = stateColor.WithAlpha(0.16f);
            _inspStateBadgeStyle.BorderColor = stateColor.WithAlpha(0.7f);
            _inspLifetimeFill.BgColor = stateColor;
            _inspPidLabel.AddThemeColorOverride("font_color", ThemePalette.TextPrimary);
        }

        double ratio = Math.Clamp(record.ElapsedSeconds / ProcessSupervisor.HungThresholdSeconds, 0.0, 1.0);
        _inspLifetimeBar.Value = ratio;
        SetTextIfChanged(_inspLifetimeCaption,
            $"{record.ElapsedSeconds:F2}s / {ProcessSupervisor.HungThresholdSeconds:F1}s hung threshold");

        SetTextIfChanged(_inspPriorityLabel, record.PriorityLabel);
        SetTextIfChanged(_inspAffinityLabel, record.IsCorePinned ? "Core 0 pinned" : "All cores");
        SetTextIfChanged(_inspThreadsHandlesLabel, $"{record.ThreadCount} / {record.HandleCount}");
        SetTextIfChanged(_inspCpuTimeLabel, $"{record.TotalCpuTime.TotalMilliseconds:F0} ms");
        SetTextIfChanged(_inspMemoryLabel, $"{record.WorkingSetMb:F2} MB");
        SetTextIfChanged(_inspElapsedLabel, $"{record.ElapsedSeconds * 1000.0:F0} ms ({record.ElapsedSeconds:F2}s)");
        SetTextIfChanged(_inspHasExitedLabel, record.HasExited ? "true" : "false");
        _inspHasExitedLabel.AddThemeColorOverride("font_color", record.HasExited ? ThemePalette.ZombieViolet.Lightened(0.3f) : ThemePalette.TextPrimary);

        if (record.ExitCode.HasValue)
        {
            int code = record.ExitCode.Value;
            SetTextIfChanged(_inspExitCodeLabel, code == 0 ? "0  (OK)" : $"{code}  (ERROR)");
            _inspExitCodeLabel.AddThemeColorOverride("font_color", code == 0 ? ThemePalette.ExitedEmerald : ThemePalette.ParentCrimson);
        }
        else
        {
            SetTextIfChanged(_inspExitCodeLabel, "N/A (unharvested)");
            _inspExitCodeLabel.AddThemeColorOverride("font_color", ThemePalette.TextMuted);
        }

        bool isLive = record.State is ProcessState.Running or ProcessState.Hung or ProcessState.Suspended;
        _schedulerSection.Visible = isLive;
        _priorityRow.Visible = isLive;
        _quotaRow.Visible = isLive;
        _pipeRow.Visible = isLive;
        _pinCoreBtn.Visible = isLive;
        _kernelOpsRow.Visible = true;
        SetTextIfChanged(_pinCoreBtn, record.IsCorePinned ? "Unpin Cores" : "Pin Core 0");
        _harvestButton.Visible = record.State == ProcessState.Zombie;
        _killTreeButton.Visible = isLive;

        if (_lastPriorityLabel != record.PriorityLabel)
        {
            _lastPriorityLabel = record.PriorityLabel;
            foreach ((string key, Button btn) in _priorityButtons)
            {
                ApplyButtonStyle(btn, ThemePalette.PriorityAccent, key == record.PriorityLabel ? ButtonVariant.Tinted : ButtonVariant.Ghost);
            }
        }

        UpdateInspectorDescendants(pid);

        if (_lastInspectedPid != pid || _lastStdoutCount != record.StdoutBuffer.Count)
        {
            _lastInspectedPid = pid;
            _lastStdoutCount = record.StdoutBuffer.Count;
            string prompt = $"[color={stateColor.ToHex()}]›[/color] ";
            var sb = new StringBuilder();
            foreach (string line in record.StdoutBuffer)
            {
                sb.Append(prompt).AppendLine(EscapeBbCode(line));
            }
            _inspStdoutLog.Text = sb.ToString();
            _inspStdoutCountLabel.Text = $"{record.StdoutBuffer.Count} lines";
        }
    }

    private void UpdateInspectorDescendants(int rootPid)
    {
        List<DescendantInfo> descendants = _supervisor.Tree.DescendantsOf(rootPid)
            .OrderBy(d => d.Depth)
            .ThenBy(d => d.Pid)
            .ToList();

        bool hasAny = descendants.Count > 0;
        _descendantsSection.Visible = hasAny;
        _descendantsList.Visible = hasAny;
        if (!hasAny)
        {
            _lastDescendantSignature = "";
            return;
        }

        string sig = string.Join("|", descendants.Select(d => $"{d.Pid}:{d.Alive}:{d.IsOrphan}:{d.Depth}"));
        if (sig == _lastDescendantSignature)
        {
            return;
        }
        _lastDescendantSignature = sig;

        foreach (Node child in _descendantsList.GetChildren())
        {
            child.QueueFree();
        }

        foreach (DescendantInfo d in descendants)
        {
            var row = new HBoxContainer();
            row.AddThemeConstantOverride("separation", 6);

            string gen = $"Gen {d.Depth + 1}";
            string status = d.IsOrphan ? "ORPHAN" : (d.Alive ? "ALIVE" : "EXITED");
            Color col = d.IsOrphan ? ThemePalette.PriorityAccent : (d.Alive ? ThemePalette.RunningStorage : ThemePalette.TextMuted);

            var lbl = new Label
            {
                Text = $"PID {d.Pid} · {gen} · {status} (ppid {d.ParentPid})",
                SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
                ClipText = true
            };
            lbl.AddThemeFontOverride("font", UiFonts.Mono);
            lbl.AddThemeFontSizeOverride("font_size", 11);
            lbl.AddThemeColorOverride("font_color", col);
            row.AddChild(lbl);

            if (d.Alive)
            {
                int targetPid = d.Pid;
                Button killBtn = CreateButton("Kill", ThemePalette.HungCrimson, ButtonVariant.Tinted);
                killBtn.TooltipText = $"SIGKILL descendant PID {targetPid}";
                killBtn.Pressed += () => _supervisor.KillDescendant(targetPid);
                row.AddChild(killBtn);
            }

            _descendantsList.AddChild(row);
        }
    }

    private void SetInspectorShown(bool shown)
    {
        if (shown == _inspectorShown)
        {
            return;
        }

        _inspectorShown = shown;
        _inspectorTween?.Kill();

        if (!shown)
        {
            _inspectorPanel.Visible = false;
            return;
        }

        const float slide = 28f;
        _inspectorPanel.Visible = true;
        _inspectorPanel.Modulate = new Color(1, 1, 1, 0);
        _inspectorPanel.OffsetLeft = -(InspectorWidth + Margin) + slide;
        _inspectorPanel.OffsetRight = -Margin + slide;

        _inspectorTween = CreateTween().SetParallel().SetTrans(Tween.TransitionType.Cubic).SetEase(Tween.EaseType.Out);
        _inspectorTween.TweenProperty(_inspectorPanel, "modulate:a", 1.0f, 0.22);
        _inspectorTween.TweenProperty(_inspectorPanel, "offset_left", -(InspectorWidth + Margin), 0.26);
        _inspectorTween.TweenProperty(_inspectorPanel, "offset_right", -Margin, 0.26);
    }

    private void OnSelectionChanged(int? pid)
    {
        _lastInspectedPid = null;
        _lastStdoutCount = -1;
        _lastBadgeColor = null;
        _lastPriorityLabel = null;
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
            "STORAGE" => "#38BDF8",
            "PRIORITY" => "#FBBF24",
            "ZOMBIE" => "#A855F7",
            "REAP" => "#10B981",
            "HUNG" => "#EF4444",
            "KILL" => "#F43F5E",
            "ERROR" => "#EF4444",
            _ => "#CBD5E1"
        };

        string tag = $" {category,-8}";
        string messageColor = category is "IPC" ? "#94A3B8" : category is "ERROR" ? "#FCA5A5" : "#E2E8F0";

        _kernelConsole.AppendText(
            $"[color=#475569]{timestamp}[/color]  " +
            $"[bgcolor={colorHex}26][color={colorHex}]{tag}[/color][/bgcolor]  " +
            $"[color={messageColor}]{EscapeBbCode(message)}[/color]\n");

        _consoleEventCount++;
        _consoleCountLabel.Text = _consoleEventCount == 1 ? "1 event" : $"{_consoleEventCount} events";
    }

    private static string EscapeBbCode(string text)
    {
        if (text.IndexOfAny(new[] { '[', ']' }) < 0)
        {
            return text;
        }

        var sb = new StringBuilder(text.Length + 16);
        foreach (char c in text)
        {
            sb.Append(c switch
            {
                '[' => "[lb]",
                ']' => "[rb]",
                _ => c.ToString()
            });
        }
        return sb.ToString();
    }

    private static void SetTextIfChanged(Label label, string text)
    {
        if (label.Text != text)
        {
            label.Text = text;
        }
    }

    private static void SetTextIfChanged(Button button, string text)
    {
        if (button.Text != text)
        {
            button.Text = text;
        }
    }

    // ══════════════════════════════════════════════════════════════════════════
    //  Component factory
    // ══════════════════════════════════════════════════════════════════════════

    private static StyleBoxFlat Box(Color bg, Color border, int borderWidth, int radius, int marginX, int marginY)
    {
        var style = new StyleBoxFlat
        {
            BgColor = bg,
            BorderColor = border,
            AntiAliasing = true,
            ContentMarginLeft = marginX,
            ContentMarginRight = marginX,
            ContentMarginTop = marginY,
            ContentMarginBottom = marginY
        };
        style.SetBorderWidthAll(borderWidth);
        style.SetCornerRadiusAll(radius);
        return style;
    }

    private static PanelContainer CreateGlassPanel(int marginX, int marginY)
    {
        StyleBoxFlat style = Box(ThemePalette.SurfacePanel, ThemePalette.BorderSoft, 1, 14, marginX, marginY);
        style.ShadowColor = ThemePalette.PanelShadow;
        style.ShadowSize = 22;
        style.ShadowOffset = new Vector2(0, 8);

        var panel = new PanelContainer { MouseFilter = Control.MouseFilterEnum.Stop };
        panel.AddThemeStyleboxOverride("panel", style);
        return panel;
    }

    private static Button CreateButton(string text, Color accent, ButtonVariant variant)
    {
        var btn = new Button { Text = text, MouseDefaultCursorShape = Control.CursorShape.PointingHand };
        ApplyButtonStyle(btn, accent, variant);
        return btn;
    }

    private static void ApplyButtonStyle(Button btn, Color accent, ButtonVariant variant)
    {
        StyleBoxFlat normal, hover, pressed;
        Color font, fontHover;

        switch (variant)
        {
            case ButtonVariant.Solid:
                normal = Box(accent.WithAlpha(0.82f), accent.Lightened(0.15f).WithAlpha(0.9f), 1, 8, 12, 6);
                normal.ShadowColor = accent.WithAlpha(0.28f);
                normal.ShadowSize = 10;
                hover = Box(accent.Lightened(0.1f), accent.Lightened(0.35f), 1, 8, 12, 6);
                hover.ShadowColor = accent.WithAlpha(0.45f);
                hover.ShadowSize = 14;
                pressed = Box(accent.Darkened(0.15f), accent, 1, 8, 12, 6);
                font = Colors.White;
                fontHover = Colors.White;
                break;
            case ButtonVariant.Tinted:
                normal = Box(accent.WithAlpha(0.12f), accent.WithAlpha(0.42f), 1, 8, 10, 5);
                hover = Box(accent.WithAlpha(0.22f), accent.WithAlpha(0.8f), 1, 8, 10, 5);
                pressed = Box(accent.WithAlpha(0.34f), accent, 1, 8, 10, 5);
                font = accent.Lightened(0.35f);
                fontHover = Colors.White;
                break;
            default:
                normal = Box(Colors.White.WithAlpha(0.025f), ThemePalette.BorderSoft, 1, 8, 10, 5);
                hover = Box(accent.WithAlpha(0.12f), accent.WithAlpha(0.55f), 1, 8, 10, 5);
                pressed = Box(accent.WithAlpha(0.24f), accent, 1, 8, 10, 5);
                font = ThemePalette.TextSecondary;
                fontHover = ThemePalette.TextPrimary;
                break;
        }

        btn.AddThemeStyleboxOverride("normal", normal);
        btn.AddThemeStyleboxOverride("hover", hover);
        btn.AddThemeStyleboxOverride("pressed", pressed);
        btn.AddThemeStyleboxOverride("hover_pressed", pressed);
        btn.AddThemeColorOverride("font_color", font);
        btn.AddThemeColorOverride("font_hover_color", fontHover);
        btn.AddThemeColorOverride("font_pressed_color", Colors.White);
        btn.AddThemeColorOverride("font_focus_color", font);
        btn.AddThemeColorOverride("font_hover_pressed_color", Colors.White);
    }

    /// <summary>A button with a colored stripe, a title and a monospace subtitle.</summary>
    private static Button CreateCardButton(string title, string subtitle, Color accent, string? trailing, float minHeight)
    {
        var btn = new Button
        {
            Text = "",
            CustomMinimumSize = new Vector2(0, minHeight),
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            MouseDefaultCursorShape = Control.CursorShape.PointingHand,
            TooltipText = $"{title} — {subtitle}"
        };

        StyleBoxFlat normal = Box(Colors.White.WithAlpha(0.022f), ThemePalette.BorderSoft, 1, 9, 0, 0);
        StyleBoxFlat hover = Box(accent.WithAlpha(0.11f), accent.WithAlpha(0.6f), 1, 9, 0, 0);
        hover.ShadowColor = accent.WithAlpha(0.18f);
        hover.ShadowSize = 10;
        StyleBoxFlat pressed = Box(accent.WithAlpha(0.24f), accent, 1, 9, 0, 0);
        btn.AddThemeStyleboxOverride("normal", normal);
        btn.AddThemeStyleboxOverride("hover", hover);
        btn.AddThemeStyleboxOverride("pressed", pressed);
        btn.AddThemeStyleboxOverride("hover_pressed", pressed);

        var margin = new MarginContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        margin.AddThemeConstantOverride("margin_left", 10);
        margin.AddThemeConstantOverride("margin_right", 10);
        margin.AddThemeConstantOverride("margin_top", 6);
        margin.AddThemeConstantOverride("margin_bottom", 6);
        btn.AddChild(margin);
        margin.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);

        var row = new HBoxContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        row.AddThemeConstantOverride("separation", 10);
        margin.AddChild(row);

        var stripe = new Panel
        {
            CustomMinimumSize = new Vector2(3, 0),
            MouseFilter = Control.MouseFilterEnum.Ignore
        };
        stripe.AddThemeStyleboxOverride("panel", Box(accent, Colors.Transparent, 0, 2, 0, 0));
        row.AddChild(stripe);

        var text = new VBoxContainer
        {
            MouseFilter = Control.MouseFilterEnum.Ignore,
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            Alignment = BoxContainer.AlignmentMode.Center
        };
        text.AddThemeConstantOverride("separation", 0);
        row.AddChild(text);

        var titleLabel = new Label { Text = title, MouseFilter = Control.MouseFilterEnum.Ignore, ClipText = true };
        titleLabel.AddThemeFontOverride("font", UiFonts.SansSemibold);
        titleLabel.AddThemeFontSizeOverride("font_size", 13);
        text.AddChild(titleLabel);

        var subLabel = new Label { Text = subtitle, MouseFilter = Control.MouseFilterEnum.Ignore, ClipText = true };
        subLabel.AddThemeFontOverride("font", UiFonts.Mono);
        subLabel.AddThemeFontSizeOverride("font_size", 10);
        subLabel.AddThemeColorOverride("font_color", ThemePalette.TextMuted);
        text.AddChild(subLabel);

        if (trailing != null)
        {
            var trail = new Label
            {
                Text = trailing,
                MouseFilter = Control.MouseFilterEnum.Ignore,
                VerticalAlignment = VerticalAlignment.Center
            };
            trail.AddThemeFontOverride("font", UiFonts.MonoBold);
            trail.AddThemeFontSizeOverride("font_size", 13);
            trail.AddThemeColorOverride("font_color", accent.Lightened(0.2f));
            row.AddChild(trail);
        }

        return btn;
    }

    private static void AddSpawnCard(VBoxContainer parent, string title, string subtitle, Color accent, Action onClick)
    {
        Button btn = CreateCardButton(title, subtitle, accent, "+", 40);
        btn.Pressed += onClick;
        parent.AddChild(btn);
    }

    private static void AddWaveCard(GridContainer parent, string title, string subtitle, int count, Color accent, Action onClick)
    {
        Button btn = CreateCardButton(title, $"{subtitle}  ·  ×{count}", accent, null, 42);
        btn.Pressed += onClick;
        parent.AddChild(btn);
    }

    private static void AddOpButton(GridContainer parent, string title, string subtitle, Color accent, Action onClick)
    {
        Button btn = CreateCardButton(title, subtitle, accent, null, 40);
        btn.Pressed += onClick;
        parent.AddChild(btn);
    }

    private static (PanelContainer Chip, Label Value, Control Dot) CreateStatChip(string caption, Color accent, float minWidth = 0)
    {
        var chip = new PanelContainer { CustomMinimumSize = new Vector2(minWidth, 0) };
        chip.AddThemeStyleboxOverride("panel", Box(accent.WithAlpha(0.06f), accent.WithAlpha(0.16f), 1, 9, 10, 4));

        var vbox = new VBoxContainer { Alignment = BoxContainer.AlignmentMode.Center };
        vbox.AddThemeConstantOverride("separation", -1);
        chip.AddChild(vbox);

        var captionRow = new HBoxContainer();
        captionRow.AddThemeConstantOverride("separation", 5);
        vbox.AddChild(captionRow);

        Control dot = CreateDot(accent, 6);
        captionRow.AddChild(Centered(dot));
        Label captionLabel = CreateCaption(caption);
        captionRow.AddChild(captionLabel);

        var value = new Label { Text = "0" };
        value.AddThemeFontOverride("font", UiFonts.MonoBold);
        value.AddThemeFontSizeOverride("font_size", 15);
        value.AddThemeColorOverride("font_color", accent == ThemePalette.TextSecondary ? ThemePalette.TextPrimary : accent.Lightened(0.15f));
        vbox.AddChild(value);

        return (chip, value, dot);
    }

    private static PanelContainer CreatePill(string text, Color accent, bool withDot)
    {
        var pill = new PanelContainer();
        pill.AddThemeStyleboxOverride("panel", Box(accent.WithAlpha(0.1f), accent.WithAlpha(0.4f), 1, 12, 10, 3));

        var row = new HBoxContainer();
        row.AddThemeConstantOverride("separation", 6);
        pill.AddChild(row);

        if (withDot)
        {
            row.AddChild(Centered(CreateDot(accent, 6)));
        }

        var label = new Label { Text = text };
        label.AddThemeFontOverride("font", UiFonts.Caption);
        label.AddThemeFontSizeOverride("font_size", 10);
        label.AddThemeColorOverride("font_color", accent.Lightened(0.2f));
        row.AddChild(label);
        return pill;
    }

    private static Control CreateDot(Color color, int size)
    {
        var dot = new Panel
        {
            CustomMinimumSize = new Vector2(size, size),
            MouseFilter = Control.MouseFilterEnum.Ignore
        };
        StyleBoxFlat style = Box(color, Colors.Transparent, 0, size, 0, 0);
        style.ShadowColor = color.WithAlpha(0.6f);
        style.ShadowSize = size / 2 + 2;
        dot.AddThemeStyleboxOverride("panel", style);
        return dot;
    }

    private static Control Centered(Control child)
    {
        var center = new CenterContainer { MouseFilter = Control.MouseFilterEnum.Pass };
        center.AddChild(child);
        return center;
    }

    private static Control CreateVDivider()
    {
        var line = new ColorRect
        {
            Color = ThemePalette.BorderSoft,
            CustomMinimumSize = new Vector2(1, 30),
            MouseFilter = Control.MouseFilterEnum.Ignore
        };
        return Centered(line);
    }

    private static Label CreateCaption(string text)
    {
        var lbl = new Label { Text = text, VerticalAlignment = VerticalAlignment.Center };
        lbl.AddThemeFontOverride("font", UiFonts.Caption);
        lbl.AddThemeFontSizeOverride("font_size", 9);
        lbl.AddThemeColorOverride("font_color", ThemePalette.TextMuted);
        return lbl;
    }

    private static Control CreateSectionHeader(string text, Color accent, string? trailing)
    {
        var row = new HBoxContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        row.AddThemeConstantOverride("separation", 8);

        var bar = new Panel { CustomMinimumSize = new Vector2(3, 12), MouseFilter = Control.MouseFilterEnum.Ignore };
        bar.AddThemeStyleboxOverride("panel", Box(accent, Colors.Transparent, 0, 2, 0, 0));
        row.AddChild(Centered(bar));

        var lbl = new Label { Text = text, VerticalAlignment = VerticalAlignment.Center };
        lbl.AddThemeFontOverride("font", UiFonts.Caption);
        lbl.AddThemeFontSizeOverride("font_size", 10);
        lbl.AddThemeColorOverride("font_color", ThemePalette.TextSecondary);
        row.AddChild(lbl);

        if (trailing != null)
        {
            var trail = new Label { Text = trailing, VerticalAlignment = VerticalAlignment.Center };
            trail.AddThemeFontOverride("font", UiFonts.Mono);
            trail.AddThemeFontSizeOverride("font_size", 10);
            trail.AddThemeColorOverride("font_color", ThemePalette.TextFaint);
            row.AddChild(trail);
        }

        return row;
    }

    private static Control CreateKeyHint(string key, string action)
    {
        var row = new HBoxContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        row.AddThemeConstantOverride("separation", 5);

        var cap = new PanelContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        StyleBoxFlat capStyle = Box(ThemePalette.SurfaceRaised, ThemePalette.BorderStrong, 1, 4, 5, 0);
        capStyle.BorderWidthBottom = 2;
        cap.AddThemeStyleboxOverride("panel", capStyle);
        var keyLabel = new Label { Text = key };
        keyLabel.AddThemeFontOverride("font", UiFonts.MonoBold);
        keyLabel.AddThemeFontSizeOverride("font_size", 9);
        keyLabel.AddThemeColorOverride("font_color", ThemePalette.TextSecondary);
        cap.AddChild(keyLabel);
        row.AddChild(Centered(cap));

        var actionLabel = new Label { Text = action, VerticalAlignment = VerticalAlignment.Center };
        actionLabel.AddThemeFontSizeOverride("font_size", 11);
        actionLabel.AddThemeColorOverride("font_color", ThemePalette.TextMuted);
        row.AddChild(actionLabel);
        return row;
    }

    private static Label CreateKeyValueRow(GridContainer grid, string key)
    {
        var keyLabel = new Label { Text = key };
        keyLabel.AddThemeFontSizeOverride("font_size", 12);
        keyLabel.AddThemeColorOverride("font_color", ThemePalette.TextMuted);
        grid.AddChild(keyLabel);

        var valueLabel = new Label
        {
            Text = "-",
            HorizontalAlignment = HorizontalAlignment.Right,
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill
        };
        valueLabel.AddThemeFontOverride("font", UiFonts.Mono);
        valueLabel.AddThemeFontSizeOverride("font_size", 12);
        grid.AddChild(valueLabel);
        return valueLabel;
    }
}
