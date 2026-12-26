using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Input;
using CloudPiano.Models;

namespace CloudPiano.Input;

public readonly record struct KeyChord(Key Key, bool Shift);

/// <summary>
/// Tamamen özelleştirilebilir PC klavye -> Piyano nota atama yöneticisi.
/// Tek tuş ve Shift+Tuş destekler, fiziksel tuş takibiyle asılı kalan nota (stuck note) oluşmasını engeller.
/// </summary>
public sealed class KeyMappingService
{
    private readonly Dictionary<KeyChord, int> _chordToNote = new();
    private readonly Dictionary<int, List<KeyChord>> _noteToChords = new();
    private readonly Dictionary<Key, int> _activePhysicalKeys = new();

    public string ActiveProfileName { get; private set; } = "3 Oktav Ergonomik (3-4-5 + Diyez)";

    public event Action? BindingsChanged;

    public KeyMappingService()
    {
        ApplyPreset(KeyMapPresetType.Ergonomic3OctaveShiftSharps, startOctave: 3);
    }

    public bool IsModifierOrReserved(Key key)
    {
        return key is Key.LeftShift or Key.RightShift
            or Key.LeftCtrl or Key.RightCtrl
            or Key.LeftAlt or Key.RightAlt
            or Key.LWin or Key.RWin
            or Key.System
            or Key.Escape
            or Key.Space; // Space sustain pedalı için ayrılmıştır
    }

    public void BindKey(int midiNote, Key key, bool shift, bool notify = true)
    {
        if (IsModifierOrReserved(key)) return;
        midiNote = Math.Clamp(midiNote, 21, 108);
        var chord = new KeyChord(key, shift);

        // Eski çakışan tuş atamasını temizle
        if (_chordToNote.TryGetValue(chord, out int oldNote))
        {
            if (_noteToChords.TryGetValue(oldNote, out var oldList))
            {
                oldList.Remove(chord);
                if (oldList.Count == 0) _noteToChords.Remove(oldNote);
            }
        }

        // Aynı notaya daha önce atanmış bir tuş varsa değiştir (1-1 temiz görünüm)
        if (_noteToChords.TryGetValue(midiNote, out var existing))
        {
            foreach (var c in existing)
                _chordToNote.Remove(c);
            existing.Clear();
        }
        else
        {
            existing = new List<KeyChord>();
            _noteToChords[midiNote] = existing;
        }

        _chordToNote[chord] = midiNote;
        existing.Add(chord);

        if (notify)
        {
            ActiveProfileName = "Özel Kullanıcı Düzeni";
            BindingsChanged?.Invoke();
        }
    }

    public void UnbindNote(int midiNote)
    {
        if (_noteToChords.TryGetValue(midiNote, out var list))
        {
            foreach (var c in list)
                _chordToNote.Remove(c);
            _noteToChords.Remove(midiNote);
            ActiveProfileName = "Özel Kullanıcı Düzeni";
            BindingsChanged?.Invoke();
        }
    }

    public void ClearAll()
    {
        _chordToNote.Clear();
        _noteToChords.Clear();
        _activePhysicalKeys.Clear();
        ActiveProfileName = "Boş Düzen";
        BindingsChanged?.Invoke();
    }

    public string? GetDisplayLabelForNote(int midiNote)
    {
        if (!_noteToChords.TryGetValue(midiNote, out var list) || list.Count == 0)
            return null;

        var first = list[0];
        return KeyLabelHelper.FormatBinding(first.Key, first.Shift);
    }

    public KeyChord? GetPrimaryChordForNote(int midiNote)
    {
        if (_noteToChords.TryGetValue(midiNote, out var list) && list.Count > 0)
            return list[0];
        return null;
    }

    public bool TryHandleKeyDown(Key key, bool shiftDown, out int midiNote)
    {
        midiNote = -1;
        if (IsModifierOrReserved(key)) return false;

        // Bu fiziksel tuş zaten basılıysa tekrar tetikleme
        if (_activePhysicalKeys.ContainsKey(key))
            return false;

        var exact = new KeyChord(key, shiftDown);
        if (_chordToNote.TryGetValue(exact, out int found))
        {
            _activePhysicalKeys[key] = found;
            midiNote = found;
            return true;
        }

        // Shift basılıyken o tuşun Shift+ varyasyonu tanımlı değilse, düz (Shift=false) atamaya zarifçe düş
        // Böylece aynı elde Shift+Q (C#5) + E (E5) akoru rahatça çalınır
        if (shiftDown && _chordToNote.TryGetValue(new KeyChord(key, false), out int fallback))
        {
            _activePhysicalKeys[key] = fallback;
            midiNote = fallback;
            return true;
        }

        return false;
    }

    public bool TryHandleKeyUp(Key key, out int midiNote)
    {
        if (_activePhysicalKeys.TryGetValue(key, out midiNote))
        {
            _activePhysicalKeys.Remove(key);
            return true;
        }
        midiNote = -1;
        return false;
    }

    public List<int> ReleaseAllActivePhysicalKeys()
    {
        var notes = _activePhysicalKeys.Values.Distinct().ToList();
        _activePhysicalKeys.Clear();
        return notes;
    }

    public void ApplyPreset(KeyMapPresetType preset, int startOctave = 3)
    {
        _chordToNote.Clear();
        _noteToChords.Clear();
        _activePhysicalKeys.Clear();

        int baseOct = Math.Clamp(startOctave, 1, 5);
        int oct0 = (baseOct + 1) * 12;     // Örn. C3 = 48
        int oct1 = (baseOct + 2) * 12;     // Örn. C4 = 60
        int oct2 = (baseOct + 3) * 12;     // Örn. C5 = 72

        int[] whiteOffsets = { 0, 2, 4, 5, 7, 9, 11 };

        if (preset == KeyMapPresetType.Ergonomic3OctaveShiftSharps)
        {
            ActiveProfileName = $"3 Oktav Ergonomik ({baseOct}-{baseOct + 1}-{baseOct + 2} + Shift Diyez)";
            BindOctaveRowWithShiftSharps(oct0, new[] { Key.Z, Key.X, Key.C, Key.V, Key.B, Key.N, Key.M }, whiteOffsets);
            BindOctaveRowWithShiftSharps(oct1, new[] { Key.A, Key.S, Key.D, Key.F, Key.G, Key.H, Key.J }, whiteOffsets);
            BindOctaveRowWithShiftSharps(oct2, new[] { Key.Q, Key.W, Key.E, Key.R, Key.T, Key.Y, Key.U }, whiteOffsets);
        }
        else if (preset == KeyMapPresetType.VirtualPianoNumbersShift)
        {
            ActiveProfileName = $"Virtual Piano (1-7 / Q-U / A-J + Shift Diyez)";
            BindOctaveRowWithShiftSharps(oct0, new[] { Key.D1, Key.D2, Key.D3, Key.D4, Key.D5, Key.D6, Key.D7 }, whiteOffsets);
            BindOctaveRowWithShiftSharps(oct1, new[] { Key.Q, Key.W, Key.E, Key.R, Key.T, Key.Y, Key.U }, whiteOffsets);
            BindOctaveRowWithShiftSharps(oct2, new[] { Key.A, Key.S, Key.D, Key.F, Key.G, Key.H, Key.J }, whiteOffsets);
        }
        else // ChromaticDawDirect (Shiftsiz, her nota tek tuş — 3 oktav 36 nota!)
        {
            ActiveProfileName = $"Tek Tuş DAW Düzeni ({baseOct}-{baseOct + 1}-{baseOct + 2} Shiftsiz)";

            Key[] row0 = { Key.Z, Key.S, Key.X, Key.D, Key.C, Key.V, Key.G, Key.B, Key.H, Key.N, Key.J, Key.M };
            Key[] row1 = { Key.Q, Key.D2, Key.W, Key.D3, Key.E, Key.R, Key.D5, Key.T, Key.D6, Key.Y, Key.D7, Key.U };
            Key[] row2 =
            {
                Key.I, Key.D9, Key.O, Key.D0, Key.P,
                Key.OemOpenBrackets, Key.OemMinus, Key.Oem6, Key.K, Key.L, Key.Oem1, Key.Oem7
            };

            for (int i = 0; i < 12; i++) BindKey(oct0 + i, row0[i], false, notify: false);
            for (int i = 0; i < 12; i++) BindKey(oct1 + i, row1[i], false, notify: false);
            for (int i = 0; i < 12; i++) BindKey(oct2 + i, row2[i], false, notify: false);
        }

        BindingsChanged?.Invoke();
    }

    private void BindOctaveRowWithShiftSharps(int octaveC, Key[] sevenKeys, int[] whiteOffsets)
    {
        // Beyaz tuşlar (Do, Re, Mi, Fa, Sol, La, Si)
        for (int i = 0; i < 7; i++)
        {
            int note = octaveC + whiteOffsets[i];
            if (note <= 108)
                BindKey(note, sevenKeys[i], false, notify: false);

            // Diyezler: C#, D#, F#, G#, A# (index 0, 1, 3, 4, 5)
            if (i is 0 or 1 or 3 or 4 or 5)
            {
                int sharpNote = note + 1;
                if (sharpNote <= 108)
                    BindKey(sharpNote, sevenKeys[i], true, notify: false);
            }
        }
    }

    public List<KeyBindingEntry> ExportBindings()
    {
        var list = new List<KeyBindingEntry>();
        foreach (var kv in _chordToNote.OrderBy(k => k.Value))
        {
            list.Add(new KeyBindingEntry
            {
                KeyName = kv.Key.Key.ToString(),
                Shift = kv.Key.Shift,
                MidiNote = kv.Value
            });
        }
        return list;
    }

    public void ImportBindings(IEnumerable<KeyBindingEntry> entries, string profileName)
    {
        _chordToNote.Clear();
        _noteToChords.Clear();
        _activePhysicalKeys.Clear();

        foreach (var e in entries)
        {
            if (Enum.TryParse<Key>(e.KeyName, out var key))
                BindKey(e.MidiNote, key, e.Shift, notify: false);
        }

        ActiveProfileName = string.IsNullOrWhiteSpace(profileName) ? "Özel Düzen" : profileName;
        BindingsChanged?.Invoke();
    }
}
