using System;
using System.Collections.Concurrent;
using CloudPiano.Models;

namespace CloudPiano.Audio;

/// <summary>
/// Ultra-hızlı, kilitsiz (lock-free) kuyruklu ve 4096-nokta interpolasyonlu wavetable tabanlı
/// çok sesli (72 polifoni) piyano sentez motoru.
/// UI/MIDI iş parçacığı asla ses iş parçacığını beklemez; hızlı pasajlarda sıfır takılma sağlar.
/// </summary>
public sealed class PianoSynthEngine
{
    private const int MaxVoices = 72;
    private const int PartialCount = 9;

    // 4096-nokta yüksek hassasiyetli sinüs tablosu (MathF.Sin'den ~7x daha hızlı, <-110 dB gürültü tabanı)
    private const int TableSize = 4096;
    private const int TableMask = TableSize - 1;
    private static readonly float[] SinTable = BuildSinTable();

    private enum CmdType : byte
    {
        NoteOn,
        NoteOff,
        Sustain,
        Soft,
        Sostenuto,
        AllNotesOff,
        Preset,
        Tuning
    }

    private readonly struct SynthCommand
    {
        public readonly CmdType Type;
        public readonly int Arg1;
        public readonly int Arg2;
        public readonly double DoubleArg;

        public SynthCommand(CmdType type, int arg1 = 0, int arg2 = 0, double doubleArg = 0)
        {
            Type = type;
            Arg1 = arg1;
            Arg2 = arg2;
            DoubleArg = doubleArg;
        }
    }

    private readonly ConcurrentQueue<SynthCommand> _commands = new();
    private readonly int _sampleRate;
    private readonly float _tablePerHz;
    private readonly Voice[] _voices = new Voice[MaxVoices];

    private BuiltInVoicePreset _preset = BuiltInVoicePreset.ConcertGrand;
    private double _tuningA4 = 440.0;
    private bool _sustainDown;
    private bool _softPedalDown;
    private bool _sostenutoDown;
    private long _ageCounter;
    private volatile int _activeVoiceCount;

    // Örnek-hassasiyetli dahili metronom
    private volatile bool _metronomeEnabled;
    private volatile float _metronomeBpm = 100f;
    private volatile int _beatsPerMeasure = 4;
    private volatile float _metronomeVolume = 0.45f;
    private double _metroSampleCounter;
    private int _currentBeatIndex;
    private float _clickPhase;
    private float _clickEnv;
    private float _clickInc;
    public event Action<int>? BeatTicked;

    private uint _rng = 0x12345678u;

    public int ActiveVoiceCount => _activeVoiceCount;

    private sealed class Voice
    {
        public bool Active;
        public bool KeyHeld;
        public bool Sustained;
        public bool SostenutoHeld;
        public int MidiNote;
        public long Age;

        public float GainL;
        public float GainR;

        public float AttackEnv;
        public float AttackStep;
        public float PromptEnv;
        public float PromptDecay;
        public float SustainEnv;
        public float SustainDecay;
        public float ReleaseEnv;
        public float ReleaseDecay;
        public bool InRelease;

        public float HammerEnv;
        public float HammerDecay;
        public float HammerFilterState;
        public float HammerFilterCoeff;
        public float HammerGain;

        public int ActivePartials;
        // Fazlar [0..TableSize) biriminde tutulur
        public readonly float[] Phase = new float[PartialCount];
        public readonly float[] PhaseInc = new float[PartialCount];
        public readonly float[] Amp = new float[PartialCount];
        public readonly float[] DecayMul = new float[PartialCount];

        public float UnisonPhase1;
        public float UnisonInc1;
        public float UnisonPhase2;
        public float UnisonInc2;
        public float UnisonMix;

        public float TremoloPhase;
        public float TremoloInc;
        public float TremoloDepth;
    }

    private static float[] BuildSinTable()
    {
        var tbl = new float[TableSize + 1];
        double scale = (2.0 * Math.PI) / TableSize;
        for (int i = 0; i <= TableSize; i++)
            tbl[i] = (float)Math.Sin(i * scale);
        return tbl;
    }

    private static float FastSin(float tablePhase)
    {
        int idx = (int)tablePhase;
        float frac = tablePhase - idx;
        idx &= TableMask;
        float s0 = SinTable[idx];
        return s0 + (SinTable[idx + 1] - s0) * frac;
    }

    public PianoSynthEngine(int sampleRate)
    {
        _sampleRate = sampleRate;
        _tablePerHz = TableSize / (float)sampleRate;
        for (int i = 0; i < MaxVoices; i++)
            _voices[i] = new Voice();
    }

    // ---- Tamamen kilitsiz (nanosaniye seviyesinde) dış API ----
    public void SetPreset(BuiltInVoicePreset preset) => _commands.Enqueue(new SynthCommand(CmdType.Preset, (int)preset));
    public void SetTuningA4(double a4Hz) => _commands.Enqueue(new SynthCommand(CmdType.Tuning, doubleArg: Math.Clamp(a4Hz, 415.0, 466.0)));
    public void SetSustainPedal(bool down) => _commands.Enqueue(new SynthCommand(CmdType.Sustain, down ? 1 : 0));
    public void SetSoftPedal(bool down) => _commands.Enqueue(new SynthCommand(CmdType.Soft, down ? 1 : 0));
    public void SetSostenutoPedal(bool down) => _commands.Enqueue(new SynthCommand(CmdType.Sostenuto, down ? 1 : 0));
    public void AllNotesOff() => _commands.Enqueue(new SynthCommand(CmdType.AllNotesOff));

    public void NoteOn(int midiNote, int velocity)
    {
        if (velocity <= 0)
            _commands.Enqueue(new SynthCommand(CmdType.NoteOff, midiNote));
        else
            _commands.Enqueue(new SynthCommand(CmdType.NoteOn, midiNote, Math.Clamp(velocity, 1, 127)));
    }

    public void NoteOff(int midiNote) => _commands.Enqueue(new SynthCommand(CmdType.NoteOff, midiNote));

    public void SetMetronome(bool enabled, float bpm, int beatsPerMeasure, float volume = 0.45f)
    {
        _metronomeEnabled = enabled;
        _metronomeBpm = Math.Clamp(bpm, 35f, 240f);
        _beatsPerMeasure = Math.Clamp(beatsPerMeasure, 2, 12);
        _metronomeVolume = Math.Clamp(volume, 0f, 1f);
        if (!enabled)
        {
            _metroSampleCounter = 0;
            _currentBeatIndex = 0;
        }
    }

    // ---- Yalnızca ses iş parçacığında çalışan komut işleyici ----
    private void DrainCommands()
    {
        while (_commands.TryDequeue(out var cmd))
        {
            switch (cmd.Type)
            {
                case CmdType.NoteOn:
                    HandleNoteOnInternal(cmd.Arg1, cmd.Arg2);
                    break;
                case CmdType.NoteOff:
                    HandleNoteOffInternal(cmd.Arg1);
                    break;
                case CmdType.Sustain:
                    HandleSustainInternal(cmd.Arg1 != 0);
                    break;
                case CmdType.Soft:
                    _softPedalDown = cmd.Arg1 != 0;
                    break;
                case CmdType.Sostenuto:
                    HandleSostenutoInternal(cmd.Arg1 != 0);
                    break;
                case CmdType.AllNotesOff:
                    HandleAllNotesOffInternal();
                    break;
                case CmdType.Preset:
                    _preset = (BuiltInVoicePreset)cmd.Arg1;
                    break;
                case CmdType.Tuning:
                    _tuningA4 = cmd.DoubleArg;
                    break;
            }
        }
    }

    private void HandleSustainInternal(bool down)
    {
        _sustainDown = down;
        if (down) return;
        for (int i = 0; i < MaxVoices; i++)
        {
            var v = _voices[i];
            if (v.Active && v.Sustained && !v.KeyHeld && !v.SostenutoHeld)
            {
                v.Sustained = false;
                v.InRelease = true;
            }
        }
    }

    private void HandleSostenutoInternal(bool down)
    {
        _sostenutoDown = down;
        if (down)
        {
            for (int i = 0; i < MaxVoices; i++)
                if (_voices[i].Active && _voices[i].KeyHeld)
                    _voices[i].SostenutoHeld = true;
        }
        else
        {
            for (int i = 0; i < MaxVoices; i++)
            {
                var v = _voices[i];
                if (v.Active && v.SostenutoHeld)
                {
                    v.SostenutoHeld = false;
                    if (!v.KeyHeld && !_sustainDown)
                        v.InRelease = true;
                }
            }
        }
    }

    private void HandleAllNotesOffInternal()
    {
        float fastRel = MathF.Exp(-1f / (_sampleRate * 0.04f));
        for (int i = 0; i < MaxVoices; i++)
        {
            var v = _voices[i];
            if (v.Active)
            {
                v.KeyHeld = false;
                v.Sustained = false;
                v.SostenutoHeld = false;
                v.InRelease = true;
                v.ReleaseDecay = fastRel;
            }
        }
    }

    private void HandleNoteOnInternal(int midiNote, int velocity)
    {
        float reStrikeRel = MathF.Exp(-1f / (_sampleRate * 0.035f));
        for (int i = 0; i < MaxVoices; i++)
        {
            var v = _voices[i];
            if (v.Active && v.MidiNote == midiNote && !v.InRelease)
            {
                v.KeyHeld = false;
                v.InRelease = true;
                v.ReleaseDecay = reStrikeRel;
            }
        }

        Voice voice = AcquireVoice();
        ConfigureVoice(voice, midiNote, velocity);
    }

    private void HandleNoteOffInternal(int midiNote)
    {
        for (int i = 0; i < MaxVoices; i++)
        {
            var v = _voices[i];
            if (v.Active && v.MidiNote == midiNote && v.KeyHeld)
            {
                v.KeyHeld = false;
                if (_sustainDown)
                    v.Sustained = true;
                else if (!v.SostenutoHeld)
                    v.InRelease = true;
            }
        }
    }

    private Voice AcquireVoice()
    {
        for (int i = 0; i < MaxVoices; i++)
            if (!_voices[i].Active) return _voices[i];

        Voice best = _voices[0];
        float lowestScore = float.MaxValue;
        for (int i = 0; i < MaxVoices; i++)
        {
            var v = _voices[i];
            float score = (v.InRelease ? 0.25f : 1f) * (v.PromptEnv + v.SustainEnv) * v.ReleaseEnv;
            if (score < lowestScore)
            {
                lowestScore = score;
                best = v;
            }
        }
        return best;
    }

    private void ConfigureVoice(Voice v, int midiNote, int velocity)
    {
        float velNorm = velocity / 127f;
        if (_softPedalDown) velNorm *= 0.68f;
        float velAmp = MathF.Pow(velNorm, 1.32f) * 0.24f;

        double f0 = MusicTheory.MidiToFrequency(midiNote, _tuningA4);

        double inharmonicityB = _preset switch
        {
            BuiltInVoicePreset.ConcertGrand => 0.00012 * Math.Pow(2.0, (midiNote - 48) / 16.0),
            BuiltInVoicePreset.BrightStageGrand => 0.00016 * Math.Pow(2.0, (midiNote - 48) / 15.0),
            BuiltInVoicePreset.WarmUpright => 0.00028 * Math.Pow(2.0, (midiNote - 48) / 14.0),
            BuiltInVoicePreset.FeltCinematic => 0.00009 * Math.Pow(2.0, (midiNote - 48) / 17.0),
            BuiltInVoicePreset.RhodesElectric => 0.00001,
            BuiltInVoicePreset.CelestaGlass => 0.00045,
            _ => 0.00012
        };

        float pan = Math.Clamp((midiNote - 60) / 48f, -0.68f, 0.68f);
        float angle = (pan + 1f) * MathF.PI * 0.25f;
        v.GainL = MathF.Cos(angle) * velAmp;
        v.GainR = MathF.Sin(angle) * velAmp;

        v.Active = true;
        v.KeyHeld = true;
        v.Sustained = false;
        v.SostenutoHeld = false;
        v.MidiNote = midiNote;
        v.Age = ++_ageCounter;
        v.InRelease = false;
        v.ReleaseEnv = 1f;

        float attackSec = _preset switch
        {
            BuiltInVoicePreset.FeltCinematic => 0.010f,
            BuiltInVoicePreset.CelestaGlass => 0.006f,
            BuiltInVoicePreset.RhodesElectric => 0.004f,
            _ => 0.0020f + (1f - velNorm) * 0.0030f
        };
        v.AttackEnv = 0f;
        v.AttackStep = 1f / MathF.Max(8f, _sampleRate * attackSec);

        float pitchFactor = Math.Clamp(MathF.Pow(2f, (60 - midiNote) / 28f), 0.22f, 2.7f);

        float promptTau = _preset switch
        {
            BuiltInVoicePreset.FeltCinematic => 0.65f * pitchFactor,
            BuiltInVoicePreset.RhodesElectric => 0.90f * pitchFactor,
            BuiltInVoicePreset.CelestaGlass => 0.55f * pitchFactor,
            _ => 0.48f * pitchFactor
        };
        float sustainTau = _preset switch
        {
            BuiltInVoicePreset.ConcertGrand => 3.8f * pitchFactor,
            BuiltInVoicePreset.BrightStageGrand => 3.4f * pitchFactor,
            BuiltInVoicePreset.FeltCinematic => 2.9f * pitchFactor,
            BuiltInVoicePreset.WarmUpright => 2.5f * pitchFactor,
            BuiltInVoicePreset.RhodesElectric => 3.2f * pitchFactor,
            BuiltInVoicePreset.CelestaGlass => 2.6f * pitchFactor,
            _ => 3.5f * pitchFactor
        };

        float releaseTau = midiNote >= 89 ? 1.1f : _preset switch
        {
            BuiltInVoicePreset.CelestaGlass => 0.42f,
            BuiltInVoicePreset.FeltCinematic => 0.26f,
            BuiltInVoicePreset.RhodesElectric => 0.18f,
            _ => 0.13f + MathF.Max(0, 60 - midiNote) * 0.0032f
        };

        v.PromptEnv = 0.65f;
        v.PromptDecay = MathF.Exp(-1f / (_sampleRate * promptTau));
        v.SustainEnv = 0.35f;
        v.SustainDecay = MathF.Exp(-1f / (_sampleRate * sustainTau));
        v.ReleaseDecay = MathF.Exp(-1f / (_sampleRate * releaseTau));

        v.HammerEnv = 1f;
        v.HammerDecay = MathF.Exp(-1f / (_sampleRate * (_preset == BuiltInVoicePreset.FeltCinematic ? 0.020f : 0.010f)));
        v.HammerFilterState = 0f;
        v.HammerFilterCoeff = _preset switch
        {
            BuiltInVoicePreset.FeltCinematic => 0.14f,
            BuiltInVoicePreset.BrightStageGrand => 0.45f,
            BuiltInVoicePreset.RhodesElectric => 0.22f,
            BuiltInVoicePreset.CelestaGlass => 0.50f,
            _ => 0.26f + velNorm * 0.16f
        };
        v.HammerGain = _preset switch
        {
            BuiltInVoicePreset.FeltCinematic => 0.34f * velNorm,
            BuiltInVoicePreset.ConcertGrand => 0.20f * velNorm,
            BuiltInVoicePreset.BrightStageGrand => 0.24f * velNorm,
            BuiltInVoicePreset.WarmUpright => 0.28f * velNorm,
            BuiltInVoicePreset.RhodesElectric => 0.09f * velNorm,
            BuiltInVoicePreset.CelestaGlass => 0.14f * velNorm,
            _ => 0.18f * velNorm
        };

        float nyquist = _sampleRate * 0.44f;
        float brightness = _preset switch
        {
            BuiltInVoicePreset.ConcertGrand => 0.55f + velNorm * 0.65f,
            BuiltInVoicePreset.BrightStageGrand => 0.85f + velNorm * 0.80f,
            BuiltInVoicePreset.FeltCinematic => 0.22f + velNorm * 0.35f,
            BuiltInVoicePreset.WarmUpright => 0.48f + velNorm * 0.55f,
            BuiltInVoicePreset.RhodesElectric => 0.38f + velNorm * 0.50f,
            BuiltInVoicePreset.CelestaGlass => 0.70f + velNorm * 0.45f,
            _ => 0.60f
        };
        if (_softPedalDown) brightness *= 0.65f;

        int activePartials = 0;
        for (int p = 0; p < PartialCount; p++)
        {
            int n = p + 1;
            double partialFreq;
            if (_preset == BuiltInVoicePreset.CelestaGlass && n > 1)
            {
                double[] bellRatios = { 1.0, 2.0, 2.756, 4.0, 5.404, 6.8, 8.2, 9.6, 11.1 };
                partialFreq = f0 * bellRatios[p];
            }
            else if (_preset == BuiltInVoicePreset.RhodesElectric && n == 7)
            {
                partialFreq = f0 * 7.02;
            }
            else
            {
                partialFreq = n * f0 * Math.Sqrt(1.0 + inharmonicityB * n * n);
            }

            if (partialFreq >= nyquist) break;

            v.Phase[activePartials] = 0f;
            v.PhaseInc[activePartials] = (float)(partialFreq * _tablePerHz);

            float baseWeight = _preset switch
            {
                BuiltInVoicePreset.RhodesElectric => n switch
                {
                    1 => 1.00f,
                    2 => 0.34f * brightness,
                    3 => 0.16f * brightness,
                    4 => 0.06f * brightness,
                    7 => 0.22f * velNorm * velNorm,
                    _ => 0.02f * brightness / n
                },
                BuiltInVoicePreset.FeltCinematic => MathF.Pow(1f / n, 1.75f) * (n == 1 ? 1.0f : brightness),
                BuiltInVoicePreset.BrightStageGrand => MathF.Pow(1f / n, 1.08f) * (n == 1 ? 0.92f : brightness),
                BuiltInVoicePreset.CelestaGlass => n switch
                {
                    1 => 1.0f,
                    2 => 0.45f,
                    3 => 0.32f * brightness,
                    4 => 0.18f * brightness,
                    _ => 0.10f * brightness / n
                },
                _ => MathF.Pow(1f / n, 1.25f) * (n == 1 ? 1.0f : brightness) * (n == 7 ? 0.55f : 1.0f)
            };

            float harmonicTau = (sustainTau * 0.95f) / MathF.Pow(n, _preset == BuiltInVoicePreset.FeltCinematic ? 1.55f : 1.22f);
            if (_preset == BuiltInVoicePreset.RhodesElectric && n == 7)
                harmonicTau = 0.09f;

            v.Amp[activePartials] = baseWeight;
            v.DecayMul[activePartials] = MathF.Exp(-1f / MathF.Max(16f, _sampleRate * harmonicTau));
            activePartials++;
        }
        v.ActivePartials = activePartials;

        double detuneCents = _preset switch
        {
            BuiltInVoicePreset.ConcertGrand => 0.75,
            BuiltInVoicePreset.BrightStageGrand => 0.90,
            BuiltInVoicePreset.WarmUpright => 1.65,
            BuiltInVoicePreset.FeltCinematic => 0.65,
            BuiltInVoicePreset.CelestaGlass => 1.20,
            _ => 0.0
        };
        v.UnisonPhase1 = 420f;
        v.UnisonPhase2 = 1380f;
        v.UnisonInc1 = (float)(f0 * Math.Pow(2.0, detuneCents / 1200.0) * _tablePerHz);
        v.UnisonInc2 = (float)(f0 * Math.Pow(2.0, -detuneCents / 1200.0) * _tablePerHz);
        v.UnisonMix = _preset == BuiltInVoicePreset.RhodesElectric ? 0f : 0.34f;

        v.TremoloPhase = 0f;
        v.TremoloInc = 4.4f * _tablePerHz;
        v.TremoloDepth = _preset == BuiltInVoicePreset.RhodesElectric ? 0.24f : 0f;
    }

    public void RenderStereo(float[] buffer, int offset, int sampleCount)
    {
        Array.Clear(buffer, offset, sampleCount);
        DrainCommands();

        int activeCount = 0;

        for (int vIdx = 0; vIdx < MaxVoices; vIdx++)
        {
            var v = _voices[vIdx];
            if (!v.Active) continue;

            activeCount++;
            int partials = v.ActivePartials;
            bool hasUnison = v.UnisonMix > 0.001f;
            bool hasTremolo = v.TremoloDepth > 0.001f;
            var phases = v.Phase;
            var incs = v.PhaseInc;
            var amps = v.Amp;
            var decs = v.DecayMul;

            for (int s = 0; s < sampleCount; s += 2)
            {
                if (v.AttackEnv < 1f)
                {
                    v.AttackEnv += v.AttackStep;
                    if (v.AttackEnv > 1f) v.AttackEnv = 1f;
                }

                v.PromptEnv *= v.PromptDecay;
                v.SustainEnv *= v.SustainDecay;

                if (v.InRelease)
                    v.ReleaseEnv *= v.ReleaseDecay;

                float env = v.AttackEnv * (v.PromptEnv + v.SustainEnv) * v.ReleaseEnv;
                if (env < 0.00022f && v.AttackEnv >= 1f)
                {
                    v.Active = false;
                    activeCount--;
                    break;
                }

                float sig = 0f;
                for (int p = 0; p < partials; p++)
                {
                    float ph = phases[p] + incs[p];
                    if (ph >= TableSize) ph -= TableSize;
                    phases[p] = ph;

                    float amp = amps[p];
                    sig += FastSin(ph) * amp;
                    amps[p] = amp * decs[p];
                }

                if (hasUnison)
                {
                    v.UnisonPhase1 += v.UnisonInc1;
                    if (v.UnisonPhase1 >= TableSize) v.UnisonPhase1 -= TableSize;
                    v.UnisonPhase2 += v.UnisonInc2;
                    if (v.UnisonPhase2 >= TableSize) v.UnisonPhase2 -= TableSize;
                    sig += (FastSin(v.UnisonPhase1) + FastSin(v.UnisonPhase2)) * (v.UnisonMix * 0.5f);
                }

                if (v.HammerEnv > 0.005f)
                {
                    _rng ^= _rng << 13;
                    _rng ^= _rng >> 17;
                    _rng ^= _rng << 5;
                    float white = ((_rng & 0xFFFF) / 32768f) - 1f;
                    v.HammerFilterState += v.HammerFilterCoeff * (white - v.HammerFilterState);
                    sig += v.HammerFilterState * v.HammerEnv * v.HammerGain;
                    v.HammerEnv *= v.HammerDecay;
                }

                float sample = sig * env;

                if (hasTremolo)
                {
                    v.TremoloPhase += v.TremoloInc;
                    if (v.TremoloPhase >= TableSize) v.TremoloPhase -= TableSize;
                    float mod = FastSin(v.TremoloPhase) * v.TremoloDepth;
                    buffer[offset + s] += sample * v.GainL * (1f + mod);
                    buffer[offset + s + 1] += sample * v.GainR * (1f - mod);
                }
                else
                {
                    buffer[offset + s] += sample * v.GainL;
                    buffer[offset + s + 1] += sample * v.GainR;
                }
            }
        }

        _activeVoiceCount = activeCount;

        // Metronom miksajı
        if (_metronomeEnabled || _clickEnv > 0.0005f)
        {
            double samplesPerBeat = _sampleRate * (60.0 / _metronomeBpm);
            for (int s = 0; s < sampleCount; s += 2)
            {
                if (_metronomeEnabled)
                {
                    if (_metroSampleCounter <= 0)
                    {
                        bool accent = (_currentBeatIndex % _beatsPerMeasure) == 0;
                        float freq = accent ? 1480f : 980f;
                        _clickInc = freq * _tablePerHz;
                        _clickEnv = accent ? 0.95f : 0.65f;
                        _clickPhase = 0f;
                        int beatToNotify = _currentBeatIndex % _beatsPerMeasure;
                        _currentBeatIndex = (_currentBeatIndex + 1) % _beatsPerMeasure;
                        _metroSampleCounter += samplesPerBeat;
                        BeatTicked?.Invoke(beatToNotify);
                    }
                    _metroSampleCounter -= 1.0;
                }

                if (_clickEnv > 0.0005f)
                {
                    _clickPhase += _clickInc;
                    if (_clickPhase >= TableSize) _clickPhase -= TableSize;
                    float ph2 = _clickPhase * 2.1f;
                    float click = (FastSin(_clickPhase) + 0.35f * FastSin(ph2))
                                  * _clickEnv * _metronomeVolume * 0.35f;
                    _clickEnv *= 0.9945f;
                    buffer[offset + s] += click;
                    buffer[offset + s + 1] += click;
                }
            }
        }
    }
}
