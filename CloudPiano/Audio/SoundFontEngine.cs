using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using MeltySynth;

namespace CloudPiano.Audio;

public sealed record SoundFontPresetInfo(int Index, int Bank, int Patch, string DisplayName);

/// <summary>
/// MeltySynth tabanlı .sf2 SoundFont sentezleyici sarmalayıcısı (kilitsiz komut kuyruklu).
/// </summary>
public sealed class SoundFontEngine
{
    private enum SfCmdType : byte { NoteOn, NoteOff, Sustain, Sostenuto, Soft, AllNotesOff, SelectPreset }
    private readonly record struct SfCmd(SfCmdType Type, int A, int B = 0);

    private readonly int _sampleRate;
    private readonly ConcurrentQueue<SfCmd> _commands = new();
    private volatile Synthesizer? _synthesizer;
    private SoundFont? _soundFont;
    private readonly List<SoundFontPresetInfo> _presets = new();

    public bool IsLoaded => _synthesizer != null;
    public string? LoadedFileName { get; private set; }
    public string? LoadedFilePath { get; private set; }
    public IReadOnlyList<SoundFontPresetInfo> Presets => _presets;
    public int CurrentPresetIndex { get; private set; }

    public SoundFontEngine(int sampleRate) => _sampleRate = sampleRate;

    public bool LoadSoundFont(string path, out string error)
    {
        error = string.Empty;
        try
        {
            if (!File.Exists(path))
            {
                error = "Dosya bulunamadı.";
                return false;
            }

            var sf = new SoundFont(path);
            var settings = new SynthesizerSettings(_sampleRate)
            {
                MaximumPolyphony = 96,
                EnableReverbAndChorus = true
            };
            var synth = new Synthesizer(sf, settings);

            var list = new List<SoundFontPresetInfo>();
            for (int i = 0; i < sf.Presets.Count; i++)
            {
                var p = sf.Presets[i];
                list.Add(new SoundFontPresetInfo(i, p.BankNumber, p.PatchNumber,
                    $"[{p.BankNumber:000}:{p.PatchNumber:000}] {p.Name}"));
            }

            while (_commands.TryDequeue(out _)) { }
            _soundFont = sf;
            _presets.Clear();
            _presets.AddRange(list);
            LoadedFilePath = path;
            LoadedFileName = Path.GetFileName(path);
            CurrentPresetIndex = 0;

            if (_presets.Count > 0)
            {
                var p0 = _presets[0];
                synth.ProcessMidiMessage(0, 0xB0, 0, p0.Bank);
                synth.ProcessMidiMessage(0, 0xC0, p0.Patch, 0);
            }

            _synthesizer = synth;
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    public void SelectPreset(int presetIndex)
    {
        if (presetIndex >= 0 && presetIndex < _presets.Count)
        {
            CurrentPresetIndex = presetIndex;
            _commands.Enqueue(new SfCmd(SfCmdType.SelectPreset, presetIndex));
        }
    }

    public void NoteOn(int midiNote, int velocity)
        => _commands.Enqueue(new SfCmd(SfCmdType.NoteOn, Math.Clamp(midiNote, 0, 127), Math.Clamp(velocity, 0, 127)));

    public void NoteOff(int midiNote)
        => _commands.Enqueue(new SfCmd(SfCmdType.NoteOff, Math.Clamp(midiNote, 0, 127)));

    public void SetSustainPedal(bool down) => _commands.Enqueue(new SfCmd(SfCmdType.Sustain, down ? 127 : 0));
    public void SetSostenutoPedal(bool down) => _commands.Enqueue(new SfCmd(SfCmdType.Sostenuto, down ? 127 : 0));
    public void SetSoftPedal(bool down) => _commands.Enqueue(new SfCmd(SfCmdType.Soft, down ? 127 : 0));
    public void AllNotesOff() => _commands.Enqueue(new SfCmd(SfCmdType.AllNotesOff, 0));

    public void RenderStereo(float[] buffer, int offset, int sampleCount)
    {
        var synth = _synthesizer;
        if (synth == null)
        {
            Array.Clear(buffer, offset, sampleCount);
            while (_commands.TryDequeue(out _)) { }
            return;
        }

        while (_commands.TryDequeue(out var cmd))
        {
            switch (cmd.Type)
            {
                case SfCmdType.NoteOn: synth.NoteOn(0, cmd.A, cmd.B); break;
                case SfCmdType.NoteOff: synth.NoteOff(0, cmd.A); break;
                case SfCmdType.Sustain: synth.ProcessMidiMessage(0, 0xB0, 64, cmd.A); break;
                case SfCmdType.Sostenuto: synth.ProcessMidiMessage(0, 0xB0, 66, cmd.A); break;
                case SfCmdType.Soft: synth.ProcessMidiMessage(0, 0xB0, 67, cmd.A); break;
                case SfCmdType.AllNotesOff: synth.NoteOffAll(false); break;
                case SfCmdType.SelectPreset:
                    if (cmd.A >= 0 && cmd.A < _presets.Count)
                    {
                        var p = _presets[cmd.A];
                        synth.NoteOffAll(false);
                        synth.ProcessMidiMessage(0, 0xB0, 0, p.Bank);
                        synth.ProcessMidiMessage(0, 0xC0, p.Patch, 0);
                    }
                    break;
            }
        }

        synth.RenderInterleaved(buffer.AsSpan(offset, sampleCount));
    }
}
