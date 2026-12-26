using System;
using CloudPiano.Models;

namespace CloudPiano.Audio;

/// <summary>
/// Gerçek zamanlı biquad filtre (Low-Shelf, Peaking, High-Shelf, Low-Pass).
/// </summary>
public sealed class StereoBiquadFilter
{
    private float _b0 = 1, _b1, _b2, _a1, _a2;
    private float _z1L, _z2L, _z1R, _z2R;

    public void SetLowShelf(float sampleRate, float freqHz, float gainDb, float q = 0.707f)
    {
        double a = Math.Pow(10.0, gainDb / 40.0);
        double w0 = 2.0 * Math.PI * freqHz / sampleRate;
        double cosW = Math.Cos(w0);
        double sinW = Math.Sin(w0);
        double alpha = sinW / (2.0 * q);
        double sqrtA2Alpha = 2.0 * Math.Sqrt(a) * alpha;

        double b0 = a * ((a + 1) - (a - 1) * cosW + sqrtA2Alpha);
        double b1 = 2 * a * ((a - 1) - (a + 1) * cosW);
        double b2 = a * ((a + 1) - (a - 1) * cosW - sqrtA2Alpha);
        double a0 = (a + 1) + (a - 1) * cosW + sqrtA2Alpha;
        double a1 = -2 * ((a - 1) + (a + 1) * cosW);
        double a2 = (a + 1) + (a - 1) * cosW - sqrtA2Alpha;

        Assign(b0, b1, b2, a0, a1, a2);
    }

    public void SetPeaking(float sampleRate, float freqHz, float gainDb, float q = 1.0f)
    {
        double a = Math.Pow(10.0, gainDb / 40.0);
        double w0 = 2.0 * Math.PI * freqHz / sampleRate;
        double cosW = Math.Cos(w0);
        double sinW = Math.Sin(w0);
        double alpha = sinW / (2.0 * q);

        double b0 = 1 + alpha * a;
        double b1 = -2 * cosW;
        double b2 = 1 - alpha * a;
        double a0 = 1 + alpha / a;
        double a1 = -2 * cosW;
        double a2 = 1 - alpha / a;

        Assign(b0, b1, b2, a0, a1, a2);
    }

    public void SetHighShelf(float sampleRate, float freqHz, float gainDb, float q = 0.707f)
    {
        double a = Math.Pow(10.0, gainDb / 40.0);
        double w0 = 2.0 * Math.PI * freqHz / sampleRate;
        double cosW = Math.Cos(w0);
        double sinW = Math.Sin(w0);
        double alpha = sinW / (2.0 * q);
        double sqrtA2Alpha = 2.0 * Math.Sqrt(a) * alpha;

        double b0 = a * ((a + 1) + (a - 1) * cosW + sqrtA2Alpha);
        double b1 = -2 * a * ((a - 1) + (a + 1) * cosW);
        double b2 = a * ((a + 1) + (a - 1) * cosW - sqrtA2Alpha);
        double a0 = (a + 1) - (a - 1) * cosW + sqrtA2Alpha;
        double a1 = 2 * ((a - 1) - (a + 1) * cosW);
        double a2 = (a + 1) - (a - 1) * cosW - sqrtA2Alpha;

        Assign(b0, b1, b2, a0, a1, a2);
    }

    private void Assign(double b0, double b1, double b2, double a0, double a1, double a2)
    {
        double inv = 1.0 / a0;
        _b0 = (float)(b0 * inv);
        _b1 = (float)(b1 * inv);
        _b2 = (float)(b2 * inv);
        _a1 = (float)(a1 * inv);
        _a2 = (float)(a2 * inv);
    }

    public void Process(ref float left, ref float right)
    {
        float outL = _b0 * left + _z1L;
        _z1L = _b1 * left - _a1 * outL + _z2L;
        _z2L = _b2 * left - _a2 * outL;
        left = outL;

        float outR = _b0 * right + _z1R;
        _z1R = _b1 * right - _a1 * outR + _z2R;
        _z2R = _b2 * right - _a2 * outR;
        right = outR;
    }
}

/// <summary>
/// Freeverb algoritması tabanlı stereo stüdyo reverb (Oda / Konser Salonu / Katedral).
/// </summary>
public sealed class StereoReverb
{
    private sealed class CombFilter
    {
        private readonly float[] _buffer;
        private int _index;
        private float _filterStore;

        public CombFilter(int size) => _buffer = new float[size];

        public float Process(float input, float feedback, float damp1, float damp2)
        {
            float output = _buffer[_index];
            _filterStore = (output * damp2) + (_filterStore * damp1);
            _buffer[_index] = input + (_filterStore * feedback);
            if (++_index >= _buffer.Length) _index = 0;
            return output;
        }

        public void Clear()
        {
            Array.Clear(_buffer, 0, _buffer.Length);
            _filterStore = 0;
        }
    }

    private sealed class AllPassFilter
    {
        private readonly float[] _buffer;
        private int _index;

        public AllPassFilter(int size) => _buffer = new float[size];

        public float Process(float input)
        {
            float bufOut = _buffer[_index];
            float output = -input + bufOut;
            _buffer[_index] = input + (bufOut * 0.5f);
            if (++_index >= _buffer.Length) _index = 0;
            return output;
        }

        public void Clear() => Array.Clear(_buffer, 0, _buffer.Length);
    }

    private readonly CombFilter[] _combL;
    private readonly CombFilter[] _combR;
    private readonly AllPassFilter[] _allPassL;
    private readonly AllPassFilter[] _allPassR;

    private float _feedback = 0.84f;
    private float _damp1 = 0.28f;
    private float _damp2 = 0.72f;
    private float _wet = 0.28f;
    private bool _enabled = true;

    public StereoReverb(int sampleRate)
    {
        double scale = sampleRate / 44100.0;
        int[] combTunings = { 1116, 1188, 1277, 1356, 1422, 1491, 1557, 1617 };
        int[] allPassTunings = { 556, 441, 341, 225 };
        int stereoSpread = (int)(23 * scale);

        _combL = new CombFilter[combTunings.Length];
        _combR = new CombFilter[combTunings.Length];
        for (int i = 0; i < combTunings.Length; i++)
        {
            int len = Math.Max(64, (int)(combTunings[i] * scale));
            _combL[i] = new CombFilter(len);
            _combR[i] = new CombFilter(len + stereoSpread);
        }

        _allPassL = new AllPassFilter[allPassTunings.Length];
        _allPassR = new AllPassFilter[allPassTunings.Length];
        for (int i = 0; i < allPassTunings.Length; i++)
        {
            int len = Math.Max(32, (int)(allPassTunings[i] * scale));
            _allPassL[i] = new AllPassFilter(len);
            _allPassR[i] = new AllPassFilter(len + stereoSpread);
        }
    }

    public void Configure(ReverbPreset preset, float wetMix)
    {
        _wet = Math.Clamp(wetMix, 0f, 0.85f);
        _enabled = preset != ReverbPreset.Off && _wet > 0.002f;

        switch (preset)
        {
            case ReverbPreset.StudioRoom:
                _feedback = 0.74f;
                _damp1 = 0.42f;
                break;
            case ReverbPreset.ConcertHall:
                _feedback = 0.855f;
                _damp1 = 0.26f;
                break;
            case ReverbPreset.Cathedral:
                _feedback = 0.925f;
                _damp1 = 0.16f;
                break;
            default:
                _feedback = 0.70f;
                _damp1 = 0.35f;
                break;
        }
        _damp2 = 1f - _damp1;
    }

    public void Process(ref float left, ref float right)
    {
        if (!_enabled) return;

        float input = (left + right) * 0.015f;
        float outL = 0f, outR = 0f;

        for (int i = 0; i < _combL.Length; i++)
        {
            outL += _combL[i].Process(input, _feedback, _damp1, _damp2);
            outR += _combR[i].Process(input, _feedback, _damp1, _damp2);
        }

        for (int i = 0; i < _allPassL.Length; i++)
        {
            outL = _allPassL[i].Process(outL);
            outR = _allPassR[i].Process(outR);
        }

        float dry = 1f - (_wet * 0.35f);
        float wet1 = _wet * 1.15f;
        float wet2 = _wet * 0.35f;

        left = left * dry + outL * wet1 + outR * wet2;
        right = right * dry + outR * wet1 + outL * wet2;
    }

    public void Clear()
    {
        foreach (var c in _combL) c.Clear();
        foreach (var c in _combR) c.Clear();
        foreach (var a in _allPassL) a.Clear();
        foreach (var a in _allPassR) a.Clear();
    }
}

/// <summary>
/// Master EQ + Brilliance + Stereo Reverb + Yumuşak Analog Limiter + Canlı Görselleştirme Telemetrisi.
/// </summary>
public sealed class StudioMasterRack
{
    private readonly int _sampleRate;
    private readonly StereoBiquadFilter _lowShelf = new();
    private readonly StereoBiquadFilter _midPeak = new();
    private readonly StereoBiquadFilter _highShelf = new();
    private readonly StereoBiquadFilter _brillianceShelf = new();
    private readonly StereoReverb _reverb;

    private volatile float _masterGain = 0.85f;

    // Canlı dalga formu & VU telemetrisi (UI iş parçacığı kilitlenmeden okur)
    public const int ScopeLength = 256;
    private readonly float[] _scopeRing = new float[ScopeLength];
    private int _scopeWriteIdx;

    private float _peakL, _peakR;
    public float LeftMeter { get; private set; }
    public float RightMeter { get; private set; }

    public StudioMasterRack(int sampleRate)
    {
        _sampleRate = sampleRate;
        _reverb = new StereoReverb(sampleRate);
        UpdateEq(1f, 0f, 1f);
        UpdateBrilliance(0.6f);
        UpdateReverb(ReverbPreset.ConcertHall, 0.28f);
    }

    public void SetMasterVolume(float vol) => _masterGain = Math.Clamp(vol, 0f, 1.5f);

    public void UpdateEq(float bassDb, float midDb, float trebleDb)
    {
        _lowShelf.SetLowShelf(_sampleRate, 130f, Math.Clamp(bassDb, -12f, 12f));
        _midPeak.SetPeaking(_sampleRate, 1100f, Math.Clamp(midDb, -12f, 12f), 0.9f);
        _highShelf.SetHighShelf(_sampleRate, 4600f, Math.Clamp(trebleDb, -12f, 12f));
    }

    public void UpdateBrilliance(float brilliance01)
    {
        // 0.0 -> -8 dB sıcak/karanlık, 0.5 -> 0 dB doğal, 1.0 -> +7 dB parlak
        float db = (Math.Clamp(brilliance01, 0f, 1f) - 0.5f) * 15f;
        _brillianceShelf.SetHighShelf(_sampleRate, 2400f, db, 0.65f);
    }

    public void UpdateReverb(ReverbPreset preset, float mix) => _reverb.Configure(preset, mix);

    public void ClearReverb() => _reverb.Clear();

    public void ProcessBuffer(float[] interleavedStereo, int sampleCount)
    {
        float blockPeakL = 0f;
        float blockPeakR = 0f;
        float gain = _masterGain;

        for (int i = 0; i < sampleCount; i += 2)
        {
            float l = interleavedStereo[i];
            float r = interleavedStereo[i + 1];

            _lowShelf.Process(ref l, ref r);
            _midPeak.Process(ref l, ref r);
            _highShelf.Process(ref l, ref r);
            _brillianceShelf.Process(ref l, ref r);
            _reverb.Process(ref l, ref r);

            l *= gain;
            r *= gain;

            // Yumuşak analog limiter (tanh saturation) -> 10 parmak akorlarda asla dijital patlama yapmaz
            if (MathF.Abs(l) > 0.72f) l = 0.72f * MathF.Sign(l) + 0.27f * MathF.Tanh((l - 0.72f * MathF.Sign(l)) / 0.27f);
            if (MathF.Abs(r) > 0.72f) r = 0.72f * MathF.Sign(r) + 0.27f * MathF.Tanh((r - 0.72f * MathF.Sign(r)) / 0.27f);

            interleavedStereo[i] = l;
            interleavedStereo[i + 1] = r;

            float al = MathF.Abs(l);
            float ar = MathF.Abs(r);
            if (al > blockPeakL) blockPeakL = al;
            if (ar > blockPeakR) blockPeakR = ar;

            if ((i & 6) == 0) // Her 4 stereo örnekte bir scope'a yaz (~11kHz efektif görsel pencere)
            {
                _scopeRing[_scopeWriteIdx] = (l + r) * 0.5f;
                _scopeWriteIdx = (_scopeWriteIdx + 1) & (ScopeLength - 1);
            }
        }

        // Pürüzsüz balistik VU ölçer
        _peakL = blockPeakL > _peakL ? blockPeakL : _peakL * 0.86f + blockPeakL * 0.14f;
        _peakR = blockPeakR > _peakR ? blockPeakR : _peakR * 0.86f + blockPeakR * 0.14f;
        LeftMeter = Math.Clamp(_peakL, 0f, 1f);
        RightMeter = Math.Clamp(_peakR, 0f, 1f);
    }

    public void CopyScope(float[] destination)
    {
        int len = Math.Min(destination.Length, ScopeLength);
        int readIdx = (_scopeWriteIdx - len + ScopeLength) & (ScopeLength - 1);
        for (int i = 0; i < len; i++)
        {
            destination[i] = _scopeRing[(readIdx + i) & (ScopeLength - 1)];
        }
    }
}
