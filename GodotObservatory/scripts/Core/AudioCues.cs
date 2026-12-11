using Godot;

namespace ZombieHunterObservatory.Core;

/// <summary>
/// Procedurally synthesized UI sound cues (no audio assets): spawn, zombie, hung alarm, reap, kill,
/// suspend, deadlock and orphan. Rate-limited so stress tests stay pleasant.
/// </summary>
public partial class AudioCues : Node
{
    private const int MixRate = 22050;
    private const int PoolSize = 10;

    private readonly Dictionary<string, AudioStreamWav> _cues = new();
    private readonly Dictionary<string, ulong> _lastPlayedMs = new();
    private readonly List<AudioStreamPlayer> _pool = new();
    private ProcessSupervisor _supervisor = null!;
    private int _next;

    public bool Enabled { get; set; } = true;

    public void Initialize(ProcessSupervisor supervisor)
    {
        _supervisor = supervisor;

        for (int i = 0; i < PoolSize; i++)
        {
            var player = new AudioStreamPlayer { VolumeDb = -14f };
            AddChild(player);
            _pool.Add(player);
        }

        _cues["spawn"] = Synth(new[] { (620f, 940f, 0.07f, 0) }, 0.35f);
        _cues["zombie"] = Synth(new[] { (300f, 190f, 0.28f, 1) }, 0.40f, tremolo: 18f);
        _cues["hung"] = Synth(new[] { (880f, 880f, 0.11f, 2), (0f, 0f, 0.04f, 0), (660f, 660f, 0.11f, 2), (0f, 0f, 0.04f, 0), (880f, 880f, 0.11f, 2) }, 0.28f);
        _cues["reap"] = Synth(new[] { (1046f, 1046f, 0.09f, 0), (1318f, 1318f, 0.18f, 0) }, 0.35f);
        _cues["kill"] = Synth(new[] { (180f, 60f, 0.22f, 3) }, 0.55f);
        _cues["suspend"] = Synth(new[] { (1400f, 500f, 0.18f, 0) }, 0.30f);
        _cues["resume"] = Synth(new[] { (500f, 1400f, 0.16f, 0) }, 0.30f);
        _cues["deadlock"] = Synth(new[] { (233f, 233f, 0.45f, 2) }, 0.30f, detune: 247f);
        _cues["orphan"] = Synth(new[] { (740f, 520f, 0.14f, 1), (0f, 0f, 0.05f, 0), (520f, 520f, 0.18f, 1) }, 0.30f);

        supervisor.ChildSpawned += _ => Play("spawn", 70);
        supervisor.ChildStateChanged += OnStateChanged;
        supervisor.DeadlockDetected += _ => Play("deadlock", 500);
        supervisor.Tree.DescendantOrphaned += _ => Play("orphan", 300);
    }

    private void OnStateChanged(ProcessRecord record, ProcessState prev)
    {
        if (prev == ProcessState.Suspended && record.State is ProcessState.Running or ProcessState.Hung)
        {
            Play("resume", 100);
            return;
        }

        switch (record.State)
        {
            case ProcessState.Zombie:
                Play("zombie", 120);
                break;
            case ProcessState.Hung:
                Play("hung", 400);
                break;
            case ProcessState.Exited:
                Play("reap", 90);
                break;
            case ProcessState.Terminated:
                Play("kill", 120);
                break;
            case ProcessState.Suspended:
                Play("suspend", 100);
                break;
        }
    }

    public void Play(string cue, int minIntervalMs)
    {
        if (!Enabled || !_cues.TryGetValue(cue, out AudioStreamWav? stream))
        {
            return;
        }

        ulong now = Time.GetTicksMsec();
        if (_lastPlayedMs.TryGetValue(cue, out ulong last) && now - last < (ulong)minIntervalMs)
        {
            return;
        }
        _lastPlayedMs[cue] = now;

        AudioStreamPlayer player = _pool[_next];
        _next = (_next + 1) % _pool.Count;
        player.Stream = stream;
        player.Play();
    }

    /// <summary>
    /// Segments: (startHz, endHz, seconds, wave) with wave 0=sine, 1=triangle, 2=soft square, 3=noise+sine thump.
    /// </summary>
    private static AudioStreamWav Synth((float From, float To, float Seconds, int Wave)[] segments, float gain,
        float tremolo = 0f, float detune = 0f)
    {
        int total = segments.Sum(s => (int)(s.Seconds * MixRate));
        byte[] data = new byte[total * 2];
        var rng = new Random(7);
        int offset = 0;
        double phase = 0, phase2 = 0;

        foreach ((float from, float to, float seconds, int wave) in segments)
        {
            int n = (int)(seconds * MixRate);
            for (int i = 0; i < n; i++)
            {
                float t = (float)i / Math.Max(1, n - 1);
                float freq = Mathf.Lerp(from, to, t);
                double sample = 0;
                if (freq > 0)
                {
                    phase += freq / MixRate;
                    double x = phase % 1.0;
                    sample = wave switch
                    {
                        1 => 4.0 * Math.Abs(x - 0.5) - 1.0,
                        2 => Math.Tanh(Math.Sin(Math.Tau * x) * 3.0) * 0.6,
                        3 => Math.Sin(Math.Tau * x) * 0.7 + (rng.NextDouble() * 2 - 1) * 0.5 * (1 - t),
                        _ => Math.Sin(Math.Tau * x)
                    };
                    if (detune > 0)
                    {
                        phase2 += detune / MixRate;
                        sample = (sample + Math.Tanh(Math.Sin(Math.Tau * (phase2 % 1.0)) * 3.0) * 0.6) * 0.6;
                    }
                }

                // Attack/decay envelope per segment.
                float attack = Math.Min(1f, t * 25f);
                float decay = MathF.Pow(1f - t, 1.6f);
                float env = attack * (0.35f + 0.65f * decay);
                if (tremolo > 0)
                {
                    env *= 0.6f + 0.4f * MathF.Sin(MathF.Tau * tremolo * i / MixRate);
                }

                short pcm = (short)Math.Clamp(sample * env * gain * short.MaxValue, short.MinValue, short.MaxValue);
                data[(offset + i) * 2] = (byte)(pcm & 0xFF);
                data[(offset + i) * 2 + 1] = (byte)((pcm >> 8) & 0xFF);
            }
            offset += n;
        }

        return new AudioStreamWav
        {
            Format = AudioStreamWav.FormatEnum.Format16Bits,
            MixRate = MixRate,
            Stereo = false,
            Data = data
        };
    }
}
