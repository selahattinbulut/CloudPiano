using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using CloudPiano.Input;
using CloudPiano.Models;

namespace CloudPiano.Views;

public partial class KeyMapperWindow : Window
{
    private readonly KeyMappingService _keyMapping;
    private readonly AppSettings _settings;
    private readonly List<int> _visibleRangeNotes;
    private int? _listeningMidiNote;

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    public sealed class NoteRowVm
    {
        public int MidiNote { get; init; }
        public string KeyTypeLabel { get; init; } = "";
        public Brush KeyTypeBg { get; init; } = Brushes.Gray;
        public Brush KeyTypeFg { get; init; } = Brushes.White;
        public string NoteLabel { get; init; } = "";
        public string AltNoteLabel { get; init; } = "";
        public string BoundKeyLabel { get; init; } = "—";
        public Brush BindingFg { get; init; } = Brushes.Gray;
        public Brush BindingBorder { get; init; } = Brushes.Gray;
        public Brush RowBackground { get; init; } = Brushes.Transparent;
        public Brush RowBorder { get; init; } = Brushes.Transparent;
        public string AssignButtonText { get; init; } = "Tuş Ata";
    }

    public KeyMapperWindow(KeyMappingService keyMapping, AppSettings settings, List<int> visibleRangeNotes)
    {
        InitializeComponent();
        _keyMapping = keyMapping;
        _settings = settings;
        _visibleRangeNotes = visibleRangeNotes;

        SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            int dark = 1;
            DwmSetWindowAttribute(hwnd, 20, ref dark, sizeof(int));
        };

        RefreshProfilesCombo();
        RefreshRows();
    }

    private void RefreshProfilesCombo()
    {
        CmbSavedProfiles.ItemsSource = null;
        CmbSavedProfiles.ItemsSource = _settings.SavedProfiles.Select(p => p.Name).ToList();
        if (_settings.SavedProfiles.Count > 0)
            CmbSavedProfiles.SelectedIndex = 0;
    }

    private void RefreshRows()
    {
        bool showAll = BtnShowAll88.IsChecked == true;
        IEnumerable<int> notes = showAll ? Enumerable.Range(21, 88) : _visibleRangeNotes;

        var accent = (Brush)FindResource("AccentBrush");
        var textMuted = (Brush)FindResource("TextMutedBrush");
        var borderSubtle = (Brush)FindResource("BorderSubtleBrush");
        var cardAlt = (Brush)FindResource("BgCardAltBrush");
        var accentSoft = (Brush)FindResource("AccentSoftBrush");

        var list = new List<NoteRowVm>();
        foreach (int midi in notes)
        {
            bool isBlack = MusicTheory.IsBlackKey(midi);
            bool isListening = _listeningMidiNote == midi;
            string? bound = _keyMapping.GetDisplayLabelForNote(midi);

            list.Add(new NoteRowVm
            {
                MidiNote = midi,
                KeyTypeLabel = isBlack ? "DİYEZ" : "BEYAZ",
                KeyTypeBg = isBlack ? new SolidColorBrush(Color.FromRgb(42, 34, 52)) : new SolidColorBrush(Color.FromRgb(235, 228, 214)),
                KeyTypeFg = isBlack ? accent : new SolidColorBrush(Color.FromRgb(24, 20, 16)),
                NoteLabel = MusicTheory.GetNoteName(midi, _settings.Notation),
                AltNoteLabel = MusicTheory.GetNoteName(midi, _settings.Notation == NotationMode.International ? NotationMode.SolfegeTurkish : NotationMode.International),
                BoundKeyLabel = isListening ? "TUŞA BAS..." : (bound ?? "Atanmadı"),
                BindingFg = isListening ? accent : (bound != null ? accent : textMuted),
                BindingBorder = isListening ? accent : borderSubtle,
                RowBackground = isListening ? accentSoft : (isBlack ? new SolidColorBrush(Color.FromArgb(45, 0, 0, 0)) : cardAlt),
                RowBorder = isListening ? accent : Brushes.Transparent,
                AssignButtonText = isListening ? "Bekleniyor..." : "Tuş Ata"
            });
        }

        RowsControl.ItemsSource = list;

        if (_listeningMidiNote.HasValue)
        {
            ListeningBadge.Visibility = Visibility.Visible;
            TxtListeningInfo.Text = $"{MusicTheory.GetNoteName(_listeningMidiNote.Value, _settings.Notation)} için klavyeden bir tuşa bas (Shift+Tuş geçerli • ESC iptal)";
        }
        else
        {
            ListeningBadge.Visibility = Visibility.Collapsed;
        }
    }

    private void AssignRow_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is int midi)
        {
            _listeningMidiNote = _listeningMidiNote == midi ? null : midi;
            RefreshRows();
        }
    }

    private void ClearRow_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is int midi)
        {
            _keyMapping.UnbindNote(midi);
            if (_listeningMidiNote == midi) _listeningMidiNote = null;
            RefreshRows();
        }
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (!_listeningMidiNote.HasValue) return;
        if (TxtProfileName.IsKeyboardFocusWithin) return;

        Key key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key == Key.Escape)
        {
            _listeningMidiNote = null;
            RefreshRows();
            e.Handled = true;
            return;
        }

        if (_keyMapping.IsModifierOrReserved(key))
        {
            e.Handled = true;
            return;
        }

        bool shift = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
        _keyMapping.BindKey(_listeningMidiNote.Value, key, shift);
        _listeningMidiNote = null;
        RefreshRows();
        e.Handled = true;
    }

    private void BtnShowAll88_Click(object sender, RoutedEventArgs e) => RefreshRows();

    private void PresetErgonomic_Click(object sender, RoutedEventArgs e)
    {
        _listeningMidiNote = null;
        _keyMapping.ApplyPreset(KeyMapPresetType.Ergonomic3OctaveShiftSharps, _settings.Range.StartOctave);
        RefreshRows();
    }

    private void PresetVirtual_Click(object sender, RoutedEventArgs e)
    {
        _listeningMidiNote = null;
        _keyMapping.ApplyPreset(KeyMapPresetType.VirtualPianoNumbersShift, _settings.Range.StartOctave);
        RefreshRows();
    }

    private void PresetDaw_Click(object sender, RoutedEventArgs e)
    {
        _listeningMidiNote = null;
        _keyMapping.ApplyPreset(KeyMapPresetType.ChromaticDawDirect, _settings.Range.StartOctave);
        RefreshRows();
    }

    private void ClearAll_Click(object sender, RoutedEventArgs e)
    {
        _listeningMidiNote = null;
        _keyMapping.ClearAll();
        RefreshRows();
    }

    private void SaveProfile_Click(object sender, RoutedEventArgs e)
    {
        string name = TxtProfileName.Text.Trim();
        if (string.IsNullOrWhiteSpace(name))
            name = $"Özel Profil {_settings.SavedProfiles.Count + 1}";

        _settings.SavedProfiles.RemoveAll(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
        _settings.SavedProfiles.Add(new CustomKeyMapProfile
        {
            Name = name,
            Bindings = _keyMapping.ExportBindings()
        });
        TxtProfileName.Text = "";
        RefreshProfilesCombo();
        CmbSavedProfiles.SelectedItem = name;
    }

    private void CmbSavedProfiles_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (CmbSavedProfiles.SelectedItem is string name)
        {
            var prof = _settings.SavedProfiles.FirstOrDefault(p => p.Name == name);
            if (prof != null)
            {
                _keyMapping.ImportBindings(prof.Bindings, prof.Name);
                RefreshRows();
            }
        }
    }

    private void DeleteProfile_Click(object sender, RoutedEventArgs e)
    {
        if (CmbSavedProfiles.SelectedItem is string name)
        {
            _settings.SavedProfiles.RemoveAll(p => p.Name == name);
            RefreshProfilesCombo();
        }
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
