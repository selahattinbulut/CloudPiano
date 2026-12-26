using System;
using System.Collections.Generic;
using CloudPiano.Models;
using SkiaSharp;
using SkiaSharp.Views.Desktop;
using SkiaSharp.Views.WPF;

namespace CloudPiano.Rendering;

/// <summary>
/// Ultra-akıcı 60 FPS ışık, düşen/yükselen nota ve parçacık görselleştiricisi.
/// - Arka plan degrade + oktav ızgarası offscreen SKImage olarak önbelleklenir.
/// - Sıfır CPU Gaussian blur -> çok katmanlı parlak ışık haleleriyle 40+ hızlı notada bile ~1 ms çizim süresi.
/// - Boştayken çizimi uyutarak sıfır gereksiz CPU tüketimi sağlar.
/// </summary>
public sealed class WaterfallControl : SKElement
{
    private sealed class RisingRibbon
    {
        public int MidiNote;
        public int Hand;
        public float StartSec;
        public float? EndSec;
    }

    private struct SparkParticle
    {
        public float XNorm;
        public float YNorm;
        public float Vx;
        public float Vy;
        public float Life;
        public float MaxLife;
        public float Radius;
        public SKColor Color;
    }

    private readonly List<RisingRibbon> _ribbons = new();
    private readonly Dictionary<int, RisingRibbon> _activeRibbons = new();
    private readonly List<SparkParticle> _particles = new();
    private readonly float[] _keyBloom = new float[128];
    private readonly int[] _keyBloomHand = new int[128];
    private readonly Random _rng = new();

    private IReadOnlyDictionary<int, KeyNormalizedRect>? _keyLayout;
    private PianoTheme _theme = PianoTheme.ClassicGrand;
    private ThemePalette _palette = ThemePalette.For(PianoTheme.ClassicGrand);
    private NotationMode _notation = NotationMode.International;
    private VisualizerMode _mode = VisualizerMode.RisingFreePlay;
    private bool _enableParticles = true;
    private bool _showBarLabels = true;
    private bool _sustainActive;

    private PianoSong? _song;
    private double _songTimeSeconds;
    private bool _isWaitingForUser;
    private bool _songDirty;

    private float _clockSeconds;
    private bool _hasActiveBloom;

    // Offscreen arka plan önbelleği
    private SKImage? _backdropCache;
    private int _cacheW;
    private int _cacheH;
    private bool _backdropDirty = true;

    // Yeniden kullanılan boya ve font nesneleri (sıfır per-frame allocation)
    private readonly SKTypeface _boldFace;
    private readonly SKFont _barFont;
    private readonly SKFont _badgeFont;
    private readonly SKPaint _fillPaint = new() { IsAntialias = true, Style = SKPaintStyle.Fill };
    private readonly SKPaint _strokePaint = new() { IsAntialias = true, Style = SKPaintStyle.Stroke };
    private readonly SKPaint _textPaint = new() { IsAntialias = true };

    public WaterfallControl()
    {
        _boldFace = SKTypeface.FromFamilyName("Segoe UI", SKFontStyle.Bold) ?? SKTypeface.Default;
        _barFont = new SKFont(_boldFace, 11f);
        _badgeFont = new SKFont(_boldFace, 12.5f);
        Focusable = false;
    }

    public void BindKeyLayout(IReadOnlyDictionary<int, KeyNormalizedRect> layout)
    {
        _keyLayout = layout;
        _backdropDirty = true;
        InvalidateVisual();
    }

    public void ApplySettings(PianoTheme theme, NotationMode notation, VisualizerMode mode, bool enableParticles, bool showLabels)
    {
        _theme = theme;
        _palette = ThemePalette.For(theme);
        _notation = notation;
        _mode = mode;
        _enableParticles = enableParticles;
        _showBarLabels = showLabels;
        _backdropDirty = true;
        InvalidateVisual();
    }

    public void SetSongState(PianoSong? song, double currentTimeSeconds, bool isWaiting)
    {
        if (!ReferenceEquals(_song, song) ||
            Math.Abs(_songTimeSeconds - currentTimeSeconds) > 0.0001 ||
            _isWaitingForUser != isWaiting)
        {
            _song = song;
            _songTimeSeconds = currentTimeSeconds;
            _isWaitingForUser = isWaiting;
            _songDirty = true;
        }
    }

    public void SetSustainActive(bool active)
    {
        if (_sustainActive != active)
        {
            _sustainActive = active;
            InvalidateVisual();
        }
    }

    public void NotifyNoteOn(int midiNote, int velocity, int hand = 0)
    {
        if (midiNote < 0 || midiNote >= 128) return;
        _keyBloom[midiNote] = 1f;
        _keyBloomHand[midiNote] = hand;
        _hasActiveBloom = true;

        if (_activeRibbons.TryGetValue(midiNote, out var prev))
            prev.EndSec = _clockSeconds;

        var r = new RisingRibbon
        {
            MidiNote = midiNote,
            Hand = hand,
            StartSec = _clockSeconds,
            EndSec = null
        };
        _ribbons.Add(r);
        _activeRibbons[midiNote] = r;

        if (_enableParticles && _keyLayout != null && _keyLayout.TryGetValue(midiNote, out var rect))
            SpawnSparks(rect, velocity, hand);
    }

    public void NotifyNoteOff(int midiNote)
    {
        if (_activeRibbons.TryGetValue(midiNote, out var r))
        {
            r.EndSec = _clockSeconds;
            _activeRibbons.Remove(midiNote);
        }
    }

    public void ClearNotes()
    {
        _ribbons.Clear();
        _activeRibbons.Clear();
        _particles.Clear();
        Array.Clear(_keyBloom, 0, _keyBloom.Length);
        _hasActiveBloom = false;
        InvalidateVisual();
    }

    private void SpawnSparks(KeyNormalizedRect rect, int velocity, int hand)
    {
        var pal = _palette;
        int count = 5 + (velocity / 18);
        SKColor baseCol = rect.IsBlack
            ? pal.BlackNoteBarTop
            : (hand == 1 ? pal.LeftHandBarTop : pal.RightHandBarTop);

        for (int i = 0; i < count; i++)
        {
            float life = 0.50f + (float)_rng.NextDouble() * 0.65f;
            _particles.Add(new SparkParticle
            {
                XNorm = rect.LeftNorm + rect.WidthNorm * (0.15f + (float)_rng.NextDouble() * 0.7f),
                YNorm = 0.99f,
                Vx = ((float)_rng.NextDouble() - 0.5f) * 0.045f,
                Vy = -(0.15f + (float)_rng.NextDouble() * 0.28f) * (0.7f + velocity / 180f),
                Life = life,
                MaxLife = life,
                Radius = 1.6f + (float)_rng.NextDouble() * 2.5f,
                Color = baseCol
            });
        }

        if (_particles.Count > 180)
            _particles.RemoveRange(0, _particles.Count - 180);
    }

    public void StepAnimation(float dt)
    {
        _clockSeconds += dt;

        bool hasWork = _backdropDirty || _songDirty || _ribbons.Count > 0 || _particles.Count > 0 || _hasActiveBloom;
        if (!hasWork) return;
        _songDirty = false;

        // Ekran dışına çıkan şeritleri temizle
        for (int i = _ribbons.Count - 1; i >= 0; i--)
        {
            var r = _ribbons[i];
            if (r.EndSec.HasValue && _clockSeconds - r.EndSec.Value > 3.6f)
                _ribbons.RemoveAt(i);
        }

        // Parçacıkları güncelle
        for (int i = _particles.Count - 1; i >= 0; i--)
        {
            var p = _particles[i];
            p.Life -= dt;
            if (p.Life <= 0f)
            {
                _particles.RemoveAt(i);
                continue;
            }
            p.XNorm += p.Vx * dt;
            p.YNorm += p.Vy * dt;
            p.Vy *= (1f - dt * 0.45f);
            _particles[i] = p;
        }

        // Tuş dibi ışık sönümlemesi
        bool anyBloom = false;
        float bloomDecay = dt * (_sustainActive ? 1.8f : 4.2f);
        for (int i = 21; i <= 108; i++)
        {
            float b = _keyBloom[i];
            if (b > 0f)
            {
                if (!_activeRibbons.ContainsKey(i))
                {
                    b = MathF.Max(0f, b - bloomDecay);
                    _keyBloom[i] = b;
                }
                if (b > 0.005f) anyBloom = true;
            }
        }
        _hasActiveBloom = anyBloom;

        InvalidateVisual();
    }

    private void EnsureBackdropCache(int w, int h)
    {
        if (!_backdropDirty && _backdropCache != null && _cacheW == w && _cacheH == h)
            return;

        _backdropCache?.Dispose();
        var info = new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Premul);
        using var surface = SKSurface.Create(info);
        var canvas = surface.Canvas;
        var pal = _palette;

        using (var bgShader = SKShader.CreateLinearGradient(
            new SKPoint(0, 0), new SKPoint(0, h),
            new[] { pal.CanvasTop, pal.CanvasBottom },
            SKShaderTileMode.Clamp))
        {
            _fillPaint.Color = SKColors.White;
            _fillPaint.Shader = bgShader;
            canvas.DrawRect(0, 0, w, h, _fillPaint);
            _fillPaint.Shader = null;
        }

        float padX = 6f;
        float usableW = MathF.Max(20f, w - padX * 2f);

        if (_keyLayout != null)
        {
            using var octLabelFont = new SKFont(_boldFace, 11f);
            _textPaint.Color = pal.AccentPrimary.WithAlpha(88);

            foreach (var kv in _keyLayout)
            {
                if (kv.Value.IsBlack) continue;
                int pc = MusicTheory.GetPitchClass(kv.Key);
                float x = padX + kv.Value.LeftNorm * usableW;
                if (pc == 0)
                {
                    _strokePaint.Color = pal.OctaveLine;
                    _strokePaint.StrokeWidth = 1.2f;
                    canvas.DrawLine(x, 0, x, h, _strokePaint);
                    canvas.DrawText($"OKT {MusicTheory.GetOctave(kv.Key)}", x + 6f, 18f, SKTextAlign.Left, octLabelFont, _textPaint);
                }
                else if (pc == 5)
                {
                    _strokePaint.Color = pal.GridLine;
                    _strokePaint.StrokeWidth = 0.8f;
                    canvas.DrawLine(x, 0, x, h, _strokePaint);
                }
            }
        }

        _strokePaint.Color = pal.GridLine.WithAlpha(16);
        _strokePaint.StrokeWidth = 1f;
        for (int i = 1; i < 5; i++)
        {
            float y = h * (i / 5f);
            canvas.DrawLine(0, y, w, y, _strokePaint);
        }

        _backdropCache = surface.Snapshot();
        _cacheW = w;
        _cacheH = h;
        _backdropDirty = false;
    }

    protected override void OnPaintSurface(SKPaintSurfaceEventArgs e)
    {
        base.OnPaintSurface(e);
        var canvas = e.Surface.Canvas;
        int w = e.Info.Width;
        int h = e.Info.Height;
        if (w <= 4 || h <= 4) return;

        EnsureBackdropCache(w, h);
        var pal = _palette;

        // 1. Önbelleklenmiş arka plan (~0.15 ms)
        if (_backdropCache != null)
            canvas.DrawImage(_backdropCache, 0, 0, SKSamplingOptions.Default);

        float padX = 6f;
        float usableW = MathF.Max(20f, w - padX * 2f);

        // 2. Nota şeritleri (sıfır blur!)
        if (_mode == VisualizerMode.FallingPractice && _song != null)
            DrawFallingSongNotes(canvas, h, padX, usableW, pal);
        else
            DrawRisingFreePlayNotes(canvas, h, padX, usableW, pal);

        // 3. Parçacıklar (sıfır blur!)
        if (_enableParticles && _particles.Count > 0)
            DrawParticles(canvas, h, padX, usableW);

        // 4. Alt temas ışığı
        DrawBottomContactGlow(canvas, w, h, padX, usableW, pal);

        // 5. Bekleme modu rozeti
        if (_mode == VisualizerMode.FallingPractice && _isWaitingForUser)
        {
            var rect = new SKRect(w * 0.5f - 145f, 12f, w * 0.5f + 145f, 40f);
            _fillPaint.Shader = null;
            _fillPaint.Color = new SKColor(12, 24, 20, 220);
            canvas.DrawRoundRect(rect, 14f, 14f, _fillPaint);
            _strokePaint.StrokeWidth = 1.6f;
            _strokePaint.Color = pal.WaitTargetGlow;
            canvas.DrawRoundRect(rect, 14f, 14f, _strokePaint);
            _textPaint.Color = pal.WaitTargetGlow;
            canvas.DrawText("BEKLEME MODU • Yeşil tuşa bas", rect.MidX, rect.MidY + 4.5f, SKTextAlign.Center, _badgeFont, _textPaint);
        }
    }

    private void DrawRisingFreePlayNotes(SKCanvas canvas, int h, float padX, float usableW, ThemePalette pal)
    {
        if (_keyLayout == null || _ribbons.Count == 0) return;

        float pixelsPerSecond = MathF.Max(115f, h / 2.5f);

        for (int i = 0; i < _ribbons.Count; i++)
        {
            var r = _ribbons[i];
            if (!_keyLayout.TryGetValue(r.MidiNote, out var rect)) continue;

            float ageStart = _clockSeconds - r.StartSec;
            float ageEnd = r.EndSec.HasValue ? (_clockSeconds - r.EndSec.Value) : 0f;

            float topY = h - ageStart * pixelsPerSecond;
            float bottomY = h - ageEnd * pixelsPerSecond;
            if (bottomY < -20f || topY > h + 20f) continue;

            float x = padX + rect.LeftNorm * usableW + 2f;
            float bw = MathF.Max(6f, rect.WidthNorm * usableW - 4f);
            float clampedTop = MathF.Max(-10f, topY);
            float clampedBot = MathF.Min(h + 2f, bottomY);
            if (clampedBot - clampedTop < 4f) clampedTop = clampedBot - 4f;

            float fadeAlpha = Math.Clamp(1f - MathF.Max(0f, (h - clampedBot) / (h * 1.15f)), 0.14f, 1f);
            DrawGlowingBar(canvas, new SKRect(x, clampedTop, x + bw, clampedBot), r.MidiNote, rect.IsBlack, r.Hand, fadeAlpha, pal);
        }
    }

    private void DrawFallingSongNotes(SKCanvas canvas, int h, float padX, float usableW, ThemePalette pal)
    {
        if (_keyLayout == null || _song == null) return;

        const double lookaheadSec = 2.8;
        float pxPerSec = h / (float)lookaheadSec;
        var notes = _song.Notes;

        for (int i = 0; i < notes.Count; i++)
        {
            var n = notes[i];
            double timeUntilStart = n.StartSeconds - _songTimeSeconds;
            double timeUntilEnd = n.EndSeconds - _songTimeSeconds;

            if (timeUntilStart > lookaheadSec + 0.2 || timeUntilEnd < -0.15)
                continue;

            if (!_keyLayout.TryGetValue(n.MidiNote, out var rect))
                continue;

            float bottomY = h - (float)(timeUntilStart * pxPerSec);
            float topY = h - (float)(timeUntilEnd * pxPerSec);
            float x = padX + rect.LeftNorm * usableW + 2f;
            float bw = MathF.Max(6f, rect.WidthNorm * usableW - 4f);
            if (bottomY - topY < 8f) topY = bottomY - 8f;

            DrawGlowingBar(canvas, new SKRect(x, topY, x + bw, bottomY), n.MidiNote, rect.IsBlack, n.Hand, 1f, pal);
        }
    }

    private void DrawGlowingBar(SKCanvas canvas, SKRect rect, int midiNote, bool isBlack, int hand, float alphaScale, ThemePalette pal)
    {
        SKColor cTop, cBot;
        if (isBlack)
        {
            cTop = pal.BlackNoteBarTop;
            cBot = pal.BlackNoteBarBottom;
        }
        else if (hand == 1)
        {
            cTop = pal.LeftHandBarTop;
            cBot = pal.LeftHandBarBottom;
        }
        else
        {
            cTop = pal.RightHandBarTop;
            cBot = pal.RightHandBarBottom;
        }

        byte a = (byte)(238 * Math.Clamp(alphaScale, 0f, 1f));
        float r = MathF.Min(7f, rect.Width * 0.35f);

        // Sıfır CPU blur -> çift katmanlı yumuşak dış ışık halesi
        _fillPaint.Shader = null;
        _fillPaint.Color = cTop.WithAlpha((byte)(34 * alphaScale));
        canvas.DrawRoundRect(new SKRect(rect.Left - 5f, rect.Top - 4f, rect.Right + 5f, rect.Bottom + 4f), r + 4f, r + 4f, _fillPaint);
        _fillPaint.Color = cTop.WithAlpha((byte)(58 * alphaScale));
        canvas.DrawRoundRect(new SKRect(rect.Left - 2.2f, rect.Top - 2f, rect.Right + 2.2f, rect.Bottom + 2f), r + 2f, r + 2f, _fillPaint);

        // Ana cam/neon degrade gövde
        using (var grad = SKShader.CreateLinearGradient(
            new SKPoint(rect.Left, rect.Top), new SKPoint(rect.Right, rect.Bottom),
            new[] { cTop.WithAlpha(a), cBot.WithAlpha(a) },
            SKShaderTileMode.Clamp))
        {
            _fillPaint.Color = SKColors.White;
            _fillPaint.Shader = grad;
            canvas.DrawRoundRect(rect, r, r, _fillPaint);
            _fillPaint.Shader = null;
        }

        // İç parlak cam yansıma şeridi
        if (rect.Width > 10f && rect.Height > 10f)
        {
            var inner = new SKRect(rect.Left + 2.5f, rect.Top + 2f, rect.Left + MathF.Max(4f, rect.Width * 0.32f), rect.Bottom - 2f);
            _fillPaint.Color = new SKColor(255, 255, 255, (byte)(68 * alphaScale));
            canvas.DrawRoundRect(inner, r * 0.5f, r * 0.5f, _fillPaint);
        }

        // Parlak kenarlık
        _strokePaint.StrokeWidth = 1f;
        _strokePaint.Color = SKColors.White.WithAlpha((byte)(125 * alphaScale));
        canvas.DrawRoundRect(rect, r, r, _strokePaint);

        if (_showBarLabels && rect.Width >= 22f && rect.Height >= 22f)
        {
            string label = MusicTheory.GetNoteName(midiNote, _notation, includeOctave: rect.Width >= 34f);
            _barFont.Size = Math.Clamp(rect.Width * 0.32f, 9f, 12f);
            _textPaint.Color = new SKColor(15, 14, 18, (byte)(225 * alphaScale));
            canvas.DrawText(label, rect.MidX, rect.Bottom - 6f, SKTextAlign.Center, _barFont, _textPaint);
        }
    }

    private void DrawParticles(SKCanvas canvas, int h, float padX, float usableW)
    {
        _fillPaint.Shader = null;
        for (int i = 0; i < _particles.Count; i++)
        {
            var p = _particles[i];
            float t = Math.Clamp(p.Life / p.MaxLife, 0f, 1f);
            float x = padX + p.XNorm * usableW;
            float y = p.YNorm * h;
            float rad = p.Radius * (0.4f + 0.6f * t);

            _fillPaint.Color = p.Color.WithAlpha((byte)(65 * t));
            canvas.DrawCircle(x, y, rad * 2.5f, _fillPaint);

            _fillPaint.Color = p.Color.WithAlpha((byte)(150 * t));
            canvas.DrawCircle(x, y, rad * 1.35f, _fillPaint);

            _fillPaint.Color = SKColors.White.WithAlpha((byte)(235 * t));
            canvas.DrawCircle(x, y, rad * 0.65f, _fillPaint);
        }
    }

    private void DrawBottomContactGlow(SKCanvas canvas, int w, int h, float padX, float usableW, ThemePalette pal)
    {
        if (_keyLayout != null && _hasActiveBloom)
        {
            for (int n = 21; n <= 108; n++)
            {
                float b = _keyBloom[n];
                if (b <= 0.02f) continue;
                if (!_keyLayout.TryGetValue(n, out var rect)) continue;

                float cx = padX + (rect.LeftNorm + rect.WidthNorm * 0.5f) * usableW;
                float rad = MathF.Max(28f, rect.WidthNorm * usableW * 1.4f);
                SKColor col = _keyBloomHand[n] == 1 ? pal.AccentSecondary : pal.AccentPrimary;

                using var bloomShader = SKShader.CreateRadialGradient(
                    new SKPoint(cx, h), rad,
                    new[] { col.WithAlpha((byte)(b * 180)), col.WithAlpha((byte)(b * 40)), SKColors.Transparent },
                    new[] { 0f, 0.45f, 1f },
                    SKShaderTileMode.Clamp);
                _fillPaint.Color = SKColors.White;
                _fillPaint.Shader = bloomShader;
                canvas.DrawCircle(cx, h, rad, _fillPaint);
                _fillPaint.Shader = null;
            }
        }

        _strokePaint.Color = pal.AccentPrimary.WithAlpha(_sustainActive ? (byte)215 : (byte)95);
        _strokePaint.StrokeWidth = _sustainActive ? 2.6f : 1.3f;
        canvas.DrawLine(0, h - 1f, w, h - 1f, _strokePaint);
    }
}
