using Godot;
using ZombieHunterObservatory.Core;

namespace ZombieHunterObservatory.UI;

public static class ThemePalette
{
    public static readonly Color VoidBackground = Color.FromHtml("#07090E");
    public static readonly Color GridLine = Color.FromHtml("#141A26");
    public static readonly Color OrbitRingActive = new(0.024f, 0.714f, 0.831f, 0.28f);
    public static readonly Color OrbitRingArchive = new(0.392f, 0.455f, 0.545f, 0.18f);

    public static readonly Color GlassPanel = new(0.043f, 0.055f, 0.078f, 0.90f); // #0B0E14 @ 90%
    public static readonly Color GlassPanelHeader = new(0.075f, 0.098f, 0.145f, 0.95f);
    public static readonly Color HairlineBorder = Color.FromHtml("#253047");
    public static readonly Color ParentCore = Color.FromHtml("#1E293B");
    public static readonly Color ParentCrimson = Color.FromHtml("#E11D48");

    public static readonly Color RunningNormal = Color.FromHtml("#06B6D4");
    public static readonly Color RunningSlow = Color.FromHtml("#F59E0B");
    public static readonly Color RunningStorage = Color.FromHtml("#38BDF8");
    public static readonly Color RunningBurst = Color.FromHtml("#818CF8");
    public static readonly Color ZombieViolet = Color.FromHtml("#9333EA");
    public static readonly Color HungCrimson = Color.FromHtml("#DC2626");
    public static readonly Color ExitedEmerald = Color.FromHtml("#10B981");
    public static readonly Color TerminatedMuted = Color.FromHtml("#64748B");

    public static readonly Color SuspendedIce = Color.FromHtml("#93C5FD");
    public static readonly Color OrphanAmber = Color.FromHtml("#FB923C");
    public static readonly Color RunningLeak = Color.FromHtml("#F472B6");
    public static readonly Color RunningSpin = Color.FromHtml("#FB7185");
    public static readonly Color RunningLocker = Color.FromHtml("#F97316");
    public static readonly Color RunningProducer = Color.FromHtml("#34D399");
    public static readonly Color RunningConsumer = Color.FromHtml("#2DD4BF");
    public static readonly Color RunningOrphanMaker = Color.FromHtml("#FBBF24");
    public static readonly Color DeadlockRed = Color.FromHtml("#FF3B5C");
    public static readonly Color DescendantGlow = Color.FromHtml("#A5F3FC");
    public static readonly Color LabMagenta = Color.FromHtml("#E879F9");

    public static readonly Color StorageAccent = Color.FromHtml("#38BDF8");
    public static readonly Color PriorityAccent = Color.FromHtml("#FBBF24");

    public static readonly Color TextPrimary = Color.FromHtml("#F1F5F9");
    public static readonly Color TextSecondary = Color.FromHtml("#94A3B8");
    public static readonly Color TextMuted = Color.FromHtml("#64748B");
    public static readonly Color TextFaint = Color.FromHtml("#475569");

    // Layered surfaces for the redesigned HUD
    public static readonly Color SurfacePanel = new(0.035f, 0.047f, 0.070f, 0.86f);
    public static readonly Color SurfaceInset = new(0.012f, 0.016f, 0.027f, 0.78f);
    public static readonly Color SurfaceRaised = new(0.078f, 0.098f, 0.141f, 0.92f);
    public static readonly Color BorderSoft = new(0.149f, 0.192f, 0.275f, 0.55f);
    public static readonly Color BorderStrong = new(0.212f, 0.267f, 0.373f, 0.85f);
    public static readonly Color PanelShadow = new(0f, 0f, 0f, 0.45f);

    public static Color WithAlpha(this Color c, float a) => new(c.R, c.G, c.B, a);

    public static string ToHex(this Color c) => "#" + c.ToHtml(false);

    public static Color GetStateColor(ProcessRecord record) => GetStateColor(record, record.State);

    public static Color GetModeColor(WorkerMode mode) => mode switch
    {
        WorkerMode.Slow => RunningSlow,
        WorkerMode.IoStorage => RunningStorage,
        WorkerMode.Burst => RunningBurst,
        WorkerMode.Leak => RunningLeak,
        WorkerMode.Spin => RunningSpin,
        WorkerMode.Deadlock => RunningLocker,
        WorkerMode.Producer => RunningProducer,
        WorkerMode.Consumer => RunningConsumer,
        WorkerMode.OrphanParent => RunningOrphanMaker,
        WorkerMode.Hang => HungCrimson,
        WorkerMode.Error => ParentCrimson,
        WorkerMode.GrandchildTree => RunningBurst,
        _ => RunningNormal
    };

    public static Color GetStateColor(ProcessRecord record, ProcessState state) => state switch
    {
        ProcessState.Running => record.Mode switch
        {
            WorkerMode.Hang => RunningNormal,
            _ => GetModeColor(record.Mode)
        },
        ProcessState.Zombie => record.Mode == WorkerMode.Error ? DeadlockRed : ZombieViolet,
        ProcessState.Hung => HungCrimson,
        ProcessState.Suspended => SuspendedIce,
        ProcessState.Exited => record.ExitCode == 0 ? ExitedEmerald : ParentCrimson,
        ProcessState.Terminated => TerminatedMuted,
        _ => RunningNormal
    };
}
