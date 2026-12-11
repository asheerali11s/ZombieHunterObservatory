using Godot;
using ZombieHunterObservatory.Core;

namespace ZombieHunterObservatory.UI;

/// <summary>Real-time scrolling multi-series OS telemetry graph rendered via Godot _Draw().</summary>
public partial class LiveTelemetryGraph : Control
{
    public enum GraphMode
    {
        ProcessStates,
        CpuAndMemory
    }

    private const int MaxSamples = 120;
    private const double SampleIntervalSeconds = 0.4;

    private readonly List<float> _runningHistory = new(MaxSamples);
    private readonly List<float> _zombieHistory = new(MaxSamples);
    private readonly List<float> _hungHistory = new(MaxSamples);
    private readonly List<float> _descendantHistory = new(MaxSamples);
    private readonly List<float> _cpuHistory = new(MaxSamples);
    private readonly List<float> _memHistory = new(MaxSamples);

    private ProcessSupervisor? _supervisor;
    private double _sampleTimer;

    public GraphMode Mode { get; set; } = GraphMode.ProcessStates;

    public void Bind(ProcessSupervisor supervisor)
    {
        _supervisor = supervisor;
    }

    public override void _Process(double delta)
    {
        if (_supervisor == null)
        {
            return;
        }

        _sampleTimer += delta;
        if (_sampleTimer < SampleIntervalSeconds)
        {
            return;
        }

        _sampleTimer = 0.0;
        CaptureSample();
        QueueRedraw();
    }

    private void CaptureSample()
    {
        if (_supervisor == null)
        {
            return;
        }

        (int running, int zombie, int hung, _) = _supervisor.GetStateCounts();
        int aliveDescendants = _supervisor.Tree.Descendants.Count(d => d.Alive);

        double totalCpu = 0.0;
        double totalMemMb = 0.0;
        foreach (ProcessRecord r in _supervisor.GetAllRecords())
        {
            if (r.IsLive)
            {
                totalCpu += r.CpuPercent;
                totalMemMb += r.WorkingSetMb;
            }
        }

        Push(_runningHistory, running);
        Push(_zombieHistory, zombie);
        Push(_hungHistory, hung);
        Push(_descendantHistory, aliveDescendants);
        Push(_cpuHistory, (float)totalCpu);
        Push(_memHistory, (float)totalMemMb);
    }

    public override void _Draw()
    {
        Vector2 size = Size;
        if (size.X < 40 || size.Y < 30)
        {
            return;
        }

        float padLeft = 34f;
        float padRight = 10f;
        float padTop = 22f;
        float padBottom = 16f;
        var plotRect = new Rect2(padLeft, padTop, size.X - padLeft - padRight, size.Y - padTop - padBottom);

        // Background + gridlines
        DrawRect(plotRect, new Color(0.025f, 0.032f, 0.050f, 0.85f));
        Color gridColor = new(0.14f, 0.19f, 0.28f, 0.65f);
        for (int i = 0; i <= 4; i++)
        {
            float y = plotRect.Position.Y + plotRect.Size.Y * (i / 4f);
            DrawLine(new Vector2(plotRect.Position.X, y), new Vector2(plotRect.End.X, y), gridColor, 1f);
        }

        if (Mode == GraphMode.ProcessStates)
        {
            float maxVal = Math.Max(4f, MaxOf(_runningHistory, _zombieHistory, _hungHistory, _descendantHistory));
            DrawAxisLabels(plotRect, maxVal, "");
            DrawSeries(plotRect, _runningHistory, maxVal, ThemePalette.RunningNormal);
            DrawSeries(plotRect, _zombieHistory, maxVal, ThemePalette.ZombieViolet);
            DrawSeries(plotRect, _hungHistory, maxVal, ThemePalette.HungCrimson);
            DrawSeries(plotRect, _descendantHistory, maxVal, ThemePalette.PriorityAccent);
            DrawLegend(
                ("Run", Latest(_runningHistory), ThemePalette.RunningNormal),
                ("Zombie", Latest(_zombieHistory), ThemePalette.ZombieViolet),
                ("Hung", Latest(_hungHistory), ThemePalette.HungCrimson),
                ("Grandchild", Latest(_descendantHistory), ThemePalette.PriorityAccent)
            );
        }
        else
        {
            float maxCpu = Math.Max(25f, MaxOf(_cpuHistory));
            float maxMem = Math.Max(32f, MaxOf(_memHistory));
            DrawAxisLabels(plotRect, maxCpu, "%");
            DrawSeries(plotRect, _cpuHistory, maxCpu, ThemePalette.RunningStorage);
            DrawSeries(plotRect, _memHistory, maxMem, ThemePalette.RunningBurst);
            DrawLegend(
                ("CPU%", Latest(_cpuHistory), ThemePalette.RunningStorage),
                ("RAM MB", Latest(_memHistory), ThemePalette.RunningBurst)
            );
        }
    }

    private void DrawSeries(Rect2 rect, List<float> data, float maxVal, Color color)
    {
        if (data.Count < 2)
        {
            return;
        }

        var points = new Vector2[data.Count];
        float stepX = rect.Size.X / Math.Max(1, MaxSamples - 1);
        float startX = rect.End.X - (data.Count - 1) * stepX;

        for (int i = 0; i < data.Count; i++)
        {
            float norm = Math.Clamp(data[i] / maxVal, 0f, 1f);
            float x = startX + i * stepX;
            float y = rect.End.Y - norm * (rect.Size.Y - 4f) - 2f;
            points[i] = new Vector2(x, y);
        }

        DrawPolyline(points, color, 2.0f, antialiased: true);
        DrawCircle(points[^1], 3.2f, color);
    }

    private void DrawAxisLabels(Rect2 rect, float maxVal, string suffix)
    {
        Font font = UiFonts.Mono;
        DrawString(font, new Vector2(4, rect.Position.Y + 9), $"{maxVal:F0}{suffix}", HorizontalAlignment.Left, -1, 10, ThemePalette.TextMuted);
        DrawString(font, new Vector2(4, rect.End.Y), $"0{suffix}", HorizontalAlignment.Left, -1, 10, ThemePalette.TextMuted);
    }

    private void DrawLegend(params (string Label, float Value, Color Color)[] items)
    {
        Font font = UiFonts.Mono;
        float x = 36f;
        foreach ((string label, float value, Color color) in items)
        {
            DrawCircle(new Vector2(x, 10f), 3.5f, color);
            string text = $"{label}:{value:F0}";
            DrawString(font, new Vector2(x + 7f, 14f), text, HorizontalAlignment.Left, -1, 10, ThemePalette.TextSecondary);
            x += text.Length * 6.5f + 22f;
        }
    }

    private static void Push(List<float> list, float val)
    {
        list.Add(val);
        if (list.Count > MaxSamples)
        {
            list.RemoveAt(0);
        }
    }

    private static float Latest(List<float> list) => list.Count > 0 ? list[^1] : 0f;

    private static float MaxOf(params List<float>[] lists)
    {
        float max = 0f;
        foreach (List<float> l in lists)
        {
            foreach (float v in l)
            {
                if (v > max)
                {
                    max = v;
                }
            }
        }
        return max;
    }
}
