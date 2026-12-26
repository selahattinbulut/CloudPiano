using System;
using System.Collections.Generic;

namespace CloudPiano.Models;

public enum PianoTheme
{
    ClassicGrand,   // Piyano siyahı lake, kırmızı kadife keçe, sıcak altın/amber
    ModernNeon      // Koyu mat karbon, cam efektleri, cyan/mor neon ışıklar
}

public enum NotationMode
{
    International,  // C4, C#4, D4...
    SolfegeTurkish  // Do4, Do#4, Re4...
}

public enum BuiltInVoicePreset
{
    ConcertGrand,
    FeltCinematic,
    BrightStageGrand,
    RhodesElectric,
    WarmUpright,
    CelestaGlass,
    SoundFontCustom
}

public enum ReverbPreset
{
    Off,
    StudioRoom,
    ConcertHall,
    Cathedral
}

public enum VelocityCurve
{
    Soft,
    Normal,
    Hard
}

public enum VisualizerMode
{
    RisingFreePlay,   // Çaldıkça tuşlardan yukarı doğru yükselen ışıklı notalar
    FallingPractice,  // Yukarıdan tuşlara doğru düşen MIDI/Pratik notaları
    CompactStudio     // Konsol & Spektrum odaklı kompakt mod
}

public enum KeyMapPresetType
{
    Ergonomic3OctaveShiftSharps, // Z-M (Oktav 3), A-J (Oktav 4), Q-U (Oktav 5) + Shift = Diyez
    VirtualPianoNumbersShift,    // 1-7 (Oktav 3), Q-U (Oktav 4), A-J (Oktav 5) + Shift = Diyez
    ChromaticDawDirect           // Tek tuşla beyaz + siyah (Z S X D C... / Q 2 W 3 E...)
}

public sealed class KeyboardRangeConfig
{
    /// <summary>İlk beyaz tuşun başlangıç oktavı (varsayılan: 3 -> C3).</summary>
    public int StartOctave { get; set; } = 3;

    /// <summary>Ekranda görünen beyaz tuş sayısı (varsayılan: 21 -> Oktav 3, 4, 5).</summary>
    public int WhiteKeyCount { get; set; } = 21;

    /// <summary>True ise 88 tuşlu tam piyano (A0-C8) kullanılır.</summary>
    public bool Full88Mode { get; set; } = false;

    /// <summary>Diyez (siyah) tuşların gösterilip çalınabilir olması (varsayılan: true).</summary>
    public bool ShowSharps { get; set; } = true;
}

public sealed class KeyBindingEntry
{
    public string KeyName { get; set; } = string.Empty; // WPF System.Windows.Input.Key adı
    public bool Shift { get; set; }
    public int MidiNote { get; set; }
}

public sealed class CustomKeyMapProfile
{
    public string Name { get; set; } = "Özel Düzen";
    public List<KeyBindingEntry> Bindings { get; set; } = new();
}

public sealed class AppSettings
{
    public PianoTheme Theme { get; set; } = PianoTheme.ClassicGrand;
    public NotationMode Notation { get; set; } = NotationMode.International;
    public VisualizerMode Visualizer { get; set; } = VisualizerMode.RisingFreePlay;
    public BuiltInVoicePreset VoicePreset { get; set; } = BuiltInVoicePreset.ConcertGrand;
    public ReverbPreset ReverbPreset { get; set; } = ReverbPreset.ConcertHall;
    public VelocityCurve VelocityCurve { get; set; } = VelocityCurve.Normal;

    public KeyboardRangeConfig Range { get; set; } = new();

    public bool ShowNoteLabels { get; set; } = true;
    public bool ShowKeyBindings { get; set; } = true;
    public bool EnableParticles { get; set; } = true;

    public double MasterVolume { get; set; } = 0.85;
    public double ReverbMix { get; set; } = 0.28;
    public double EqBassDb { get; set; } = 1.0;
    public double EqMidDb { get; set; } = 0.0;
    public double EqTrebleDb { get; set; } = 1.0;
    public double Brilliance { get; set; } = 0.60;
    public int TransposeSemitones { get; set; } = 0;
    public double TuningA4Hz { get; set; } = 440.0;
    public int DefaultPcVelocity { get; set; } = 102;

    public string ScaleName { get; set; } = "Yok";
    public int ScaleRootPitchClass { get; set; } = 0; // 0 = C

    public string? LastSoundFontPath { get; set; }
    public int LastSoundFontPresetIndex { get; set; } = 0;

    public string ActiveKeyMapProfileName { get; set; } = "3 Oktav Ergonomik (3-4-5 + Diyez)";
    public List<KeyBindingEntry> ActiveKeyBindings { get; set; } = new();
    public List<CustomKeyMapProfile> SavedProfiles { get; set; } = new();
}

public readonly record struct MidiNoteEvent(
    int MidiNote,
    int Velocity,
    bool IsNoteOn,
    int HandChannel, // 0 = Sağ/Varsayılan, 1 = Sol
    DateTime TimestampUtc);

public sealed class SongNoteItem
{
    public int MidiNote { get; init; }
    public double StartSeconds { get; init; }
    public double DurationSeconds { get; init; }
    public int Velocity { get; init; } = 96;
    public int Hand { get; init; } = 0; // 0 = Sağ El, 1 = Sol El
    public double EndSeconds => StartSeconds + DurationSeconds;
}

public sealed class PianoSong
{
    public string Title { get; init; } = string.Empty;
    public string Composer { get; init; } = string.Empty;
    public double Bpm { get; init; } = 100.0;
    public double TotalDurationSeconds { get; init; }
    public List<SongNoteItem> Notes { get; init; } = new();
}
