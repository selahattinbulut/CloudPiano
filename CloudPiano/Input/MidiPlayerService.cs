using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using CloudPiano.Audio;
using CloudPiano.Models;
using NAudio.Midi;

namespace CloudPiano.Input;

/// <summary>
/// MIDI (.mid) dosya okuyucu, dahili klasik eser kütüphanesi ve
/// Bekleme Modu (Wait Mode) destekli pratik oynatıcı.
/// </summary>
public sealed class MidiPlayerService
{
    private readonly List<PianoSong> _builtInSongs;
    private readonly HashSet<int> _playingNoteIndices = new();
    private readonly HashSet<int> _startedNoteIndices = new();
    private readonly HashSet<int> _waitingExpectedNotes = new();

    public PianoSong? CurrentSong { get; private set; }
    public bool IsPlaying { get; private set; }
    public bool WaitMode { get; set; }
    public bool PlayRightHand { get; set; } = true;
    public bool PlayLeftHand { get; set; } = true;
    public double SpeedMultiplier { get; set; } = 1.0;
    public double CurrentTimeSeconds { get; private set; }
    public bool IsWaitingForUser { get; private set; }

    public IReadOnlyList<PianoSong> BuiltInSongs => _builtInSongs;
    public IReadOnlyCollection<int> WaitingExpectedNotes => _waitingExpectedNotes;

    public event Action<int, int, int>? SongNoteOn;   // midiNote, velocity, hand
    public event Action<int, int>? SongNoteOff;       // midiNote, hand
    public event Action? PlaybackStopped;

    public MidiPlayerService()
    {
        _builtInSongs = BuildClassicSongs();
        CurrentSong = _builtInSongs[0];
    }

    public void SelectSong(PianoSong song)
    {
        Stop();
        CurrentSong = song;
    }

    public bool LoadMidiFile(string path, out string error)
    {
        error = string.Empty;
        try
        {
            var midi = new MidiFile(path, strictChecking: false);
            int ticksPerQuarter = midi.DeltaTicksPerQuarterNote;

            // Tempo haritası (mikrosaniye / dörtlük)
            var tempoChanges = new List<(long Tick, double MicrosecondsPerQuarter)> { (0, 500_000.0) };
            for (int t = 0; t < midi.Tracks; t++)
            {
                foreach (var ev in midi.Events[t])
                {
                    if (ev is TempoEvent te)
                        tempoChanges.Add((ev.AbsoluteTime, te.MicrosecondsPerQuarterNote));
                }
            }
            tempoChanges = tempoChanges.OrderBy(x => x.Tick).ToList();

            double TickToSeconds(long targetTick)
            {
                double sec = 0;
                long prevTick = 0;
                double curUsPerQ = 500_000.0;
                foreach (var tc in tempoChanges)
                {
                    if (tc.Tick >= targetTick) break;
                    sec += ((tc.Tick - prevTick) / (double)ticksPerQuarter) * (curUsPerQ / 1_000_000.0);
                    prevTick = tc.Tick;
                    curUsPerQ = tc.MicrosecondsPerQuarter;
                }
                sec += ((targetTick - prevTick) / (double)ticksPerQuarter) * (curUsPerQ / 1_000_000.0);
                return sec;
            }

            var notes = new List<SongNoteItem>();
            for (int t = 0; t < midi.Tracks; t++)
            {
                var activeOn = new Dictionary<int, (long Tick, int Vel)>();
                foreach (var ev in midi.Events[t])
                {
                    if (ev is NoteOnEvent on && on.Velocity > 0)
                    {
                        if (on.OffEvent != null)
                        {
                            double start = TickToSeconds(on.AbsoluteTime);
                            double end = TickToSeconds(on.OffEvent.AbsoluteTime);
                            double dur = Math.Max(0.06, end - start);
                            int hand = (midi.Tracks > 2 ? (t >= 2 ? 1 : 0) : (on.NoteNumber < 60 ? 1 : 0));
                            notes.Add(new SongNoteItem
                            {
                                MidiNote = on.NoteNumber,
                                StartSeconds = start,
                                DurationSeconds = dur,
                                Velocity = on.Velocity,
                                Hand = hand
                            });
                        }
                        else
                        {
                            activeOn[on.NoteNumber] = (on.AbsoluteTime, on.Velocity);
                        }
                    }
                    else if ((ev is NoteEvent ne && ne.CommandCode == MidiCommandCode.NoteOff) ||
                             (ev is NoteOnEvent onZero && onZero.Velocity == 0))
                    {
                        int nn = ev is NoteEvent n1 ? n1.NoteNumber : ((NoteOnEvent)ev).NoteNumber;
                        if (activeOn.TryGetValue(nn, out var started))
                        {
                            activeOn.Remove(nn);
                            double start = TickToSeconds(started.Tick);
                            double end = TickToSeconds(ev.AbsoluteTime);
                            notes.Add(new SongNoteItem
                            {
                                MidiNote = nn,
                                StartSeconds = start,
                                DurationSeconds = Math.Max(0.06, end - start),
                                Velocity = started.Vel,
                                Hand = nn < 60 ? 1 : 0
                            });
                        }
                    }
                }
            }

            notes = notes.OrderBy(n => n.StartSeconds).ThenBy(n => n.MidiNote).ToList();
            if (notes.Count == 0)
            {
                error = "MIDI dosyasında çalınabilir nota bulunamadı.";
                return false;
            }

            double total = notes.Max(n => n.EndSeconds) + 1.0;
            double firstBpm = Math.Round(60_000_000.0 / tempoChanges[0].MicrosecondsPerQuarter);

            Stop();
            CurrentSong = new PianoSong
            {
                Title = Path.GetFileNameWithoutExtension(path),
                Composer = "Harici MIDI Dosyası",
                Bpm = firstBpm,
                TotalDurationSeconds = total,
                Notes = notes
            };
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    public bool LoadFromRecording(List<RecordedMidiEvent> events)
    {
        if (events.Count == 0) return false;
        var notes = new List<SongNoteItem>();
        var open = new Dictionary<int, (double Time, int Vel)>();

        foreach (var ev in events.OrderBy(e => e.TimeSeconds))
        {
            if (ev.IsNoteOn)
            {
                open[ev.MidiNote] = (ev.TimeSeconds, ev.Velocity);
            }
            else if (open.TryGetValue(ev.MidiNote, out var start))
            {
                open.Remove(ev.MidiNote);
                notes.Add(new SongNoteItem
                {
                    MidiNote = ev.MidiNote,
                    StartSeconds = start.Time,
                    DurationSeconds = Math.Max(0.08, ev.TimeSeconds - start.Time),
                    Velocity = start.Vel,
                    Hand = ev.MidiNote < 60 ? 1 : 0
                });
            }
        }

        double maxT = events.Max(e => e.TimeSeconds);
        foreach (var kv in open)
        {
            notes.Add(new SongNoteItem
            {
                MidiNote = kv.Key,
                StartSeconds = kv.Value.Time,
                DurationSeconds = Math.Max(0.25, maxT - kv.Value.Time + 0.25),
                Velocity = kv.Value.Vel,
                Hand = kv.Key < 60 ? 1 : 0
            });
        }

        if (notes.Count == 0) return false;
        Stop();
        CurrentSong = new PianoSong
        {
            Title = "Son Stüdyo Kaydım",
            Composer = "Canlı Kayıt",
            Bpm = 120,
            TotalDurationSeconds = notes.Max(n => n.EndSeconds) + 0.8,
            Notes = notes.OrderBy(n => n.StartSeconds).ToList()
        };
        return true;
    }

    public void Play()
    {
        if (CurrentSong == null) return;
        if (CurrentTimeSeconds >= CurrentSong.TotalDurationSeconds - 0.05)
            Seek(0);
        IsPlaying = true;
    }

    public void Pause()
    {
        IsPlaying = false;
        ReleaseActiveSongNotes();
    }

    public void Stop()
    {
        IsPlaying = false;
        IsWaitingForUser = false;
        _waitingExpectedNotes.Clear();
        ReleaseActiveSongNotes();
        _startedNoteIndices.Clear();
        CurrentTimeSeconds = 0;
        PlaybackStopped?.Invoke();
    }

    public void Seek(double seconds)
    {
        if (CurrentSong == null) return;
        ReleaseActiveSongNotes();
        _waitingExpectedNotes.Clear();
        IsWaitingForUser = false;
        CurrentTimeSeconds = Math.Clamp(seconds, 0, CurrentSong.TotalDurationSeconds);
        _startedNoteIndices.Clear();
        for (int i = 0; i < CurrentSong.Notes.Count; i++)
        {
            if (CurrentSong.Notes[i].StartSeconds < CurrentTimeSeconds - 0.01)
                _startedNoteIndices.Add(i);
        }
    }

    public void NotifyUserPlayedNote(int midiNote)
    {
        if (!IsWaitingForUser) return;
        _waitingExpectedNotes.Remove(midiNote);
        if (_waitingExpectedNotes.Count == 0)
            IsWaitingForUser = false;
    }

    public void Tick(double deltaSeconds)
    {
        if (!IsPlaying || CurrentSong == null) return;

        var notes = CurrentSong.Notes;

        // Bekleme modunda kullanıcı gereken notaları basmadıysa zamanı ilerletme
        if (WaitMode && IsWaitingForUser)
            return;

        double prevTime = CurrentTimeSeconds;
        double nextTime = prevTime + deltaSeconds * Math.Clamp(SpeedMultiplier, 0.25, 2.0);

        // Bekleme modu kontrolü: yaklaşan çalınmamış sağ/sol el notası var mı?
        if (WaitMode)
        {
            double earliestDue = double.MaxValue;
            for (int i = 0; i < notes.Count; i++)
            {
                if (_startedNoteIndices.Contains(i)) continue;
                var n = notes[i];
                if (!IsHandEnabled(n.Hand)) continue;
                if (n.StartSeconds <= nextTime && n.StartSeconds >= prevTime - 0.02)
                {
                    if (n.StartSeconds < earliestDue) earliestDue = n.StartSeconds;
                }
            }

            if (earliestDue < double.MaxValue)
            {
                _waitingExpectedNotes.Clear();
                for (int i = 0; i < notes.Count; i++)
                {
                    if (_startedNoteIndices.Contains(i)) continue;
                    var n = notes[i];
                    if (!IsHandEnabled(n.Hand)) continue;
                    if (Math.Abs(n.StartSeconds - earliestDue) < 0.045)
                    {
                        _waitingExpectedNotes.Add(n.MidiNote);
                        _startedNoteIndices.Add(i);
                    }
                }

                if (_waitingExpectedNotes.Count > 0)
                {
                    CurrentTimeSeconds = earliestDue;
                    IsWaitingForUser = true;
                    return;
                }
            }
        }

        CurrentTimeSeconds = nextTime;

        // Nota başlangıç ve bitişlerini tetikle
        for (int i = 0; i < notes.Count; i++)
        {
            var n = notes[i];
            if (!_startedNoteIndices.Contains(i) && n.StartSeconds <= CurrentTimeSeconds)
            {
                _startedNoteIndices.Add(i);
                if (IsHandEnabled(n.Hand) && !WaitMode)
                {
                    _playingNoteIndices.Add(i);
                    SongNoteOn?.Invoke(n.MidiNote, n.Velocity, n.Hand);
                }
            }
            else if (_playingNoteIndices.Contains(i) && n.EndSeconds <= CurrentTimeSeconds)
            {
                _playingNoteIndices.Remove(i);
                SongNoteOff?.Invoke(n.MidiNote, n.Hand);
            }
        }

        if (CurrentTimeSeconds >= CurrentSong.TotalDurationSeconds)
        {
            Stop();
        }
    }

    private bool IsHandEnabled(int hand) => (hand == 0 && PlayRightHand) || (hand == 1 && PlayLeftHand);

    private void ReleaseActiveSongNotes()
    {
        if (CurrentSong == null) return;
        foreach (int idx in _playingNoteIndices.ToList())
        {
            var n = CurrentSong.Notes[idx];
            SongNoteOff?.Invoke(n.MidiNote, n.Hand);
        }
        _playingNoteIndices.Clear();
    }

    // ---- Dahili Klasik Piyano Eserleri (Oktav 3-4-5 + Diyezler için özenle düzenlenmiş!) ----
    private static List<PianoSong> BuildClassicSongs()
    {
        return new List<PianoSong>
        {
            CreateMoonlightSonataIntro(),
            CreateFurEliseTheme(),
            CreateTurkishMarchMotif(),
            CreateCanonInD(),
            CreateHicazEtude()
        };
    }

    private static PianoSong CreateMoonlightSonataIntro()
    {
        // Beethoven - Ay Işığı Sonatı (Do# Minör - C#3, G#3, C#4, D#4, F#4, G#4 diyezlerle şahane tınlar!)
        var notes = new List<SongNoteItem>();
        double step = 0.28;
        double t = 0.8;

        void AddTripletBar(int bass, int n1, int n2, int n3, int repeats, int? melody = null)
        {
            notes.Add(new SongNoteItem { MidiNote = bass, StartSeconds = t, DurationSeconds = step * 3 * repeats - 0.05, Velocity = 76, Hand = 1 });
            for (int r = 0; r < repeats; r++)
            {
                if (melody.HasValue && r == 0)
                    notes.Add(new SongNoteItem { MidiNote = melody.Value, StartSeconds = t, DurationSeconds = step * 2.8, Velocity = 92, Hand = 0 });
                notes.Add(new SongNoteItem { MidiNote = n1, StartSeconds = t, DurationSeconds = step * 1.1, Velocity = 64, Hand = 0 });
                notes.Add(new SongNoteItem { MidiNote = n2, StartSeconds = t + step, DurationSeconds = step * 1.1, Velocity = 68, Hand = 0 });
                notes.Add(new SongNoteItem { MidiNote = n3, StartSeconds = t + step * 2, DurationSeconds = step * 1.1, Velocity = 72, Hand = 0 });
                t += step * 3;
            }
        }

        // C#m -> C#m/B -> A -> D/F# -> G#7 -> C#m (tamamı Oktav 3–5 içinde)
        AddTripletBar(49, 56, 61, 64, 4);        // C#3 | G#3 C#4 E4
        AddTripletBar(59, 56, 61, 64, 4);        // B3  | G#3 C#4 E4
        AddTripletBar(57, 61, 64, 69, 2);        // A3 | C#4 E4 A4
        AddTripletBar(54, 62, 66, 69, 2);        // F#3 | D4 F#4 A4
        AddTripletBar(56, 60, 66, 68, 2, 75);    // G#3 | C4 F#4 G#4 + D#5
        AddTripletBar(56, 61, 64, 68, 2, 76);    // G#3 | C#4 E4 G#4 + E5
        AddTripletBar(49, 56, 61, 64, 4, 73);    // C#3 | G#3 C#4 E4 + C#5

        return new PianoSong
        {
            Title = "Ay Işığı Sonatı (Giriş • Do# Minör)",
            Composer = "L. van Beethoven",
            Bpm = 68,
            TotalDurationSeconds = t + 1.2,
            Notes = notes.OrderBy(n => n.StartSeconds).ToList()
        };
    }

    private static PianoSong CreateFurEliseTheme()
    {
        var notes = new List<SongNoteItem>();
        double e = 0.24; // sekizlik
        double t = 0.8;

        void Add(int midi, double start, double dur, int vel = 88, int hand = 0)
            => notes.Add(new SongNoteItem { MidiNote = midi, StartSeconds = start, DurationSeconds = dur, Velocity = vel, Hand = hand });

        // Sağ el: E5 D#5 E5 D#5 E5 B4 D5 C5 A4
        int[] phrase1 = { 76, 75, 76, 75, 76, 71, 74, 72, 69 };
        foreach (int n in phrase1)
        {
            Add(n, t, e * 1.15, 90, 0);
            t += e;
        }
        // Sol el Am arpej (A3 E4 A4)
        Add(57, t - e, e * 1.4, 72, 1);
        Add(64, t, e * 1.4, 72, 1);
        t += e;

        // C4 E4 A4 B4
        Add(60, t, e * 1.1, 84, 0); t += e;
        Add(64, t, e * 1.1, 86, 0); t += e;
        Add(69, t, e * 1.1, 88, 0); t += e;
        Add(71, t, e * 2.0, 92, 0);
        Add(52, t, e * 1.4, 72, 1); // E3
        Add(56, t + e, e * 1.4, 72, 1); // G#3
        t += e * 2;

        // E4 G#4 B4 C5
        Add(64, t, e * 1.1, 85, 0); t += e;
        Add(68, t, e * 1.1, 88, 0); t += e;
        Add(71, t, e * 1.1, 90, 0); t += e;
        Add(72, t, e * 2.0, 94, 0);
        Add(57, t, e * 1.5, 74, 1); // A3
        Add(64, t + e, e * 1.5, 74, 1);
        t += e * 2;

        // Tekrar + kapanış
        Add(64, t, e, 84, 0); t += e;
        foreach (int n in phrase1)
        {
            Add(n, t, e * 1.15, 92, 0);
            t += e;
        }
        Add(57, t - e, e * 2.8, 76, 1);
        Add(60, t, e * 1.1, 86, 0); t += e;
        Add(64, t, e * 1.1, 86, 0); t += e;
        Add(69, t, e * 1.1, 90, 0); t += e;
        Add(71, t, e * 1.8, 92, 0);
        Add(52, t, e * 1.8, 74, 1); t += e * 2;
        Add(64, t, e * 1.1, 86, 0); t += e;
        Add(72, t, e * 1.1, 90, 0); t += e;
        Add(71, t, e * 1.1, 88, 0); t += e;
        Add(69, t, e * 3.5, 94, 0);
        Add(57, t, e * 3.5, 78, 1);
        Add(64, t, e * 3.5, 72, 1);
        t += e * 3.5;

        return new PianoSong
        {
            Title = "Für Elise (Ana Tema • Oktav 3–5)",
            Composer = "L. van Beethoven",
            Bpm = 124,
            TotalDurationSeconds = t + 1.0,
            Notes = notes.OrderBy(n => n.StartSeconds).ToList()
        };
    }

    private static PianoSong CreateTurkishMarchMotif()
    {
        var notes = new List<SongNoteItem>();
        double s = 0.17; // onaltılık
        double t = 0.8;

        void Add(int midi, double start, double dur, int vel = 94, int hand = 0)
            => notes.Add(new SongNoteItem { MidiNote = midi, StartSeconds = start, DurationSeconds = dur, Velocity = vel, Hand = hand });

        void Run(int[] seq, int bassNote)
        {
            for (int i = 0; i < seq.Length; i++)
            {
                bool last = i == seq.Length - 1;
                Add(seq[i], t, last ? s * 2.2 : s * 0.9, last ? 102 : 90, 0);
                if (last)
                    Add(bassNote, t, s * 2.0, 82, 1);
                t += last ? s * 2.2 : s;
            }
        }

        // B4 A4 G#4 A4 -> C5
        Run(new[] { 71, 69, 68, 69, 72 }, 57);
        // D5 C5 B4 C5 -> E5
        Run(new[] { 74, 72, 71, 72, 76 }, 57);
        // F5 E5 D#5 E5 -> B5 A5 G#5 A5 B5 A5 G#5 A5 -> C6 yerine oktav 5 içi doruk B5/A5
        Run(new[] { 77, 76, 75, 76, 83 }, 52);
        Run(new[] { 81, 80, 81, 83, 81, 80, 81 }, 57);

        // Final Am akoru
        Add(57, t, 1.0, 88, 1);
        Add(64, t, 1.0, 86, 1);
        Add(69, t, 1.0, 96, 0);
        Add(72, t, 1.0, 96, 0);
        Add(76, t, 1.0, 100, 0);
        t += 1.2;

        return new PianoSong
        {
            Title = "Türk Marşı (Rondo Alla Turca)",
            Composer = "W. A. Mozart",
            Bpm = 132,
            TotalDurationSeconds = t + 0.8,
            Notes = notes.OrderBy(n => n.StartSeconds).ToList()
        };
    }

    private static PianoSong CreateCanonInD()
    {
        // D - A - Bm - F#m - G - D - G - A (Oktav 3-5, Fa# & Do# diyezli)
        var notes = new List<SongNoteItem>();
        double q = 0.45;
        double t = 0.8;

        (int Bass, int[] Arp, int Mel1, int Mel2)[] prog =
        {
            (50, new[] { 57, 62, 66 }, 78, 76), // D (F#5 - E5)
            (57, new[] { 61, 64, 69 }, 73, 76), // A (C#5 - E5)
            (59, new[] { 62, 66, 71 }, 74, 73), // Bm (D5 - C#5)
            (54, new[] { 57, 61, 66 }, 73, 71), // F#m (C#5 - B4)
            (55, new[] { 59, 62, 67 }, 71, 69), // G (B4 - A4)
            (50, new[] { 57, 62, 66 }, 69, 66), // D (A4 - F#4)
            (55, new[] { 59, 62, 67 }, 67, 71), // G (G4 - B4)
            (57, new[] { 61, 64, 69 }, 69, 73), // A (A4 - C#5)
        };

        foreach (var bar in prog)
        {
            notes.Add(new SongNoteItem { MidiNote = bar.Bass, StartSeconds = t, DurationSeconds = q * 3.8, Velocity = 78, Hand = 1 });
            notes.Add(new SongNoteItem { MidiNote = bar.Arp[0], StartSeconds = t + q, DurationSeconds = q * 2.5, Velocity = 68, Hand = 1 });
            notes.Add(new SongNoteItem { MidiNote = bar.Arp[1], StartSeconds = t + q * 2, DurationSeconds = q * 1.8, Velocity = 70, Hand = 1 });
            notes.Add(new SongNoteItem { MidiNote = bar.Arp[2], StartSeconds = t + q * 3, DurationSeconds = q * 1.1, Velocity = 72, Hand = 1 });

            notes.Add(new SongNoteItem { MidiNote = bar.Mel1, StartSeconds = t, DurationSeconds = q * 1.9, Velocity = 92, Hand = 0 });
            notes.Add(new SongNoteItem { MidiNote = bar.Mel2, StartSeconds = t + q * 2, DurationSeconds = q * 1.9, Velocity = 88, Hand = 0 });
            t += q * 4;
        }

        // Kapanış D Majör
        notes.Add(new SongNoteItem { MidiNote = 50, StartSeconds = t, DurationSeconds = 1.6, Velocity = 80, Hand = 1 });
        notes.Add(new SongNoteItem { MidiNote = 62, StartSeconds = t, DurationSeconds = 1.6, Velocity = 86, Hand = 0 });
        notes.Add(new SongNoteItem { MidiNote = 66, StartSeconds = t, DurationSeconds = 1.6, Velocity = 88, Hand = 0 });
        notes.Add(new SongNoteItem { MidiNote = 74, StartSeconds = t, DurationSeconds = 1.6, Velocity = 94, Hand = 0 });
        t += 1.8;

        return new PianoSong
        {
            Title = "Canon in D (Klasik Arpej • Re Majör)",
            Composer = "J. Pachelbel",
            Bpm = 88,
            TotalDurationSeconds = t + 0.8,
            Notes = notes.OrderBy(n => n.StartSeconds).ToList()
        };
    }

    private static PianoSong CreateHicazEtude()
    {
        // Re Hicaz (D - Eb/D# - F# - G - A - Bb/A# - C - D) -> Oktav 3-5
        var notes = new List<SongNoteItem>();
        double e = 0.28;
        double t = 0.8;

        int[] melody = { 62, 63, 66, 67, 69, 70, 72, 74, 72, 70, 69, 67, 66, 63, 62, 66, 69, 74 };
        for (int i = 0; i < melody.Length; i++)
        {
            bool accent = i % 4 == 0;
            notes.Add(new SongNoteItem
            {
                MidiNote = melody[i],
                StartSeconds = t,
                DurationSeconds = (i == melody.Length - 1) ? 1.4 : e * 1.25,
                Velocity = accent ? 96 : 84,
                Hand = 0
            });
            if (accent)
            {
                notes.Add(new SongNoteItem { MidiNote = 50, StartSeconds = t, DurationSeconds = e * 3.8, Velocity = 76, Hand = 1 });
                notes.Add(new SongNoteItem { MidiNote = 57, StartSeconds = t + e * 2, DurationSeconds = e * 1.8, Velocity = 70, Hand = 1 });
            }
            t += e;
        }
        t += 1.4;

        return new PianoSong
        {
            Title = "Hicaz Makamı Etüdü (Re Hicaz)",
            Composer = "Cloud Piano Studio",
            Bpm = 106,
            TotalDurationSeconds = t + 0.6,
            Notes = notes.OrderBy(n => n.StartSeconds).ToList()
        };
    }
}
