using System;
using System.Collections.Generic;
using System.IO;
using NAudio.Midi;
using NAudio.Wave;

namespace CloudPiano.Audio;

public sealed record RecordedMidiEvent(double TimeSeconds, int MidiNote, int Velocity, bool IsNoteOn);

/// <summary>
/// Eş zamanlı gerçek zamanlı ses (WAV) ve nota (MIDI) kayıt servisi.
/// </summary>
public sealed class RecordingService : IDisposable
{
    private readonly object _sync = new();
    private readonly List<RecordedMidiEvent> _events = new();
    private readonly List<float> _pcmBuffer = new();
    private DateTime _startUtc;
    private int _sampleRate = 48000;

    public bool IsRecording { get; private set; }
    public bool HasRecording => _events.Count > 0 || _pcmBuffer.Count > 0;
    public double RecordedDurationSeconds
    {
        get
        {
            lock (_sync)
            {
                if (IsRecording)
                    return (DateTime.UtcNow - _startUtc).TotalSeconds;
                return _pcmBuffer.Count / (double)(_sampleRate * 2);
            }
        }
    }

    public int RecordedNoteCount
    {
        get
        {
            lock (_sync)
            {
                int count = 0;
                for (int i = 0; i < _events.Count; i++)
                    if (_events[i].IsNoteOn) count++;
                return count;
            }
        }
    }

    public void StartRecording(int sampleRate)
    {
        lock (_sync)
        {
            _sampleRate = sampleRate;
            _events.Clear();
            _pcmBuffer.Clear();
            _startUtc = DateTime.UtcNow;
            IsRecording = true;
        }
    }

    public void StopRecording()
    {
        lock (_sync)
        {
            IsRecording = false;
        }
    }

    public void CaptureMidi(int midiNote, int velocity, bool isNoteOn)
    {
        if (!IsRecording) return;
        lock (_sync)
        {
            if (!IsRecording) return;
            double elapsed = (DateTime.UtcNow - _startUtc).TotalSeconds;
            _events.Add(new RecordedMidiEvent(elapsed, midiNote, velocity, isNoteOn));
        }
    }

    public void CaptureAudioBlock(float[] interleavedStereo, int offset, int count)
    {
        if (!IsRecording) return;
        lock (_sync)
        {
            if (!IsRecording) return;
            // En fazla 10 dakikalık bellek koruması (~230 MB stereo float)
            if (_pcmBuffer.Count + count > _sampleRate * 2 * 600)
                return;
            for (int i = 0; i < count; i++)
                _pcmBuffer.Add(interleavedStereo[offset + i]);
        }
    }

    public List<RecordedMidiEvent> GetRecordedMidiEvents()
    {
        lock (_sync) return new List<RecordedMidiEvent>(_events);
    }

    public void ExportWav(string filePath)
    {
        float[] snapshot;
        int sr;
        lock (_sync)
        {
            snapshot = _pcmBuffer.ToArray();
            sr = _sampleRate;
        }

        var waveFormat = WaveFormat.CreateIeeeFloatWaveFormat(sr, 2);
        using var writer = new WaveFileWriter(filePath, waveFormat);
        writer.WriteSamples(snapshot, 0, snapshot.Length);
    }

    public void ExportMidi(string filePath, double bpm = 120.0)
    {
        List<RecordedMidiEvent> events;
        lock (_sync) events = new List<RecordedMidiEvent>(_events);

        const int ticksPerQuarter = 480;
        var collection = new MidiEventCollection(1, ticksPerQuarter);
        int microsecondsPerQuarter = (int)Math.Round(60_000_000.0 / Math.Clamp(bpm, 30.0, 240.0));
        collection.AddEvent(new TempoEvent(microsecondsPerQuarter, 0), 0);

        double ticksPerSecond = ticksPerQuarter * (bpm / 60.0);

        foreach (var ev in events)
        {
            long tick = Math.Max(0, (long)Math.Round(ev.TimeSeconds * ticksPerSecond));
            if (ev.IsNoteOn)
            {
                collection.AddEvent(new NoteOnEvent(tick, 1, Math.Clamp(ev.MidiNote, 0, 127), Math.Clamp(ev.Velocity, 1, 127), 0), 0);
            }
            else
            {
                collection.AddEvent(new NoteEvent(tick, 1, MidiCommandCode.NoteOff, Math.Clamp(ev.MidiNote, 0, 127), 0), 0);
            }
        }

        collection.PrepareForExport();
        MidiFile.Export(filePath, collection);
    }

    public void Dispose()
    {
        lock (_sync)
        {
            IsRecording = false;
            _pcmBuffer.Clear();
            _events.Clear();
        }
    }
}
