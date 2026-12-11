using Godot;
using ZombieHunterObservatory.Core;

namespace ZombieHunterObservatory.UI;

public static class ThemePalette
{
    public static readonly Color VoidBackground = Color.FromHtml("#090B10");
    public static readonly Color GridLine = Color.FromHtml("#161B26");
    public static readonly Color GlassPanel = new(0.051f, 0.063f, 0.090f, 0.88f); // #0D1017 @ 88%
    public static readonly Color GlassPanelSolid = Color.FromHtml("#0D1017");
    public static readonly Color HairlineBorder = Color.FromHtml("#232A3B");
    public static readonly Color ParentCore = Color.FromHtml("#1E293B");
    public static readonly Color ParentCrimson = Color.FromHtml("#E11D48");

    public static readonly Color RunningNormal = Color.FromHtml("#06B6D4");
    public static readonly Color RunningSlow = Color.FromHtml("#F59E0B");
    public static readonly Color ZombieViolet = Color.FromHtml("#9333EA");
    public static readonly Color HungCrimson = Color.FromHtml("#DC2626");
    public static readonly Color ExitedEmerald = Color.FromHtml("#10B981");
    public static readonly Color TerminatedMuted = Color.FromHtml("#64748B");

    public static readonly Color TextPrimary = Color.FromHtml("#E2E8F0");
    public static readonly Color TextSecondary = Color.FromHtml("#94A3B8");
    public static readonly Color TextMuted = Color.FromHtml("#64748B");

    public static Color GetStateColor(ProcessRecord record) => record.State switch
    {
        ProcessState.Running => record.Mode == WorkerMode.Slow ? RunningSlow : RunningNormal,
        ProcessState.Zombie => ZombieViolet,
        ProcessState.Hung => HungCrimson,
        ProcessState.Exited => record.ExitCode == 0 ? ExitedEmerald : ParentCrimson,
        ProcessState.Terminated => TerminatedMuted,
        _ => RunningNormal
    };
}
