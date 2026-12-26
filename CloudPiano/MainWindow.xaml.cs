using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using CloudPiano.Audio;
using CloudPiano.Input;
using CloudPiano.Models;
using CloudPiano.Services;
using CloudPiano.Views;
using Microsoft.Win32;

namespace CloudPiano;

public partial class MainWindow : Window
{
    private readonly PianoAudioService _audio = new();
    private readonly KeyMappingService _keyMapping = new();
    private readonly HardwareMidiService _hardwareMidi = new();
    private readonly MidiPlayerService _midiPlayer = new();
    private readonly AppSettings _settings;

    private readonly HashSet<int> _currentlyPressedNotes = new();
    private readonly Stopwatch _frameClock = Stopwatch.StartNew();
    private double _lastFrameSeconds;

    private bool _isInitializing = true;
    private bool _isKeyMapMode;
    private int? _keyMapTargetMidiNote;
    private bool _sustainHeldBySpace;
    private bool _sustainToggledByUi;
    private bool _sustainHeldByMidi;
    private bool _isUserSeekingMidi;

    // Sıfır per-frame WPF kaynak/string baskısı için önbellekler
    private int _metroBeatFlashFrames;
    private bool _metroBeatIsAccent;
    private int _lastMetroLedState = -1; // 0=off, 1=normal, 2=accent
    private int _lastPolyphony = -1;
    private int _lastRecSecond = -1;
    private string _lastChordText = "—";
    private string _lastNotesText = string.Empty;

    private Brush _cachedAccentHoverBrush = Brushes.Gold;
    private Brush _cachedSuccessBrush = Brushes.LimeGreen;
    private Brush _cachedBorderSubtleBrush = Brushes.DimGray;

    private readonly record struct RangePresetItem(string Label, int WhiteKeys, bool Full88);
    private readonly List<RangePresetItem> _rangePresets = new()
    {
        new("14 Beyaz (2 Oktav)", 14, false),
        new("21 Beyaz (3 Oktav: 3-4-5)", 21, false),
        new("28 Beyaz (4 Oktav)", 28, false),
        new("35 Beyaz (5 Oktav / 61 Tuş)", 35, false),
        new("Tam 88 Tuş (A0 – C8)", 52, true)
    };

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    public MainWindow()
    {
        InitializeComponent();
        _settings = SettingsStore.Load();

        SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            int dark = 1;
            DwmSetWindowAttribute(hwnd, 20, ref dark, sizeof(int));
        };

        InitializeControls();
        WireServices();
        ApplyAllSettingsToEngineAndUi();

        _audio.Start();
        TxtAudioBackend.Text = _audio.AudioBackendName;

        _lastFrameSeconds = _frameClock.Elapsed.TotalSeconds;
        CompositionTarget.Rendering += OnCompositionRendering;
        _isInitializing = false;
    }

    private void RefreshCachedThemeBrushes()
    {
        _cachedAccentHoverBrush = (Brush)FindResource("AccentHoverBrush");
        _cachedSuccessBrush = (Brush)FindResource("SuccessBrush");
        _cachedBorderSubtleBrush = (Brush)FindResource("BorderSubtleBrush");
        _lastMetroLedState = -1;
    }

    private void InitializeControls()
    {
        CmbVoicePreset.ItemsSource = new[]
        {
            "Concert Grand (Kuyruklu)",
            "Felt / Sinematik Piyano",
            "Bright Stage Grand",
            "Rhodes Elektrik Piyano",
            "Warm Studio Upright",
            "Celesta / Cam Piyano",
            "SoundFont (.sf2)"
        };

        CmbRangePreset.ItemsSource = _rangePresets.Select(p => p.Label).ToList();

        CmbReverbPreset.ItemsSource = new[]
        {
            "Yankı: Kapalı",
            "Stüdyo Odası",
            "Konser Salonu",
            "Katedral"
        };

        CmbTimeSig.ItemsSource = new[] { "4/4", "3/4", "2/4", "6/8", "7/8", "9/8" };
        CmbTimeSig.SelectedIndex = 0;

        CmbScaleRoot.ItemsSource = Enumerable.Range(0, 12)
            .Select(pc => MusicTheory.GetPitchClassName(pc, _settings.Notation)).ToList();
        CmbScaleType.ItemsSource = MusicTheory.Scales.Select(s => s.Name).ToList();

        RefreshSongsCombo();

        if (_settings.ActiveKeyBindings.Count > 0)
            _keyMapping.ImportBindings(_settings.ActiveKeyBindings, _settings.ActiveKeyMapProfileName);
        else
            _keyMapping.ApplyPreset(KeyMapPresetType.Ergonomic3OctaveShiftSharps, _settings.Range.StartOctave);

        if (!string.IsNullOrWhiteSpace(_settings.LastSoundFontPath) && File.Exists(_settings.LastSoundFontPath))
        {
            if (_audio.SoundFont.LoadSoundFont(_settings.LastSoundFontPath, out _))
                PopulateSoundFontPresets(_settings.LastSoundFontPresetIndex);
        }

        RefreshMidiDevicesList();
    }

    private void WireServices()
    {
        PianoKeyboard.SetBindingLabelProvider(midi => _keyMapping.GetDisplayLabelForNote(midi));
        PianoKeyboard.KeyLayoutChanged += () => Waterfall.BindKeyLayout(PianoKeyboard.NormalizedLayout);
        Waterfall.BindKeyLayout(PianoKeyboard.NormalizedLayout);
        StudioMeter.AttachMasterRack(_audio.MasterRack);

        PianoKeyboard.UserNoteOn += (midi, vel) => TriggerNoteOn(midi, vel, hand: 0, fromUser: true);
        PianoKeyboard.UserNoteOff += midi => TriggerNoteOff(midi);

        PianoKeyboard.KeyMapTargetSelected += midi =>
        {
            if (!_isKeyMapMode)
            {
                _isKeyMapMode = true;
                BtnKeyMapMode.IsChecked = true;
                KeyMapBanner.Visibility = Visibility.Visible;
            }
            _keyMapTargetMidiNote = midi;
            PianoKeyboard.SetKeyMapMode(true, midi);
            string noteName = MusicTheory.GetNoteName(midi, _settings.Notation);
            TxtKeyMapPrompt.Text = $"[{noteName}] seçildi — Şimdi klavyenden atamak istediğin tuşa bas (Shift+Tuş geçerli • Sağ tık: sil • ESC: iptal)";
        };

        PianoKeyboard.KeyMapClearRequested += midi =>
        {
            _keyMapping.UnbindNote(midi);
            string noteName = MusicTheory.GetNoteName(midi, _settings.Notation);
            TxtKeyMapPrompt.Text = $"[{noteName}] tuş ataması temizlendi. Başka bir tuşa tıklayabilirsin.";
        };

        _keyMapping.BindingsChanged += () =>
        {
            TxtActiveProfile.Text = $"Düzen: {_keyMapping.ActiveProfileName}";
            PianoKeyboard.InvalidateStaticCache();
            SaveSettingsNow();
        };

        _audio.Synth.BeatTicked += beatIndex =>
        {
            _metroBeatIsAccent = beatIndex == 0;
            _metroBeatFlashFrames = 5;
        };

        _hardwareMidi.NoteOnReceived += (midi, vel) =>
            Dispatcher.BeginInvoke(() => TriggerNoteOn(midi, vel, hand: midi < 60 ? 1 : 0, fromUser: true));
        _hardwareMidi.NoteOffReceived += midi =>
            Dispatcher.BeginInvoke(() => TriggerNoteOff(midi));
        _hardwareMidi.SustainPedalChanged += down =>
            Dispatcher.BeginInvoke(() => { _sustainHeldByMidi = down; UpdateSustainState(); });
        _hardwareMidi.SoftPedalChanged += down =>
            Dispatcher.BeginInvoke(() => { BtnSoftPedal.IsChecked = down; ApplySoftPedal(down); });
        _hardwareMidi.SostenutoPedalChanged += down =>
            Dispatcher.BeginInvoke(() => _audio.SetSostenuto(down));

        _midiPlayer.SongNoteOn += (midi, vel, hand) => TriggerNoteOn(midi, vel, hand, fromUser: false);
        _midiPlayer.SongNoteOff += (midi, _) => TriggerNoteOff(midi);
        _midiPlayer.PlaybackStopped += () =>
        {
            BtnMidiPlayPause.Content = "▶ Çal";
            PianoKeyboard.SetWaitTargetNotes(Array.Empty<int>());
        };
    }

    private void ApplyAllSettingsToEngineAndUi()
    {
        App.ApplyWpfTheme(_settings.Theme);
        RefreshCachedThemeBrushes();
        BtnThemeToggle.Content = _settings.Theme == PianoTheme.ClassicGrand
            ? "Tema: Klasik Altın"
            : "Tema: Modern Neon";

        CmbVoicePreset.SelectedIndex = (int)_settings.VoicePreset;
        if (_settings.VoicePreset == BuiltInVoicePreset.SoundFontCustom && !_audio.SoundFont.IsLoaded)
        {
            _settings.VoicePreset = BuiltInVoicePreset.ConcertGrand;
            CmbVoicePreset.SelectedIndex = 0;
        }
        _audio.SetVoicePreset(_settings.VoicePreset);

        SldVolume.Value = _settings.MasterVolume;
        SldReverbMix.Value = _settings.ReverbMix;
        SldBass.Value = _settings.EqBassDb;
        SldTreble.Value = _settings.EqTrebleDb;
        SldBrilliance.Value = _settings.Brilliance;
        CmbReverbPreset.SelectedIndex = (int)_settings.ReverbPreset;
        TxtTranspose.Text = _settings.TransposeSemitones > 0
            ? $"+{_settings.TransposeSemitones}"
            : _settings.TransposeSemitones.ToString();
        BtnTuningToggle.Content = $"{Math.Round(_settings.TuningA4Hz)} Hz";

        _audio.MasterRack.SetMasterVolume((float)_settings.MasterVolume);
        _audio.MasterRack.UpdateReverb(_settings.ReverbPreset, (float)_settings.ReverbMix);
        _audio.MasterRack.UpdateEq((float)_settings.EqBassDb, (float)_settings.EqMidDb, (float)_settings.EqTrebleDb);
        _audio.MasterRack.UpdateBrilliance((float)_settings.Brilliance);
        _audio.SetTranspose(_settings.TransposeSemitones);
        _audio.Synth.SetTuningA4(_settings.TuningA4Hz);

        SyncRangeControlsUi();

        BtnShowSharps.IsChecked = _settings.Range.ShowSharps;
        BtnNotationTurkish.IsChecked = _settings.Notation == NotationMode.SolfegeTurkish;
        BtnShowLabels.IsChecked = _settings.ShowNoteLabels;
        BtnShowBindings.IsChecked = _settings.ShowKeyBindings;
        BtnParticles.IsChecked = _settings.EnableParticles;

        CmbScaleRoot.SelectedIndex = Math.Clamp(_settings.ScaleRootPitchClass, 0, 11);
        int scaleIdx = MusicTheory.Scales.ToList().FindIndex(s => s.Name == _settings.ScaleName);
        CmbScaleType.SelectedIndex = scaleIdx >= 0 ? scaleIdx : 0;

        ApplyVisualizerMode(_settings.Visualizer);
        RefreshRenderers();
        TxtActiveProfile.Text = $"Düzen: {_keyMapping.ActiveProfileName}";
    }

    private void SyncRangeControlsUi()
    {
        bool prev = _isInitializing;
        _isInitializing = true;

        int presetIdx = _settings.Range.Full88Mode
            ? 4
            : _rangePresets.FindIndex(p => !p.Full88 && p.WhiteKeys == _settings.Range.WhiteKeyCount);
        CmbRangePreset.SelectedIndex = presetIdx >= 0 ? presetIdx : 1;

        TxtWhiteCountBadge.Text = _settings.Range.Full88Mode ? "88" : _settings.Range.WhiteKeyCount.ToString();
        TxtStartOctave.Text = _settings.Range.Full88Mode ? "A0" : _settings.Range.StartOctave.ToString();

        var (_, _, summary) = MusicTheory.DescribeRange(_settings.Range, _settings.Notation);
        TxtRangeSummary.Text = summary;

        _isInitializing = prev;
    }

    private void RefreshRenderers()
    {
        PianoKeyboard.ApplySettings(
            _settings.Theme,
            _settings.Notation,
            _settings.Range,
            _settings.ShowNoteLabels,
            _settings.ShowKeyBindings);

        PianoKeyboard.SetScaleGuide(_settings.ScaleName, _settings.ScaleRootPitchClass);

        Waterfall.ApplySettings(
            _settings.Theme,
            _settings.Notation,
            _settings.Visualizer,
            _settings.EnableParticles,
            _settings.ShowNoteLabels);

        StudioMeter.SetTheme(_settings.Theme);
        SyncRangeControlsUi();
    }

    private void ApplyVisualizerMode(VisualizerMode mode)
    {
        _settings.Visualizer = mode;
        BtnModeRising.IsChecked = mode == VisualizerMode.RisingFreePlay;
        BtnModeFalling.IsChecked = mode == VisualizerMode.FallingPractice;
        BtnModeCompact.IsChecked = mode == VisualizerMode.CompactStudio;

        MidiPracticeBar.Visibility = mode == VisualizerMode.FallingPractice || _midiPlayer.IsPlaying
            ? Visibility.Visible
            : Visibility.Collapsed;

        if (mode == VisualizerMode.CompactStudio)
        {
            WaterfallContainer.Visibility = Visibility.Collapsed;
            WaterfallRow.Height = new GridLength(0);
            KeyboardRow.Height = new GridLength(1, GridUnitType.Star);
        }
        else
        {
            WaterfallContainer.Visibility = Visibility.Visible;
            WaterfallRow.Height = new GridLength(1, GridUnitType.Star);
            KeyboardRow.Height = new GridLength(258);
        }

        Waterfall.ApplySettings(_settings.Theme, _settings.Notation, mode, _settings.EnableParticles, _settings.ShowNoteLabels);
    }

    // ==================== DENGELENMİŞ 60 FPS RENDER & MIDI DÖNGÜSÜ ====================
    private void OnCompositionRendering(object? sender, EventArgs e)
    {
        double now = _frameClock.Elapsed.TotalSeconds;
        double elapsed = now - _lastFrameSeconds;

        // 144Hz/240Hz monitörlerde UI iş parçacığını boğmamak için 60 FPS dengeli adım (~16 ms)
        if (elapsed < 0.0152)
            return;

        _lastFrameSeconds = now;
        float dt = (float)Math.Clamp(elapsed, 0.004, 0.05);

        if (_midiPlayer.IsPlaying)
        {
            _midiPlayer.Tick(dt);
            Waterfall.SetSongState(_midiPlayer.CurrentSong, _midiPlayer.CurrentTimeSeconds, _midiPlayer.IsWaitingForUser);
            PianoKeyboard.SetWaitTargetNotes(_midiPlayer.WaitingExpectedNotes);

            if (!_isUserSeekingMidi && _midiPlayer.CurrentSong != null && _midiPlayer.CurrentSong.TotalDurationSeconds > 0)
            {
                SldMidiSeek.Value = (_midiPlayer.CurrentTimeSeconds / _midiPlayer.CurrentSong.TotalDurationSeconds) * 100.0;
                TxtMidiTime.Text = $"{FormatTime(_midiPlayer.CurrentTimeSeconds)} / {FormatTime(_midiPlayer.CurrentSong.TotalDurationSeconds)}";
            }
        }
        else if (_settings.Visualizer == VisualizerMode.FallingPractice)
        {
            Waterfall.SetSongState(_midiPlayer.CurrentSong, _midiPlayer.CurrentTimeSeconds, false);
        }

        PianoKeyboard.StepAnimation(dt);
        if (WaterfallContainer.Visibility == Visibility.Visible)
            Waterfall.StepAnimation(dt);
        StudioMeter.RefreshFrame();

        // Yalnızca değer değiştiğinde WPF metinlerini güncelle (sıfır gereksiz layout)
        int poly = _audio.ActivePolyphony;
        if (poly != _lastPolyphony)
        {
            _lastPolyphony = poly;
            TxtPolyphony.Text = $"POLİFONİ: {poly}";
        }

        if (_audio.Recorder.IsRecording)
        {
            int sec = (int)_audio.Recorder.RecordedDurationSeconds;
            if (sec != _lastRecSecond)
            {
                _lastRecSecond = sec;
                TxtLedRec.Text = $"● REC {FormatTime(sec)}";
            }
        }

        int targetLedState = _metroBeatFlashFrames > 0 ? (_metroBeatIsAccent ? 2 : 1) : 0;
        if (_metroBeatFlashFrames > 0) _metroBeatFlashFrames--;

        if (targetLedState != _lastMetroLedState)
        {
            _lastMetroLedState = targetLedState;
            MetroBeatLed.Fill = targetLedState switch
            {
                2 => _cachedAccentHoverBrush,
                1 => _cachedSuccessBrush,
                _ => _cachedBorderSubtleBrush
            };
        }
    }

    // ==================== SES-ÖNCELİKLİ ANINDA NOTA TETİKLEME ====================
    private void TriggerNoteOn(int midiNote, int velocity, int hand, bool fromUser)
    {
        if (midiNote < 0 || midiNote > 127) return;

        // 1) Önce kilitsiz ses kuyruğuna gönder (~20 nanosaniye -> sıfır gecikme!)
        _audio.NoteOn(midiNote, velocity);

        // 2) Görsel durumu anında işaretle (sonraki 60 FPS karede toplu çizilir)
        _currentlyPressedNotes.Add(midiNote);
        PianoKeyboard.SetNoteVisualState(midiNote, true, velocity, hand);
        Waterfall.NotifyNoteOn(midiNote, velocity, hand);

        if (fromUser && _midiPlayer.IsWaitingForUser)
            _midiPlayer.NotifyUserPlayedNote(midiNote);

        UpdateChordDisplay();
    }

    private void TriggerNoteOff(int midiNote)
    {
        if (midiNote < 0 || midiNote > 127) return;

        _audio.NoteOff(midiNote);
        _currentlyPressedNotes.Remove(midiNote);
        PianoKeyboard.SetNoteVisualState(midiNote, false);
        Waterfall.NotifyNoteOff(midiNote);
        UpdateChordDisplay();
    }

    private void UpdateChordDisplay()
    {
        var (chord, notesText) = MusicTheory.DetectChord(_currentlyPressedNotes, _settings.Notation);
        if (chord != _lastChordText)
        {
            _lastChordText = chord;
            TxtChordName.Text = chord;
        }
        if (notesText != _lastNotesText)
        {
            _lastNotesText = notesText;
            TxtActiveNotes.Text = notesText;
        }
    }

    // ==================== PC KLAVYE GİRİŞİ & TUŞ ATAMA ====================
    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        Key key = e.Key == Key.System ? e.SystemKey : e.Key;

        if (_isKeyMapMode)
        {
            if (key == Key.Escape)
            {
                ExitKeyMapMode();
                e.Handled = true;
                return;
            }

            if (_keyMapTargetMidiNote.HasValue && !_keyMapping.IsModifierOrReserved(key))
            {
                bool shift = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
                int targetMidi = _keyMapTargetMidiNote.Value;
                _keyMapping.BindKey(targetMidi, key, shift);
                string noteName = MusicTheory.GetNoteName(targetMidi, _settings.Notation);
                string keyDisp = KeyLabelHelper.FormatBinding(key, shift);
                TxtKeyMapPrompt.Text = $"✓ [{noteName}] → [{keyDisp}] olarak atandı! Sıradaki tuşa tıklayabilir veya ESC ile çıkabilirsin.";
                _keyMapTargetMidiNote = null;
                PianoKeyboard.SetKeyMapTarget(null);
                _audio.NoteOn(targetMidi, 88);
                _ = System.Threading.Tasks.Task.Delay(240).ContinueWith(_ => _audio.NoteOff(targetMidi));
                e.Handled = true;
                return;
            }

            if (key != Key.LeftShift && key != Key.RightShift)
                e.Handled = true;
            return;
        }

        if (key == Key.Space)
        {
            if (!_sustainHeldBySpace)
            {
                _sustainHeldBySpace = true;
                UpdateSustainState();
            }
            e.Handled = true;
            return;
        }

        if (key == Key.Left && !_settings.Range.Full88Mode && !e.IsRepeat)
        {
            ShiftStartOctave(-1);
            e.Handled = true;
            return;
        }
        if (key == Key.Right && !_settings.Range.Full88Mode && !e.IsRepeat)
        {
            ShiftStartOctave(1);
            e.Handled = true;
            return;
        }

        if (e.IsRepeat)
        {
            e.Handled = true;
            return;
        }

        bool shiftDown = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
        if (_keyMapping.TryHandleKeyDown(key, shiftDown, out int midiNote))
        {
            if (!_settings.Range.ShowSharps && MusicTheory.IsBlackKey(midiNote))
            {
                e.Handled = true;
                return;
            }
            TriggerNoteOn(midiNote, _settings.DefaultPcVelocity, hand: midiNote < 60 ? 1 : 0, fromUser: true);
            e.Handled = true;
        }
    }

    private void Window_PreviewKeyUp(object sender, KeyEventArgs e)
    {
        Key key = e.Key == Key.System ? e.SystemKey : e.Key;

        if (key == Key.Space)
        {
            _sustainHeldBySpace = false;
            UpdateSustainState();
            e.Handled = true;
            return;
        }

        if (_keyMapping.TryHandleKeyUp(key, out int midiNote))
        {
            TriggerNoteOff(midiNote);
            e.Handled = true;
        }
    }

    private void Window_Deactivated(object? sender, EventArgs e)
    {
        foreach (int n in _keyMapping.ReleaseAllActivePhysicalKeys())
            TriggerNoteOff(n);
        _sustainHeldBySpace = false;
        UpdateSustainState();
    }

    private void UpdateSustainState()
    {
        bool active = _sustainHeldBySpace || _sustainToggledByUi || _sustainHeldByMidi;
        _audio.SetSustain(active);
        PianoKeyboard.SetSustainActive(active);
        Waterfall.SetSustainActive(active);

        BtnSustainPedal.IsChecked = active;
        LedSustain.Background = active ? (Brush)FindResource("AccentSoftBrush") : (Brush)FindResource("BgCardAltBrush");
        LedSustain.BorderBrush = active ? (Brush)FindResource("AccentBrush") : (Brush)FindResource("BorderSubtleBrush");
        TxtLedSustain.Foreground = active ? (Brush)FindResource("AccentHoverBrush") : (Brush)FindResource("TextMutedBrush");
    }

    private void ApplySoftPedal(bool active)
    {
        _audio.SetSoftPedal(active);
        LedSoft.Background = active ? (Brush)FindResource("AccentSoftBrush") : (Brush)FindResource("BgCardAltBrush");
        LedSoft.BorderBrush = active ? (Brush)FindResource("AccentBrush") : (Brush)FindResource("BorderSubtleBrush");
        TxtLedSoft.Foreground = active ? (Brush)FindResource("AccentHoverBrush") : (Brush)FindResource("TextMutedBrush");
    }

    // ==================== KULLANICI ARAYÜZÜ OLAYLARI ====================
    private void CmbVoicePreset_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isInitializing || CmbVoicePreset.SelectedIndex < 0) return;
        var preset = (BuiltInVoicePreset)CmbVoicePreset.SelectedIndex;
        if (preset == BuiltInVoicePreset.SoundFontCustom && !_audio.SoundFont.IsLoaded)
        {
            BtnLoadSf2_Click(sender, e);
            return;
        }
        _settings.VoicePreset = preset;
        _audio.SetVoicePreset(preset);
        SaveSettingsNow();
    }

    private void BtnLoadSf2_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = "SoundFont (.sf2) Ses Bankası Seç",
            Filter = "SoundFont Dosyaları (*.sf2)|*.sf2|Tüm Dosyalar (*.*)|*.*"
        };
        if (dlg.ShowDialog(this) == true)
            LoadSoundFontFromPath(dlg.FileName);
    }

    private void LoadSoundFontFromPath(string path)
    {
        if (_audio.SoundFont.LoadSoundFont(path, out string err))
        {
            _settings.LastSoundFontPath = path;
            _settings.LastSoundFontPresetIndex = 0;
            _settings.VoicePreset = BuiltInVoicePreset.SoundFontCustom;
            PopulateSoundFontPresets(0);
            _isInitializing = true;
            CmbVoicePreset.SelectedIndex = (int)BuiltInVoicePreset.SoundFontCustom;
            _isInitializing = false;
            _audio.SetVoicePreset(BuiltInVoicePreset.SoundFontCustom);
            TxtAudioBackend.Text = $"SF2: {_audio.SoundFont.LoadedFileName}";
            SaveSettingsNow();
        }
        else
        {
            MessageBox.Show(this, $"SoundFont yüklenemedi:\n{err}", "Cloud Piano", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void PopulateSoundFontPresets(int selectedIdx)
    {
        CmbSf2Presets.ItemsSource = _audio.SoundFont.Presets.Select(p => p.DisplayName).ToList();
        CmbSf2Presets.Visibility = _audio.SoundFont.Presets.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (_audio.SoundFont.Presets.Count > 0)
        {
            int idx = Math.Clamp(selectedIdx, 0, _audio.SoundFont.Presets.Count - 1);
            CmbSf2Presets.SelectedIndex = idx;
            _audio.SoundFont.SelectPreset(idx);
        }
    }

    private void CmbSf2Presets_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isInitializing || CmbSf2Presets.SelectedIndex < 0) return;
        _audio.SoundFont.SelectPreset(CmbSf2Presets.SelectedIndex);
        _settings.LastSoundFontPresetIndex = CmbSf2Presets.SelectedIndex;
        SaveSettingsNow();
    }

    private void VisualizerMode_Click(object sender, RoutedEventArgs e)
    {
        if (sender == BtnModeRising) ApplyVisualizerMode(VisualizerMode.RisingFreePlay);
        else if (sender == BtnModeFalling) ApplyVisualizerMode(VisualizerMode.FallingPractice);
        else if (sender == BtnModeCompact) ApplyVisualizerMode(VisualizerMode.CompactStudio);
        SaveSettingsNow();
    }

    private void BtnThemeToggle_Click(object sender, RoutedEventArgs e)
    {
        _settings.Theme = _settings.Theme == PianoTheme.ClassicGrand
            ? PianoTheme.ModernNeon
            : PianoTheme.ClassicGrand;
        App.ApplyWpfTheme(_settings.Theme);
        RefreshCachedThemeBrushes();
        BtnThemeToggle.Content = _settings.Theme == PianoTheme.ClassicGrand
            ? "Tema: Klasik Altın"
            : "Tema: Modern Neon";
        RefreshRenderers();
        SaveSettingsNow();
    }

    private void BtnKeyMapMode_Click(object sender, RoutedEventArgs e)
    {
        _isKeyMapMode = BtnKeyMapMode.IsChecked == true;
        if (_isKeyMapMode)
        {
            KeyMapBanner.Visibility = Visibility.Visible;
            PianoKeyboard.SetKeyMapMode(true, null);
            TxtKeyMapPrompt.Text = "Piyanoda atamak istediğin tuşa tıkla, sonra klavyenden bir tuşa bas (Shift+Tuş desteklenir • Sağ tık: sil • ESC: çık)";
        }
        else
        {
            ExitKeyMapMode();
        }
    }

    private void ExitKeyMapMode_Click(object sender, RoutedEventArgs e) => ExitKeyMapMode();

    private void ExitKeyMapMode()
    {
        _isKeyMapMode = false;
        _keyMapTargetMidiNote = null;
        BtnKeyMapMode.IsChecked = false;
        KeyMapBanner.Visibility = Visibility.Collapsed;
        PianoKeyboard.SetKeyMapMode(false, null);
    }

    private void BtnOpenKeyMapper_Click(object sender, RoutedEventArgs e)
    {
        ExitKeyMapMode();
        var visibleNotes = MusicTheory.BuildVisibleNotes(_settings.Range);
        var dlg = new KeyMapperWindow(_keyMapping, _settings, visibleNotes) { Owner = this };
        dlg.ShowDialog();
        PianoKeyboard.InvalidateStaticCache();
        TxtActiveProfile.Text = $"Düzen: {_keyMapping.ActiveProfileName}";
        SaveSettingsNow();
    }

    private void QuickPresetErgonomic_Click(object sender, RoutedEventArgs e)
        => _keyMapping.ApplyPreset(KeyMapPresetType.Ergonomic3OctaveShiftSharps, _settings.Range.StartOctave);

    private void QuickPresetVirtual_Click(object sender, RoutedEventArgs e)
        => _keyMapping.ApplyPreset(KeyMapPresetType.VirtualPianoNumbersShift, _settings.Range.StartOctave);

    private void QuickPresetDaw_Click(object sender, RoutedEventArgs e)
        => _keyMapping.ApplyPreset(KeyMapPresetType.ChromaticDawDirect, _settings.Range.StartOctave);

    private void CmbRangePreset_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isInitializing || CmbRangePreset.SelectedIndex < 0) return;
        var chosen = _rangePresets[CmbRangePreset.SelectedIndex];
        _settings.Range.Full88Mode = chosen.Full88;
        if (!chosen.Full88)
            _settings.Range.WhiteKeyCount = chosen.WhiteKeys;
        RefreshRenderers();
        SaveSettingsNow();
    }

    private void BtnWhiteCountDown_Click(object sender, RoutedEventArgs e)
    {
        _settings.Range.Full88Mode = false;
        _settings.Range.WhiteKeyCount = Math.Clamp(_settings.Range.WhiteKeyCount - 1, 7, 52);
        RefreshRenderers();
        SaveSettingsNow();
    }

    private void BtnWhiteCountUp_Click(object sender, RoutedEventArgs e)
    {
        _settings.Range.Full88Mode = false;
        _settings.Range.WhiteKeyCount = Math.Clamp(_settings.Range.WhiteKeyCount + 1, 7, 52);
        RefreshRenderers();
        SaveSettingsNow();
    }

    private void BtnOctaveDown_Click(object sender, RoutedEventArgs e) => ShiftStartOctave(-1);
    private void BtnOctaveUp_Click(object sender, RoutedEventArgs e) => ShiftStartOctave(1);

    private void ShiftStartOctave(int delta)
    {
        _settings.Range.Full88Mode = false;
        _settings.Range.StartOctave = Math.Clamp(_settings.Range.StartOctave + delta, 1, 6);
        RefreshRenderers();
        SaveSettingsNow();
    }

    private void DisplayOptions_Changed(object sender, RoutedEventArgs e)
    {
        if (_isInitializing) return;
        _settings.Range.ShowSharps = BtnShowSharps.IsChecked == true;
        _settings.Notation = BtnNotationTurkish.IsChecked == true
            ? NotationMode.SolfegeTurkish
            : NotationMode.International;
        _settings.ShowNoteLabels = BtnShowLabels.IsChecked == true;
        _settings.ShowKeyBindings = BtnShowBindings.IsChecked == true;
        _settings.EnableParticles = BtnParticles.IsChecked == true;

        int prevRoot = CmbScaleRoot.SelectedIndex;
        _isInitializing = true;
        CmbScaleRoot.ItemsSource = Enumerable.Range(0, 12)
            .Select(pc => MusicTheory.GetPitchClassName(pc, _settings.Notation)).ToList();
        CmbScaleRoot.SelectedIndex = Math.Clamp(prevRoot, 0, 11);
        _isInitializing = false;

        RefreshRenderers();
        UpdateChordDisplay();
        SaveSettingsNow();
    }

    private void AudioSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_isInitializing) return;
        _settings.MasterVolume = SldVolume.Value;
        _settings.ReverbMix = SldReverbMix.Value;
        _settings.Brilliance = SldBrilliance.Value;
        _settings.EqBassDb = SldBass.Value;
        _settings.EqTrebleDb = SldTreble.Value;

        _audio.MasterRack.SetMasterVolume((float)_settings.MasterVolume);
        _audio.MasterRack.UpdateReverb(_settings.ReverbPreset, (float)_settings.ReverbMix);
        _audio.MasterRack.UpdateBrilliance((float)_settings.Brilliance);
        _audio.MasterRack.UpdateEq((float)_settings.EqBassDb, (float)_settings.EqMidDb, (float)_settings.EqTrebleDb);
    }

    private void CmbReverbPreset_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isInitializing || CmbReverbPreset.SelectedIndex < 0) return;
        _settings.ReverbPreset = (ReverbPreset)CmbReverbPreset.SelectedIndex;
        _audio.MasterRack.UpdateReverb(_settings.ReverbPreset, (float)_settings.ReverbMix);
        SaveSettingsNow();
    }

    private void BtnTransposeDown_Click(object sender, RoutedEventArgs e) => ChangeTranspose(-1);
    private void BtnTransposeUp_Click(object sender, RoutedEventArgs e) => ChangeTranspose(1);

    private void ChangeTranspose(int delta)
    {
        _settings.TransposeSemitones = Math.Clamp(_settings.TransposeSemitones + delta, -12, 12);
        TxtTranspose.Text = _settings.TransposeSemitones > 0
            ? $"+{_settings.TransposeSemitones}"
            : _settings.TransposeSemitones.ToString();
        _audio.SetTranspose(_settings.TransposeSemitones);
        SaveSettingsNow();
    }

    private void BtnTuningToggle_Click(object sender, RoutedEventArgs e)
    {
        _settings.TuningA4Hz = Math.Abs(_settings.TuningA4Hz - 440.0) < 0.5 ? 432.0 : 440.0;
        BtnTuningToggle.Content = $"{Math.Round(_settings.TuningA4Hz)} Hz";
        _audio.Synth.SetTuningA4(_settings.TuningA4Hz);
        SaveSettingsNow();
    }

    private int _currentBpm = 100;

    private void BtnMetronome_Click(object sender, RoutedEventArgs e) => UpdateMetronome();

    private void BtnBpmDown_Click(object sender, RoutedEventArgs e)
    {
        _currentBpm = Math.Clamp(_currentBpm - 5, 40, 220);
        TxtBpm.Text = $"{_currentBpm} BPM";
        UpdateMetronome();
    }

    private void BtnBpmUp_Click(object sender, RoutedEventArgs e)
    {
        _currentBpm = Math.Clamp(_currentBpm + 5, 40, 220);
        TxtBpm.Text = $"{_currentBpm} BPM";
        UpdateMetronome();
    }

    private void CmbTimeSig_SelectionChanged(object sender, SelectionChangedEventArgs e) => UpdateMetronome();

    private void UpdateMetronome()
    {
        if (_isInitializing) return;
        int beats = CmbTimeSig.SelectedIndex switch
        {
            1 => 3,
            2 => 2,
            3 => 6,
            4 => 7,
            5 => 9,
            _ => 4
        };
        _audio.Synth.SetMetronome(BtnMetronome.IsChecked == true, _currentBpm, beats);
    }

    private void ScaleGuide_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_isInitializing || CmbScaleRoot.SelectedIndex < 0 || CmbScaleType.SelectedIndex < 0) return;
        _settings.ScaleRootPitchClass = CmbScaleRoot.SelectedIndex;
        _settings.ScaleName = MusicTheory.Scales[CmbScaleType.SelectedIndex].Name;
        PianoKeyboard.SetScaleGuide(_settings.ScaleName, _settings.ScaleRootPitchClass);
        SaveSettingsNow();
    }

    private void BtnRecord_Click(object sender, RoutedEventArgs e)
    {
        if (BtnRecord.IsChecked == true)
        {
            _lastRecSecond = -1;
            _audio.Recorder.StartRecording(_audio.SampleRate);
            BtnRecord.Content = "■ Durdur";
            LedRec.Visibility = Visibility.Visible;
            BtnReplayRec.IsEnabled = false;
            BtnExportWav.IsEnabled = false;
            BtnExportMid.IsEnabled = false;
        }
        else
        {
            _audio.Recorder.StopRecording();
            BtnRecord.Content = "● Kaydet";
            LedRec.Visibility = Visibility.Collapsed;
            bool hasRec = _audio.Recorder.HasRecording;
            BtnReplayRec.IsEnabled = hasRec;
            BtnExportWav.IsEnabled = hasRec;
            BtnExportMid.IsEnabled = hasRec;
        }
    }

    private void BtnReplayRec_Click(object sender, RoutedEventArgs e)
    {
        var evs = _audio.Recorder.GetRecordedMidiEvents();
        if (_midiPlayer.LoadFromRecording(evs))
        {
            ApplyVisualizerMode(VisualizerMode.FallingPractice);
            _midiPlayer.Play();
            BtnMidiPlayPause.Content = "⏸ Duraklat";
        }
    }

    private void BtnExportWav_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new SaveFileDialog
        {
            Title = "Stüdyo Ses Kaydını Dışa Aktar (WAV)",
            Filter = "WAV Ses Dosyası (*.wav)|*.wav",
            FileName = $"CloudPiano_{DateTime.Now:yyyyMMdd_HHmm}.wav"
        };
        if (dlg.ShowDialog(this) == true)
        {
            _audio.Recorder.ExportWav(dlg.FileName);
            MessageBox.Show(this, $"WAV kaydı başarıyla dışa aktarıldı:\n{dlg.FileName}", "Cloud Piano", MessageBoxButton.OK, MessageBoxImage.Information);
        }
    }

    private void BtnExportMid_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new SaveFileDialog
        {
            Title = "MIDI Kaydını Dışa Aktar (.mid)",
            Filter = "MIDI Dosyası (*.mid)|*.mid",
            FileName = $"CloudPiano_{DateTime.Now:yyyyMMdd_HHmm}.mid"
        };
        if (dlg.ShowDialog(this) == true)
        {
            _audio.Recorder.ExportMidi(dlg.FileName, _currentBpm);
            MessageBox.Show(this, $"MIDI dosyası başarıyla dışa aktarıldı:\n{dlg.FileName}", "Cloud Piano", MessageBoxButton.OK, MessageBoxImage.Information);
        }
    }

    private void RefreshSongsCombo()
    {
        CmbSongs.ItemsSource = _midiPlayer.BuiltInSongs
            .Select(s => $"{s.Title} — {s.Composer}").ToList();
        if (_midiPlayer.BuiltInSongs.Count > 0)
            CmbSongs.SelectedIndex = 0;
    }

    private void CmbSongs_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isInitializing || CmbSongs.SelectedIndex < 0 || CmbSongs.SelectedIndex >= _midiPlayer.BuiltInSongs.Count)
            return;
        _midiPlayer.SelectSong(_midiPlayer.BuiltInSongs[CmbSongs.SelectedIndex]);
        BtnMidiPlayPause.Content = "▶ Çal";
        SldMidiSeek.Value = 0;
        TxtMidiTime.Text = $"00:00 / {FormatTime(_midiPlayer.CurrentSong?.TotalDurationSeconds ?? 0)}";
    }

    private void BtnOpenMidi_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = "MIDI Dosyası (.mid) Aç",
            Filter = "MIDI Dosyaları (*.mid;*.midi)|*.mid;*.midi|Tüm Dosyalar (*.*)|*.*"
        };
        if (dlg.ShowDialog(this) == true)
            LoadMidiFileFromPath(dlg.FileName);
    }

    private void LoadMidiFileFromPath(string path)
    {
        if (_midiPlayer.LoadMidiFile(path, out string err))
        {
            ApplyVisualizerMode(VisualizerMode.FallingPractice);
            TxtMidiTime.Text = $"00:00 / {FormatTime(_midiPlayer.CurrentSong?.TotalDurationSeconds ?? 0)}";
            _midiPlayer.Play();
            BtnMidiPlayPause.Content = "⏸ Duraklat";
        }
        else
        {
            MessageBox.Show(this, $"MIDI dosyası açılamadı:\n{err}", "Cloud Piano", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void BtnMidiPlayPause_Click(object sender, RoutedEventArgs e)
    {
        if (_midiPlayer.IsPlaying)
        {
            _midiPlayer.Pause();
            BtnMidiPlayPause.Content = "▶ Çal";
        }
        else
        {
            _midiPlayer.Play();
            BtnMidiPlayPause.Content = "⏸ Duraklat";
        }
    }

    private void BtnMidiStop_Click(object sender, RoutedEventArgs e)
    {
        _midiPlayer.Stop();
        SldMidiSeek.Value = 0;
        TxtMidiTime.Text = $"00:00 / {FormatTime(_midiPlayer.CurrentSong?.TotalDurationSeconds ?? 0)}";
        BtnMidiPlayPause.Content = "▶ Çal";
    }

    private void SldMidiSeek_PreviewMouseDown(object sender, MouseButtonEventArgs e) => _isUserSeekingMidi = true;

    private void SldMidiSeek_PreviewMouseUp(object sender, MouseButtonEventArgs e)
    {
        _isUserSeekingMidi = false;
        if (_midiPlayer.CurrentSong != null)
        {
            double target = (SldMidiSeek.Value / 100.0) * _midiPlayer.CurrentSong.TotalDurationSeconds;
            _midiPlayer.Seek(target);
        }
    }

    private void MidiPracticeOption_Changed(object sender, RoutedEventArgs e)
    {
        _midiPlayer.WaitMode = BtnWaitMode.IsChecked == true;
        _midiPlayer.PlayRightHand = BtnRightHand.IsChecked == true;
        _midiPlayer.PlayLeftHand = BtnLeftHand.IsChecked == true;
    }

    private void SldMidiSpeed_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_isInitializing) return;
        _midiPlayer.SpeedMultiplier = SldMidiSpeed.Value;
        TxtSpeedLabel.Text = $"{Math.Round(SldMidiSpeed.Value * 100)}%";
    }

    private void RefreshMidiDevicesList()
    {
        bool prev = _isInitializing;
        _isInitializing = true;
        var devices = _hardwareMidi.GetAvailableDevices();
        var items = new List<string> { "MIDI Cihazı Yok" };
        items.AddRange(devices.Select(d => d.Name));
        CmbMidiDevices.ItemsSource = items;
        CmbMidiDevices.SelectedIndex = 0;
        _isInitializing = prev;
    }

    private void BtnRefreshMidi_Click(object sender, RoutedEventArgs e) => RefreshMidiDevicesList();

    private void CmbMidiDevices_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isInitializing) return;
        int idx = CmbMidiDevices.SelectedIndex - 1;
        if (idx < 0)
        {
            _hardwareMidi.Disconnect();
            return;
        }
        _hardwareMidi.Connect(idx, out _);
    }

    private void BtnSustainPedal_Click(object sender, RoutedEventArgs e)
    {
        _sustainToggledByUi = BtnSustainPedal.IsChecked == true;
        UpdateSustainState();
    }

    private void BtnSoftPedal_Click(object sender, RoutedEventArgs e) => ApplySoftPedal(BtnSoftPedal.IsChecked == true);

    private void BtnPanic_Click(object sender, RoutedEventArgs e)
    {
        _midiPlayer.Stop();
        _audio.PanicAllNotesOff();
        _currentlyPressedNotes.Clear();
        PianoKeyboard.ClearAllVisualNotes();
        Waterfall.ClearNotes();
        UpdateChordDisplay();
    }

    private void BtnClearWaterfall_Click(object sender, RoutedEventArgs e) => Waterfall.ClearNotes();

    private void Window_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void Window_Drop(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;
        if (e.Data.GetData(DataFormats.FileDrop) is not string[] files || files.Length == 0) return;

        string file = files[0];
        string ext = Path.GetExtension(file).ToLowerInvariant();
        if (ext == ".sf2")
            LoadSoundFontFromPath(file);
        else if (ext is ".mid" or ".midi")
            LoadMidiFileFromPath(file);
    }

    private void SaveSettingsNow()
    {
        _settings.ActiveKeyMapProfileName = _keyMapping.ActiveProfileName;
        _settings.ActiveKeyBindings = _keyMapping.ExportBindings();
        SettingsStore.Save(_settings);
    }

    private void Window_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        CompositionTarget.Rendering -= OnCompositionRendering;
        SaveSettingsNow();
        _hardwareMidi.Dispose();
        _audio.Dispose();
    }

    private static string FormatTime(double sec)
    {
        var ts = TimeSpan.FromSeconds(Math.Max(0, sec));
        return $"{(int)ts.TotalMinutes:00}:{ts.Seconds:00}";
    }
}
