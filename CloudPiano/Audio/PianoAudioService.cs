using System;
using CloudPiano.Models;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace CloudPiano.Audio;

/// <summary>
/// Windows ses kartının doğal örnekleme hızıyla eşleşen (sıfır resampling),
/// IAudioClient3 + MMCSS "Pro Audio" ultra düşük gecikmeli WASAPI ses servisi.
/// </summary>
public sealed class PianoAudioService : ISampleProvider, IDisposable
{
    public int SampleRate { get; }

    private IWavePlayer? _outputDevice;
    private readonly PianoSynthEngine _synth;
    private readonly SoundFontEngine _soundFont;
    private readonly StudioMasterRack _masterRack;
    private readonly RecordingService _recorder;

    private float[] _mixScratch = new float[4096];
    private float[] _metroScratch = new float[4096];
    private volatile BuiltInVoicePreset _activePreset = BuiltInVoicePreset.ConcertGrand;
    private volatile int _transposeSemitones;
    private volatile VelocityCurve _velocityCurve = VelocityCurve.Normal;

    public WaveFormat WaveFormat { get; }
    public string AudioBackendName { get; private set; } = "Başlatılmadı";
    public bool IsRunning { get; private set; }

    public PianoSynthEngine Synth => _synth;
    public SoundFontEngine SoundFont => _soundFont;
    public StudioMasterRack MasterRack => _masterRack;
    public RecordingService Recorder => _recorder;

    public int ActivePolyphony => _synth.ActiveVoiceCount;

    public PianoAudioService()
    {
        SampleRate = DetectNativeOutputSampleRate();
        WaveFormat = WaveFormat.CreateIeeeFloatWaveFormat(SampleRate, 2);
        _synth = new PianoSynthEngine(SampleRate);
        _soundFont = new SoundFontEngine(SampleRate);
        _masterRack = new StudioMasterRack(SampleRate);
        _recorder = new RecordingService();
    }

    private static int DetectNativeOutputSampleRate()
    {
        try
        {
            using var enumerator = new MMDeviceEnumerator();
            using var device = enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
            using var client = device.CreateAudioClient();
            int rate = client.MixFormat.SampleRate;
            if (rate is >= 22050 and <= 192000)
                return rate;
        }
        catch { }
        return 48000;
    }

    public void Start()
    {
        if (IsRunning) return;

        try
        {
            var wasapi = new WasapiPlayerBuilder()
                .WithSharedMode()
                .WithEventSync()
                .WithLowLatency(true)
                .WithLatency(10)
                .WithMmcssThreadPriority("Pro Audio")
                .Build();
            wasapi.Init(this);
            wasapi.Play();
            _outputDevice = wasapi;
            string modeTag = wasapi.LowLatencyActive ? "Pro Audio" : "WASAPI";
            AudioBackendName = $"{modeTag} {SampleRate / 1000.0:0.#}kHz • {wasapi.LatencyMilliseconds:0.#} ms";
            IsRunning = true;
            return;
        }
        catch
        {
            // Fallback: WaveOut
        }

        try
        {
            var waveOut = new WaveOut { BufferMilliseconds = 22, NumberOfBuffers = 2 };
            waveOut.Init(this);
            waveOut.Play();
            _outputDevice = waveOut;
            AudioBackendName = $"WaveOut {SampleRate / 1000.0:0.#}kHz";
            IsRunning = true;
        }
        catch (Exception ex)
        {
            AudioBackendName = $"Ses Hatası: {ex.Message}";
            IsRunning = false;
        }
    }

    public void SetVoicePreset(BuiltInVoicePreset preset)
    {
        _activePreset = preset;
        if (preset != BuiltInVoicePreset.SoundFontCustom)
            _synth.SetPreset(preset);
    }

    public void SetTranspose(int semitones) => _transposeSemitones = Math.Clamp(semitones, -12, 12);
    public void SetVelocityCurve(VelocityCurve curve) => _velocityCurve = curve;

    public int ApplyVelocityCurve(int rawVelocity)
    {
        double norm = Math.Clamp(rawVelocity, 1, 127) / 127.0;
        double shaped = _velocityCurve switch
        {
            VelocityCurve.Soft => Math.Pow(norm, 0.72),
            VelocityCurve.Hard => Math.Pow(norm, 1.45),
            _ => norm
        };
        return Math.Clamp((int)Math.Round(shaped * 127.0), 1, 127);
    }

    public void NoteOn(int midiNote, int velocity)
    {
        int pitched = Math.Clamp(midiNote + _transposeSemitones, 0, 127);
        int shapedVel = ApplyVelocityCurve(velocity);

        if (_activePreset == BuiltInVoicePreset.SoundFontCustom && _soundFont.IsLoaded)
            _soundFont.NoteOn(pitched, shapedVel);
        else
            _synth.NoteOn(pitched, shapedVel);

        _recorder.CaptureMidi(pitched, shapedVel, true);
    }

    public void NoteOff(int midiNote)
    {
        int pitched = Math.Clamp(midiNote + _transposeSemitones, 0, 127);
        _synth.NoteOff(pitched);
        if (_soundFont.IsLoaded)
            _soundFont.NoteOff(pitched);

        _recorder.CaptureMidi(pitched, 0, false);
    }

    public void SetSustain(bool down)
    {
        _synth.SetSustainPedal(down);
        _soundFont.SetSustainPedal(down);
    }

    public void SetSoftPedal(bool down)
    {
        _synth.SetSoftPedal(down);
        _soundFont.SetSoftPedal(down);
    }

    public void SetSostenuto(bool down)
    {
        _synth.SetSostenutoPedal(down);
        _soundFont.SetSostenutoPedal(down);
    }

    public void PanicAllNotesOff()
    {
        _synth.AllNotesOff();
        _soundFont.AllNotesOff();
        _masterRack.ClearReverb();
    }

    public int Read(Span<float> buffer)
    {
        int count = buffer.Length;
        if (_mixScratch.Length < count)
            _mixScratch = new float[count];

        int read = Read(_mixScratch, 0, count);
        _mixScratch.AsSpan(0, read).CopyTo(buffer);
        return read;
    }

    public int Read(float[] buffer, int offset, int count)
    {
        bool useSf = _activePreset == BuiltInVoicePreset.SoundFontCustom && _soundFont.IsLoaded;

        if (useSf)
        {
            _soundFont.RenderStereo(buffer, offset, count);

            if (_metroScratch.Length < count)
                _metroScratch = new float[count];
            _synth.RenderStereo(_metroScratch, 0, count);
            for (int i = 0; i < count; i++)
                buffer[offset + i] += _metroScratch[i];
        }
        else
        {
            _synth.RenderStereo(buffer, offset, count);
        }

        if (offset == 0)
        {
            _masterRack.ProcessBuffer(buffer, count);
        }
        else
        {
            if (_metroScratch.Length < count) _metroScratch = new float[count];
            Array.Copy(buffer, offset, _metroScratch, 0, count);
            _masterRack.ProcessBuffer(_metroScratch, count);
            Array.Copy(_metroScratch, 0, buffer, offset, count);
        }

        _recorder.CaptureAudioBlock(buffer, offset, count);
        return count;
    }

    public void Dispose()
    {
        IsRunning = false;
        try
        {
            _outputDevice?.Stop();
            _outputDevice?.Dispose();
        }
        catch { }
        _recorder.Dispose();
    }
}
