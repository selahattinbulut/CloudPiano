using System;
using System.Collections.Generic;
using System.Linq;

namespace CloudPiano.Models;

public static class MusicTheory
{
    private static readonly string[] IntlNames =
        { "C", "C#", "D", "D#", "E", "F", "F#", "G", "G#", "A", "A#", "B" };

    private static readonly string[] TurkishNames =
        { "Do", "Do#", "Re", "Re#", "Mi", "Fa", "Fa#", "Sol", "Sol#", "La", "La#", "Si" };

    private static readonly bool[] BlackKeyLookup =
        { false, true, false, true, false, false, true, false, true, false, true, false };

    public static bool IsBlackKey(int midiNote) => BlackKeyLookup[((midiNote % 12) + 12) % 12];

    public static int GetPitchClass(int midiNote) => ((midiNote % 12) + 12) % 12;

    public static int GetOctave(int midiNote) => (midiNote / 12) - 1;

    public static string GetNoteName(int midiNote, NotationMode mode, bool includeOctave = true)
    {
        int pc = GetPitchClass(midiNote);
        string name = mode == NotationMode.SolfegeTurkish ? TurkishNames[pc] : IntlNames[pc];
        return includeOctave ? $"{name}{GetOctave(midiNote)}" : name;
    }

    public static string GetPitchClassName(int pitchClass, NotationMode mode)
    {
        int pc = ((pitchClass % 12) + 12) % 12;
        return mode == NotationMode.SolfegeTurkish ? TurkishNames[pc] : IntlNames[pc];
    }

    public static double MidiToFrequency(int midiNote, double a4Hz = 440.0)
    {
        return a4Hz * Math.Pow(2.0, (midiNote - 69) / 12.0);
    }

    /// <summary>
    /// Konfigürasyona göre görünür piyano aralığını (minMidi, maxMidi) ve tuş listesini üretir.
    /// Varsayılan: Başlangıç Oktavı 3, 21 Beyaz Tuş + Diyezler => C3 (48) .. B5 (83) = 21 beyaz + 15 siyah = 36 tuş.
    /// </summary>
    public static List<int> BuildVisibleNotes(KeyboardRangeConfig config)
    {
        var result = new List<int>();
        if (config.Full88Mode)
        {
            for (int n = 21; n <= 108; n++)
            {
                if (config.ShowSharps || !IsBlackKey(n))
                    result.Add(n);
            }
            return result;
        }

        int startOctave = Math.Clamp(config.StartOctave, 1, 6);
        int targetWhites = Math.Clamp(config.WhiteKeyCount, 7, 52);

        int startMidi = Math.Clamp((startOctave + 1) * 12, 21, 96); // C{startOctave}
        int whitesCollected = 0;
        int endMidi = startMidi;

        for (int n = startMidi; n <= 108; n++)
        {
            if (!IsBlackKey(n))
            {
                whitesCollected++;
                endMidi = n;
                if (whitesCollected >= targetWhites)
                    break;
            }
        }

        // Bitiş notası son oktavın B'sinden önceki bir beyaz tuşsa ve diyez dahilse,
        // yalnızca [startMidi, endMidi] aralığındaki siyah tuşlar doğal piyano kesimini korur.
        for (int n = startMidi; n <= endMidi; n++)
        {
            if (config.ShowSharps || !IsBlackKey(n))
                result.Add(n);
        }

        return result;
    }

    public static (int WhiteCount, int BlackCount, string RangeSummary) DescribeRange(
        KeyboardRangeConfig config, NotationMode mode)
    {
        var notes = BuildVisibleNotes(config);
        int whites = notes.Count(n => !IsBlackKey(n));
        int blacks = notes.Count(IsBlackKey);
        if (notes.Count == 0)
            return (0, 0, "-");

        string first = GetNoteName(notes[0], mode);
        string last = GetNoteName(notes[^1], mode);
        string summary = config.ShowSharps
            ? $"{first} – {last}  ({whites} Beyaz + {blacks} Diyez)"
            : $"{first} – {last}  ({whites} Beyaz • Diyez Kapalı)";
        return (whites, blacks, summary);
    }

    // ---- Gam / Makam Tanımları ----
    public sealed record ScaleDef(string Name, int[] Intervals);

    public static readonly IReadOnlyList<ScaleDef> Scales = new List<ScaleDef>
    {
        new("Yok", Array.Empty<int>()),
        new("Majör", new[] { 0, 2, 4, 5, 7, 9, 11 }),
        new("Doğal Minör", new[] { 0, 2, 3, 5, 7, 8, 10 }),
        new("Armonik Minör", new[] { 0, 2, 3, 5, 7, 8, 11 }),
        new("Melodik Minör", new[] { 0, 2, 3, 5, 7, 9, 11 }),
        new("Hicaz (Makam)", new[] { 0, 1, 4, 5, 7, 8, 10 }),
        new("Nihavend", new[] { 0, 2, 3, 5, 7, 8, 11 }),
        new("Kürdi (Phrygian)", new[] { 0, 1, 3, 5, 7, 8, 10 }),
        new("Majör Pentatonik", new[] { 0, 2, 4, 7, 9 }),
        new("Minör Pentatonik", new[] { 0, 3, 5, 7, 10 }),
        new("Blues", new[] { 0, 3, 5, 6, 7, 10 }),
        new("Dorian", new[] { 0, 2, 3, 5, 7, 9, 10 }),
        new("Lydian", new[] { 0, 2, 4, 6, 7, 9, 11 })
    };

    public static HashSet<int> GetScalePitchClasses(string scaleName, int rootPitchClass)
    {
        var def = Scales.FirstOrDefault(s => s.Name == scaleName);
        var set = new HashSet<int>();
        if (def == null || def.Intervals.Length == 0)
            return set;

        int root = ((rootPitchClass % 12) + 12) % 12;
        foreach (int iv in def.Intervals)
            set.Add((root + iv) % 12);
        return set;
    }

    // ---- Gerçek Zamanlı Akor Algılama Motoru ----
    private readonly record struct ChordTemplate(string Suffix, int[] Intervals, int Priority);

    private static readonly ChordTemplate[] ChordTemplates =
    {
        // Üçlüler
        new("", new[] { 0, 4, 7 }, 10),
        new("m", new[] { 0, 3, 7 }, 10),
        new("dim", new[] { 0, 3, 6 }, 9),
        new("aug", new[] { 0, 4, 8 }, 8),
        new("sus4", new[] { 0, 5, 7 }, 8),
        new("sus2", new[] { 0, 2, 7 }, 8),
        new("5", new[] { 0, 7 }, 4),

        // Yedililer & Altılılar
        new("maj7", new[] { 0, 4, 7, 11 }, 12),
        new("7", new[] { 0, 4, 7, 10 }, 12),
        new("m7", new[] { 0, 3, 7, 10 }, 12),
        new("mMaj7", new[] { 0, 3, 7, 11 }, 11),
        new("m7b5", new[] { 0, 3, 6, 10 }, 11),
        new("dim7", new[] { 0, 3, 6, 9 }, 11),
        new("6", new[] { 0, 4, 7, 9 }, 10),
        new("m6", new[] { 0, 3, 7, 9 }, 10),
        new("7sus4", new[] { 0, 5, 7, 10 }, 10),

        // Dokuzlular & Add9
        new("add9", new[] { 0, 2, 4, 7 }, 11),
        new("madd9", new[] { 0, 2, 3, 7 }, 11),
        new("maj9", new[] { 0, 2, 4, 7, 11 }, 13),
        new("9", new[] { 0, 2, 4, 7, 10 }, 13),
        new("m9", new[] { 0, 2, 3, 7, 10 }, 13),
    };

    public static (string ChordSymbol, string NotesDisplay) DetectChord(
        IEnumerable<int> activeMidiNotes, NotationMode mode)
    {
        var sorted = activeMidiNotes.Distinct().OrderBy(n => n).ToList();
        if (sorted.Count == 0)
            return ("—", "Çalmaya hazır");

        string notesText = string.Join(" · ", sorted.Select(n => GetNoteName(n, mode)));

        if (sorted.Count == 1)
            return (GetNoteName(sorted[0], mode), notesText);

        int bassPc = GetPitchClass(sorted[0]);
        var uniquePcs = sorted.Select(GetPitchClass).Distinct().ToList();

        if (uniquePcs.Count == 1)
            return ($"{GetPitchClassName(bassPc, mode)} (Oktav)", notesText);

        string? bestName = null;
        int bestScore = int.MinValue;

        foreach (int root in uniquePcs)
        {
            var relSet = new HashSet<int>(uniquePcs.Select(pc => (pc - root + 12) % 12));
            foreach (var tmpl in ChordTemplates)
            {
                if (tmpl.Intervals.Length != relSet.Count)
                    continue;

                bool allMatch = true;
                for (int i = 0; i < tmpl.Intervals.Length; i++)
                {
                    if (!relSet.Contains(tmpl.Intervals[i]))
                    {
                        allMatch = false;
                        break;
                    }
                }

                if (!allMatch) continue;

                int score = tmpl.Priority * 10 + (root == bassPc ? 15 : 0);
                if (score > bestScore)
                {
                    bestScore = score;
                    string rootName = GetPitchClassName(root, mode);
                    string symbol = $"{rootName}{tmpl.Suffix}";
                    if (root != bassPc)
                        symbol += $"/{GetPitchClassName(bassPc, mode)}";
                    bestName = symbol;
                }
            }
        }

        if (bestName != null)
            return (bestName, notesText);

        // İkili aralık (Interval) tespiti
        if (uniquePcs.Count == 2)
        {
            int iv = (uniquePcs[1] - uniquePcs[0] + 12) % 12;
            string intervalName = iv switch
            {
                1 => "m2",
                2 => "M2",
                3 => "m3",
                4 => "M3",
                5 => "P4",
                6 => "Triton",
                7 => "P5",
                8 => "m6",
                9 => "M6",
                10 => "m7",
                11 => "M7",
                _ => ""
            };
            return ($"{GetPitchClassName(bassPc, mode)} ({intervalName})", notesText);
        }

        return ($"{GetPitchClassName(bassPc, mode)} küme", notesText);
    }
}
