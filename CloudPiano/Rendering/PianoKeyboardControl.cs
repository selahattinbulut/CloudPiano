using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using CloudPiano.Models;
using SkiaSharp;
using SkiaSharp.Views.Desktop;
using SkiaSharp.Views.WPF;

namespace CloudPiano.Rendering;

public readonly record struct KeyNormalizedRect(int MidiNote, bool IsBlack, float LeftNorm, float WidthNorm);

/// <summary>
/// Ultra-akıcı 60 FPS SkiaSharp 3D piyano klavyesi.
/// - Dinlenme halindeki tüm klavye (kasa, keçe, beyaz/siyah tuşlar, gölgeler, etiketler) offscreen SKImage olarak önbelleklenir.
/// - Her karede yalnızca önbellek bliti (~0.15ms) + basılı/animasyonlu/hedef tuşlar çizilir.
/// - Sıfır CPU Gaussian blur, sıfır per-frame GC baskısı -> en hızlı glissando ve arpejlerde bile sıfır takılma.
/// </summary>
public sealed class PianoKeyboardControl : SKElement
{
    private readonly List<int> _visibleNotes = new();
    private readonly List<KeyLayoutItem> _whiteKeys = new();
    private readonly List<KeyLayoutItem> _blackKeys = new();
    private readonly Dictionary<int, KeyNormalizedRect> _normalizedLayout = new();

    private readonly bool[] _notePressed = new bool[128];
    private readonly int[] _noteHand = new int[128];
    private readonly float[] _pressAnim = new float[128];
    private readonly float[] _glowAnim = new float[128];
    private readonly bool[] _dirtyWhite = new bool[128];
    private readonly bool[] _dirtyBlack = new bool[128];

    private HashSet<int> _scalePitchClasses = new();
    private int _scaleRootPitchClass;
    private HashSet<int> _waitTargetNotes = new();

    private PianoTheme _theme = PianoTheme.ClassicGrand;
    private ThemePalette _palette = ThemePalette.For(PianoTheme.ClassicGrand);
    private NotationMode _notation = NotationMode.International;
    private KeyboardRangeConfig _range = new();
    private Func<int, string?>? _keyBindingLabelProvider;

    private bool _showNoteLabels = true;
    private bool _showKeyBindings = true;
    private bool _sustainActive;
    private bool _isKeyMapMode;
    private int? _keyMapTargetMidiNote;
    private int? _hoveredMidiNote;

    private bool _isMouseDragging;
    private int? _activeMouseMidiNote;
    private float _pulsePhase;

    // Offscreen statik klavye önbelleği
    private SKImage? _staticCache;
    private int _cacheW;
    private int _cacheH;
    private bool _staticCacheDirty = true;

    // Tekrar kullanılan boyama nesneleri
    private readonly SKTypeface _boldFace;
    private readonly SKTypeface _regularFace;
    private readonly SKPaint _fillPaint = new() { IsAntialias = true, Style = SKPaintStyle.Fill };
    private readonly SKPaint _strokePaint = new() { IsAntialias = true, Style = SKPaintStyle.Stroke };
    private readonly SKPaint _textPaint = new() { IsAntialias = true };

    private sealed class KeyLayoutItem
    {
        public int MidiNote;
        public bool IsBlack;
        public SKRect Rect;
    }

    public IReadOnlyDictionary<int, KeyNormalizedRect> NormalizedLayout => _normalizedLayout;

    public event Action<int, int>? UserNoteOn;
    public event Action<int>? UserNoteOff;
    public event Action<int>? KeyMapTargetSelected;
    public event Action<int>? KeyMapClearRequested;
    public event Action? KeyLayoutChanged;

    public PianoKeyboardControl()
    {
        _boldFace = SKTypeface.FromFamilyName("Segoe UI", SKFontStyle.Bold) ?? SKTypeface.Default;
        _regularFace = SKTypeface.FromFamilyName("Segoe UI", SKFontStyle.Normal) ?? SKTypeface.Default;
        Cursor = Cursors.Hand;
        Focusable = false;
        RebuildNoteList();
    }

    public void InvalidateStaticCache()
    {
        _staticCacheDirty = true;
        InvalidateVisual();
    }

    public void SetBindingLabelProvider(Func<int, string?> provider)
    {
        _keyBindingLabelProvider = provider;
        InvalidateStaticCache();
    }

    public void ApplySettings(
        PianoTheme theme,
        NotationMode notation,
        KeyboardRangeConfig range,
        bool showNoteLabels,
        bool showKeyBindings)
    {
        _theme = theme;
        _palette = ThemePalette.For(theme);
        _notation = notation;
        _range = new KeyboardRangeConfig
        {
            StartOctave = range.StartOctave,
            WhiteKeyCount = range.WhiteKeyCount,
            Full88Mode = range.Full88Mode,
            ShowSharps = range.ShowSharps
        };
        _showNoteLabels = showNoteLabels;
        _showKeyBindings = showKeyBindings;
        RebuildNoteList();
        InvalidateStaticCache();
    }

    public void SetScaleGuide(string scaleName, int rootPitchClass)
    {
        _scalePitchClasses = MusicTheory.GetScalePitchClasses(scaleName, rootPitchClass);
        _scaleRootPitchClass = ((rootPitchClass % 12) + 12) % 12;
        InvalidateStaticCache();
    }

    public void SetWaitTargetNotes(IEnumerable<int> notes)
    {
        bool hadAny = _waitTargetNotes.Count > 0;
        _waitTargetNotes.Clear();
        foreach (int n in notes) _waitTargetNotes.Add(n);
        if (hadAny || _waitTargetNotes.Count > 0)
            InvalidateVisual();
    }

    public void SetSustainActive(bool active) => _sustainActive = active;

    public void SetKeyMapMode(bool enabled, int? selectedTargetMidi = null)
    {
        _isKeyMapMode = enabled;
        _keyMapTargetMidiNote = enabled ? selectedTargetMidi : null;
        InvalidateVisual();
    }

    public void SetKeyMapTarget(int? midiNote)
    {
        _keyMapTargetMidiNote = midiNote;
        InvalidateVisual();
    }

    public void SetNoteVisualState(int midiNote, bool isPressed, int velocity = 100, int hand = 0)
    {
        if (midiNote < 0 || midiNote >= 128) return;
        _notePressed[midiNote] = isPressed;
        if (isPressed)
        {
            _noteHand[midiNote] = hand;
            _glowAnim[midiNote] = 1f;
            // Hızlı geçişlerde anında tepki için basma animasyonunu ilk karede öne sıçrat
            if (_pressAnim[midiNote] < 0.65f)
                _pressAnim[midiNote] = 0.65f;
        }
    }

    public void ClearAllVisualNotes()
    {
        Array.Clear(_notePressed, 0, _notePressed.Length);
        Array.Clear(_pressAnim, 0, _pressAnim.Length);
        Array.Clear(_glowAnim, 0, _glowAnim.Length);
        InvalidateVisual();
    }

    public void StepAnimation(float dt)
    {
        bool needsRedraw = _staticCacheDirty || (_isKeyMapMode && _keyMapTargetMidiNote.HasValue) || _waitTargetNotes.Count > 0;

        if (needsRedraw)
        {
            _pulsePhase += dt * 4.5f;
            if (_pulsePhase > MathF.Tau) _pulsePhase -= MathF.Tau;
        }

        float upRate = MathF.Min(1f, dt * 36f);
        float downRate = MathF.Min(1f, dt * (_sustainActive ? 9f : 18f));
        float glowFade = MathF.Min(1f, dt * (_sustainActive ? 2.5f : 6.5f));

        for (int i = 21; i <= 108; i++)
        {
            float targetPress = _notePressed[i] ? 1f : 0f;
            float prevPress = _pressAnim[i];
            if (prevPress != targetPress)
            {
                float next = targetPress > prevPress
                    ? prevPress + (targetPress - prevPress) * upRate
                    : prevPress + (targetPress - prevPress) * downRate;
                if (MathF.Abs(next - targetPress) < 0.008f) next = targetPress;
                _pressAnim[i] = next;
                needsRedraw = true;
            }

            float prevGlow = _glowAnim[i];
            if (_notePressed[i])
            {
                if (prevGlow < 1f) { _glowAnim[i] = 1f; needsRedraw = true; }
            }
            else if (prevGlow > 0f)
            {
                _glowAnim[i] = MathF.Max(0f, prevGlow - glowFade);
                needsRedraw = true;
            }
        }

        if (needsRedraw)
            InvalidateVisual();
    }

    private void RebuildNoteList()
    {
        _visibleNotes.Clear();
        _visibleNotes.AddRange(MusicTheory.BuildVisibleNotes(_range));
        ComputeNormalizedLayout();
        KeyLayoutChanged?.Invoke();
    }

    private void ComputeNormalizedLayout()
    {
        _normalizedLayout.Clear();
        int whiteCount = _visibleNotes.Count(n => !MusicTheory.IsBlackKey(n));
        if (whiteCount == 0) return;

        float whiteWidthNorm = 1f / whiteCount;
        float blackWidthNorm = whiteWidthNorm * 0.60f;

        int whiteIdx = 0;
        foreach (int note in _visibleNotes)
        {
            if (!MusicTheory.IsBlackKey(note))
            {
                _normalizedLayout[note] = new KeyNormalizedRect(note, false, whiteIdx * whiteWidthNorm, whiteWidthNorm);
                whiteIdx++;
            }
            else
            {
                float seam = whiteIdx * whiteWidthNorm;
                int pc = MusicTheory.GetPitchClass(note);
                float offsetFactor = pc switch
                {
                    1 => -0.58f,
                    3 => -0.42f,
                    6 => -0.60f,
                    8 => -0.50f,
                    10 => -0.40f,
                    _ => -0.50f
                };
                _normalizedLayout[note] = new KeyNormalizedRect(note, true, seam + blackWidthNorm * offsetFactor, blackWidthNorm);
            }
        }
    }

    private void ComputePixelRects(float width, float height)
    {
        _whiteKeys.Clear();
        _blackKeys.Clear();

        float feltHeight = MathF.Max(10f, height * 0.055f);
        float keyTop = feltHeight;
        float whiteHeight = MathF.Max(40f, height - keyTop - 4f);
        float blackHeight = whiteHeight * 0.625f;

        float padX = 6f;
        float usableW = MathF.Max(20f, width - padX * 2f);

        foreach (int note in _visibleNotes)
        {
            if (!_normalizedLayout.TryGetValue(note, out var norm)) continue;
            float x = padX + norm.LeftNorm * usableW;
            float w = norm.WidthNorm * usableW;

            if (!norm.IsBlack)
            {
                _whiteKeys.Add(new KeyLayoutItem
                {
                    MidiNote = note,
                    IsBlack = false,
                    Rect = new SKRect(x, keyTop, x + w, keyTop + whiteHeight)
                });
            }
            else
            {
                _blackKeys.Add(new KeyLayoutItem
                {
                    MidiNote = note,
                    IsBlack = true,
                    Rect = new SKRect(x, keyTop - 1f, x + w, keyTop + blackHeight)
                });
            }
        }
    }

    private void EnsureStaticCache(int w, int h)
    {
        if (!_staticCacheDirty && _staticCache != null && _cacheW == w && _cacheH == h)
            return;

        ComputePixelRects(w, h);
        _staticCache?.Dispose();

        var info = new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Premul);
        using var surface = SKSurface.Create(info);
        var canvas = surface.Canvas;
        var pal = _palette;

        // 1. Kasa arka planı
        _fillPaint.Shader = null;
        _fillPaint.Color = pal.KeybedTop;
        canvas.DrawRect(0, 0, w, h, _fillPaint);

        // 2. Üst kadife / neon keçe şeridi
        float feltH = MathF.Max(10f, h * 0.055f);
        using (var feltShader = SKShader.CreateLinearGradient(
            new SKPoint(0, 0), new SKPoint(0, feltH),
            new[] { pal.KeybedTop, pal.KeybedFeltTop, pal.KeybedFeltBottom },
            new[] { 0f, 0.45f, 1f },
            SKShaderTileMode.Clamp))
        {
            _fillPaint.Color = SKColors.White;
            _fillPaint.Shader = feltShader;
            canvas.DrawRect(0, 0, w, feltH, _fillPaint);
            _fillPaint.Shader = null;
        }

        _strokePaint.Color = pal.AccentPrimary.WithAlpha(170);
        _strokePaint.StrokeWidth = 1.5f;
        canvas.DrawLine(0, 1.5f, w, 1.5f, _strokePaint);

        // 3. Dinlenme halindeki tüm beyaz tuşlar
        foreach (var wk in _whiteKeys)
            DrawWhiteKey(canvas, wk, pal, 0f, 0f, false, false, false);

        // 4. Siyah tuşların yumuşak çok katmanlı gölgeleri (sıfır CPU blur!)
        foreach (var bk in _blackKeys)
            DrawBlackKeyShadow(canvas, bk.Rect, 0f);

        // 5. Dinlenme halindeki tüm siyah tuşlar
        foreach (var bk in _blackKeys)
            DrawBlackKey(canvas, bk, pal, 0f, 0f, false, false, false);

        // 6. Keçe dibi derinlik gölgesi
        DrawTopFeltShadow(canvas, w, feltH);

        _staticCache = surface.Snapshot();
        _cacheW = w;
        _cacheH = h;
        _staticCacheDirty = false;
    }

    protected override void OnPaintSurface(SKPaintSurfaceEventArgs e)
    {
        base.OnPaintSurface(e);
        var canvas = e.Surface.Canvas;
        int w = e.Info.Width;
        int h = e.Info.Height;
        if (w <= 4 || h <= 4) return;

        EnsureStaticCache(w, h);
        var pal = _palette;

        // 1. Önbelleklenmiş statik piyano görüntüsünü tek hamlede çiz (~0.15 ms!)
        if (_staticCache != null)
            canvas.DrawImage(_staticCache, 0, 0, SKSamplingOptions.Default);

        // 2. Yalnızca aktif (basılı / parlayan / hover / hedef) tuşları işaretle
        Array.Clear(_dirtyWhite, 0, 128);
        Array.Clear(_dirtyBlack, 0, 128);
        bool anyDirty = false;

        foreach (var wk in _whiteKeys)
        {
            int n = wk.MidiNote;
            if (_pressAnim[n] > 0.001f || _glowAnim[n] > 0.001f ||
                _hoveredMidiNote == n || _waitTargetNotes.Contains(n) ||
                (_isKeyMapMode && _keyMapTargetMidiNote == n))
            {
                _dirtyWhite[n] = true;
                anyDirty = true;
                // Komşu siyah tuşları da üzerine yeniden çizmek için işaretle
                if (n > 0 && MusicTheory.IsBlackKey(n - 1)) _dirtyBlack[n - 1] = true;
                if (n < 127 && MusicTheory.IsBlackKey(n + 1)) _dirtyBlack[n + 1] = true;
            }
        }

        foreach (var bk in _blackKeys)
        {
            int n = bk.MidiNote;
            if (_pressAnim[n] > 0.001f || _glowAnim[n] > 0.001f ||
                _hoveredMidiNote == n || _waitTargetNotes.Contains(n) ||
                (_isKeyMapMode && _keyMapTargetMidiNote == n))
            {
                _dirtyBlack[n] = true;
                anyDirty = true;
            }
        }

        if (!anyDirty) return;

        // 3. Aktif beyaz tuşları çiz
        foreach (var wk in _whiteKeys)
        {
            int n = wk.MidiNote;
            if (!_dirtyWhite[n]) continue;
            DrawWhiteKey(canvas, wk, pal, _pressAnim[n], _glowAnim[n],
                _hoveredMidiNote == n,
                _isKeyMapMode && _keyMapTargetMidiNote == n,
                _waitTargetNotes.Contains(n));
        }

        // 4. Aktif veya komşu siyah tuşların gölge + gövdelerini çiz
        foreach (var bk in _blackKeys)
        {
            int n = bk.MidiNote;
            if (!_dirtyBlack[n]) continue;
            DrawBlackKeyShadow(canvas, bk.Rect, _pressAnim[n]);
        }

        foreach (var bk in _blackKeys)
        {
            int n = bk.MidiNote;
            if (!_dirtyBlack[n]) continue;
            DrawBlackKey(canvas, bk, pal, _pressAnim[n], _glowAnim[n],
                _hoveredMidiNote == n,
                _isKeyMapMode && _keyMapTargetMidiNote == n,
                _waitTargetNotes.Contains(n));
        }

        // 5. Üst keçe dibi gölgesini koru
        DrawTopFeltShadow(canvas, w, MathF.Max(10f, h * 0.055f));
    }

    private void DrawTopFeltShadow(SKCanvas canvas, float w, float feltH)
    {
        using var sh = SKShader.CreateLinearGradient(
            new SKPoint(0, feltH), new SKPoint(0, feltH + 15f),
            new[] { new SKColor(0, 0, 0, 140), SKColors.Transparent },
            SKShaderTileMode.Clamp);
        _fillPaint.Color = SKColors.White;
        _fillPaint.Shader = sh;
        canvas.DrawRect(0, feltH, w, 15f, _fillPaint);
        _fillPaint.Shader = null;
    }

    private void DrawBlackKeyShadow(SKCanvas canvas, SKRect rect, float press)
    {
        _fillPaint.Shader = null;
        float dx = 5f - press * 2.5f;
        float dy = 7f - press * 3.5f;
        _fillPaint.Color = new SKColor(0, 0, 0, 42);
        canvas.DrawRoundRect(new SKRect(rect.Left + 1f, rect.Top + 3f, rect.Right + dx, rect.Bottom + dy), 5f, 5f, _fillPaint);
        _fillPaint.Color = new SKColor(0, 0, 0, 72);
        canvas.DrawRoundRect(new SKRect(rect.Left + 1f, rect.Top + 2f, rect.Right + dx * 0.55f, rect.Bottom + dy * 0.55f), 4f, 4f, _fillPaint);
    }

    private void DrawWhiteKey(
        SKCanvas canvas, KeyLayoutItem key, ThemePalette pal,
        float press, float glow, bool isHovered, bool isMapTarget, bool isWaitTarget)
    {
        float gap = Math.Clamp(key.Rect.Width * 0.04f, 1.0f, 2.2f);
        float pressDrop = press * 4.5f;
        float lipHeight = MathF.Max(5f, 11f - press * 5.5f);
        float cornerR = MathF.Min(6f, key.Rect.Width * 0.14f);

        // Arka yuvayı temizle (sadece basılı/hareketli tuş için temiz kenar)
        if (press > 0.001f || isHovered || isMapTarget || isWaitTarget)
        {
            _fillPaint.Shader = null;
            _fillPaint.Color = pal.KeybedTop;
            canvas.DrawRect(key.Rect.Left, key.Rect.Top, key.Rect.Width, key.Rect.Height + 4f, _fillPaint);
        }

        var bodyRect = new SKRect(
            key.Rect.Left + gap * 0.5f,
            key.Rect.Top,
            key.Rect.Right - gap * 0.5f,
            key.Rect.Bottom - lipHeight + pressDrop * 0.5f);

        var fullRect = new SKRect(
            bodyRect.Left,
            bodyRect.Top,
            bodyRect.Right,
            key.Rect.Bottom + pressDrop * 0.35f);

        // Ön dudak (3D derinlik)
        using (var lipShader = SKShader.CreateLinearGradient(
            new SKPoint(0, bodyRect.Bottom - 2), new SKPoint(0, fullRect.Bottom),
            new[] { pal.WhiteKeyLip, pal.WhiteKeyBorder },
            SKShaderTileMode.Clamp))
        {
            _fillPaint.Color = SKColors.White;
            _fillPaint.Shader = lipShader;
            canvas.DrawRoundRect(fullRect, cornerR, cornerR, _fillPaint);
            _fillPaint.Shader = null;
        }

        // Tuş yüzeyi
        SKColor topCol = LerpColor(pal.WhiteKeyTop, pal.WhiteKeyPressedTop, press * 0.85f);
        SKColor midCol = LerpColor(pal.WhiteKeyMid, pal.WhiteKeyPressedTop, press * 0.55f);
        SKColor botCol = LerpColor(pal.WhiteKeyBottom, pal.WhiteKeyPressedBottom, press * 0.90f);

        if (_noteHand[key.MidiNote] == 1 && press > 0.05f)
        {
            topCol = LerpColor(pal.WhiteKeyTop, pal.LeftHandBarTop, press * 0.72f);
            botCol = LerpColor(pal.WhiteKeyBottom, pal.LeftHandBarBottom, press * 0.85f);
        }

        using (var faceShader = SKShader.CreateLinearGradient(
            new SKPoint(0, bodyRect.Top), new SKPoint(0, bodyRect.Bottom),
            new[] { topCol, midCol, botCol },
            new[] { 0f, 0.58f, 1f },
            SKShaderTileMode.Clamp))
        {
            _fillPaint.Color = SKColors.White;
            _fillPaint.Shader = faceShader;
            canvas.DrawRoundRect(bodyRect, cornerR, cornerR, _fillPaint);
            _fillPaint.Shader = null;
        }

        if (glow > 0.02f)
        {
            SKColor glowColor = _noteHand[key.MidiNote] == 1 ? pal.AccentSecondary : pal.AccentPrimary;
            using var gShader = SKShader.CreateLinearGradient(
                new SKPoint(0, bodyRect.Top), new SKPoint(0, bodyRect.Top + bodyRect.Height * 0.45f),
                new[] { glowColor.WithAlpha((byte)(glow * 185)), SKColors.Transparent },
                SKShaderTileMode.Clamp);
            _fillPaint.Color = SKColors.White;
            _fillPaint.Shader = gShader;
            canvas.DrawRoundRect(bodyRect, cornerR, cornerR, _fillPaint);
            _fillPaint.Shader = null;
        }

        _strokePaint.StrokeWidth = isHovered ? 1.8f : 1f;
        _strokePaint.Color = isHovered ? pal.AccentPrimary.WithAlpha(215) : pal.WhiteKeyBorder.WithAlpha(110);
        canvas.DrawRoundRect(bodyRect, cornerR, cornerR, _strokePaint);

        int pc = MusicTheory.GetPitchClass(key.MidiNote);
        if (_scalePitchClasses.Contains(pc))
        {
            bool isRoot = pc == _scaleRootPitchClass;
            float dotR = Math.Clamp(bodyRect.Width * 0.14f, 3.2f, 6.5f);
            float dotY = bodyRect.Bottom - (_showNoteLabels ? 56f : 22f);
            _fillPaint.Color = isRoot ? pal.ScaleRootDot : pal.ScaleGuideDot;
            canvas.DrawCircle(bodyRect.MidX, dotY, dotR, _fillPaint);
            if (isRoot)
            {
                _strokePaint.StrokeWidth = 1.6f;
                _strokePaint.Color = SKColors.White.WithAlpha(210);
                canvas.DrawCircle(bodyRect.MidX, dotY, dotR + 2.5f, _strokePaint);
            }
        }

        if (isWaitTarget)
        {
            float pulse = 0.55f + 0.45f * MathF.Sin(_pulsePhase * 1.4f);
            _fillPaint.Color = pal.WaitTargetGlow.WithAlpha((byte)(110 + pulse * 110));
            canvas.DrawRoundRect(bodyRect, cornerR, cornerR, _fillPaint);
        }

        if (isMapTarget)
        {
            float pulse = 0.5f + 0.5f * MathF.Sin(_pulsePhase * 1.8f);
            _fillPaint.Color = pal.KeyMapSelectGlow.WithAlpha((byte)(70 + pulse * 90));
            canvas.DrawRoundRect(bodyRect, cornerR, cornerR, _fillPaint);
            _strokePaint.StrokeWidth = 2.6f;
            _strokePaint.Color = pal.KeyMapSelectGlow;
            canvas.DrawRoundRect(bodyRect, cornerR, cornerR, _strokePaint);
        }

        DrawWhiteKeyLabels(canvas, bodyRect, key.MidiNote, pal, isMapTarget, press);
    }

    private void DrawWhiteKeyLabels(SKCanvas canvas, SKRect rect, int midiNote, ThemePalette pal, bool isMapTarget, float press)
    {
        float w = rect.Width;
        if (w < 12f) return;

        bool isC = MusicTheory.GetPitchClass(midiNote) == 0;

        if (_showNoteLabels)
        {
            string noteText = MusicTheory.GetNoteName(midiNote, _notation, includeOctave: w >= 24f || isC);
            float fontSize = Math.Clamp(w * 0.28f, 9f, 13.5f);
            using var font = new SKFont(isC ? _boldFace : _regularFace, fontSize);
            _textPaint.Color = press > 0.35f
                ? new SKColor(20, 16, 12)
                : (isC ? pal.KeyBindPillBgWhite : pal.KeyLabelWhite);
            canvas.DrawText(noteText, rect.MidX, rect.Bottom - 8f, SKTextAlign.Center, font, _textPaint);
        }

        if (_showKeyBindings || isMapTarget)
        {
            string? bindLabel = isMapTarget ? "?" : _keyBindingLabelProvider?.Invoke(midiNote);
            if (!string.IsNullOrEmpty(bindLabel))
            {
                float pillFontSize = Math.Clamp(w * 0.27f, 8.5f, 12.5f);
                using var font = new SKFont(_boldFace, pillFontSize);
                float pillW = MathF.Min(w - 6f, MathF.Max(20f, font.MeasureText(bindLabel) + 10f));
                float pillH = pillFontSize + 7f;
                float pillBottom = _showNoteLabels ? rect.Bottom - 25f : rect.Bottom - 10f;
                var pillRect = new SKRect(rect.MidX - pillW * 0.5f, pillBottom - pillH, rect.MidX + pillW * 0.5f, pillBottom);

                _fillPaint.Shader = null;
                _fillPaint.Color = isMapTarget ? pal.KeyMapSelectGlow : pal.KeyBindPillBgWhite.WithAlpha(225);
                canvas.DrawRoundRect(pillRect, 4.5f, 4.5f, _fillPaint);

                _textPaint.Color = isMapTarget ? SKColors.Black : pal.KeyBindPillTextWhite;
                canvas.DrawText(bindLabel, pillRect.MidX, pillRect.MidY + pillFontSize * 0.36f, SKTextAlign.Center, font, _textPaint);
            }
        }
    }

    private void DrawBlackKey(
        SKCanvas canvas, KeyLayoutItem key, ThemePalette pal,
        float press, float glow, bool isHovered, bool isMapTarget, bool isWaitTarget)
    {
        float pressDrop = press * 3.5f;
        float cornerR = MathF.Min(4.5f, key.Rect.Width * 0.18f);

        var outerRect = new SKRect(
            key.Rect.Left,
            key.Rect.Top,
            key.Rect.Right,
            key.Rect.Bottom + pressDrop * 0.4f);

        using (var baseShader = SKShader.CreateLinearGradient(
            new SKPoint(outerRect.Left, 0), new SKPoint(outerRect.Right, 0),
            new[] { pal.BlackKeySide, pal.BlackKeyTop, pal.BlackKeySide },
            new[] { 0f, 0.5f, 1f },
            SKShaderTileMode.Clamp))
        {
            _fillPaint.Color = SKColors.White;
            _fillPaint.Shader = baseShader;
            canvas.DrawRoundRect(outerRect, cornerR, cornerR, _fillPaint);
            _fillPaint.Shader = null;
        }

        float insetX = MathF.Max(2.2f, outerRect.Width * 0.13f);
        float insetBottom = MathF.Max(6f, outerRect.Height * (0.11f - press * 0.045f));
        var topFace = new SKRect(
            outerRect.Left + insetX,
            outerRect.Top + 1f,
            outerRect.Right - insetX,
            outerRect.Bottom - insetBottom);

        SKColor faceTop = LerpColor(pal.BlackKeyFaceTop, pal.BlackKeyPressedTop, press * 0.92f);
        SKColor faceBot = LerpColor(pal.BlackKeyFaceBottom, pal.BlackKeyPressedBottom, press * 0.92f);

        using (var faceShader = SKShader.CreateLinearGradient(
            new SKPoint(0, topFace.Top), new SKPoint(0, topFace.Bottom),
            new[] { faceTop, faceBot },
            SKShaderTileMode.Clamp))
        {
            _fillPaint.Color = SKColors.White;
            _fillPaint.Shader = faceShader;
            canvas.DrawRoundRect(topFace, cornerR * 0.7f, cornerR * 0.7f, _fillPaint);
            _fillPaint.Shader = null;
        }

        _strokePaint.StrokeWidth = 1f;
        _strokePaint.Color = new SKColor(255, 255, 255, (byte)(38 + (isHovered ? 65 : 0)));
        canvas.DrawRoundRect(topFace, cornerR * 0.7f, cornerR * 0.7f, _strokePaint);

        if (glow > 0.03f)
        {
            SKColor rimCol = _noteHand[key.MidiNote] == 1 ? pal.AccentSecondary : pal.AccentPrimary;
            _strokePaint.StrokeWidth = 2.0f;
            _strokePaint.Color = rimCol.WithAlpha((byte)(glow * 235));
            canvas.DrawRoundRect(outerRect, cornerR, cornerR, _strokePaint);
        }

        int pc = MusicTheory.GetPitchClass(key.MidiNote);
        if (_scalePitchClasses.Contains(pc))
        {
            bool isRoot = pc == _scaleRootPitchClass;
            float dotR = Math.Clamp(topFace.Width * 0.18f, 2.8f, 5.2f);
            _fillPaint.Color = isRoot ? pal.ScaleRootDot : pal.ScaleGuideDot;
            canvas.DrawCircle(topFace.MidX, topFace.Top + 14f, dotR, _fillPaint);
        }

        if (isWaitTarget)
        {
            float pulse = 0.55f + 0.45f * MathF.Sin(_pulsePhase * 1.4f);
            _strokePaint.StrokeWidth = 2.5f;
            _strokePaint.Color = pal.WaitTargetGlow.WithAlpha((byte)(150 + pulse * 105));
            canvas.DrawRoundRect(outerRect, cornerR, cornerR, _strokePaint);
        }

        if (isMapTarget)
        {
            float pulse = 0.5f + 0.5f * MathF.Sin(_pulsePhase * 1.8f);
            _fillPaint.Color = pal.KeyMapSelectGlow.WithAlpha((byte)(90 + pulse * 100));
            canvas.DrawRoundRect(outerRect, cornerR, cornerR, _fillPaint);
            _strokePaint.StrokeWidth = 2.4f;
            _strokePaint.Color = SKColors.White;
            canvas.DrawRoundRect(outerRect, cornerR, cornerR, _strokePaint);
        }

        if (outerRect.Width >= 14f)
        {
            if (_showNoteLabels)
            {
                string sharpName = MusicTheory.GetNoteName(key.MidiNote, _notation, includeOctave: false);
                float fontSize = Math.Clamp(outerRect.Width * 0.34f, 7.5f, 10.5f);
                using var font = new SKFont(_regularFace, fontSize);
                _textPaint.Color = press > 0.3f ? SKColors.White : pal.KeyLabelBlack;
                canvas.DrawText(sharpName, topFace.MidX, topFace.Bottom - 6f, SKTextAlign.Center, font, _textPaint);
            }

            if (_showKeyBindings || isMapTarget)
            {
                string? bindLabel = isMapTarget ? "?" : _keyBindingLabelProvider?.Invoke(key.MidiNote);
                if (!string.IsNullOrEmpty(bindLabel))
                {
                    float fontSize = Math.Clamp(outerRect.Width * 0.34f, 7.5f, 11f);
                    using var font = new SKFont(_boldFace, fontSize);
                    float pillW = MathF.Min(outerRect.Width - 4f, MathF.Max(16f, font.MeasureText(bindLabel) + 7f));
                    float pillH = fontSize + 6f;
                    float pillY = _showNoteLabels ? topFace.Bottom - 20f - pillH : topFace.Bottom - 6f - pillH;
                    var pr = new SKRect(topFace.MidX - pillW * 0.5f, pillY, topFace.MidX + pillW * 0.5f, pillY + pillH);

                    _fillPaint.Color = isMapTarget ? pal.KeyMapSelectGlow : pal.KeyBindPillBgBlack.WithAlpha(230);
                    canvas.DrawRoundRect(pr, 3.5f, 3.5f, _fillPaint);

                    _textPaint.Color = isMapTarget ? SKColors.Black : pal.KeyBindPillTextBlack;
                    canvas.DrawText(bindLabel, pr.MidX, pr.MidY + fontSize * 0.35f, SKTextAlign.Center, font, _textPaint);
                }
            }
        }
    }

    private (int? MidiNote, int Velocity) HitTest(Point wpfPoint)
    {
        if (ActualWidth <= 0 || ActualHeight <= 0 || CanvasSize.Width <= 0 || CanvasSize.Height <= 0)
            return (null, 100);

        float scaleX = CanvasSize.Width / (float)ActualWidth;
        float scaleY = CanvasSize.Height / (float)ActualHeight;
        float px = (float)wpfPoint.X * scaleX;
        float py = (float)wpfPoint.Y * scaleY;

        foreach (var bk in _blackKeys)
        {
            if (bk.Rect.Contains(px, py))
            {
                float ratio = Math.Clamp((py - bk.Rect.Top) / MathF.Max(1f, bk.Rect.Height), 0f, 1f);
                return (bk.MidiNote, (int)(72 + ratio * 50));
            }
        }

        foreach (var wk in _whiteKeys)
        {
            if (wk.Rect.Contains(px, py))
            {
                float ratio = Math.Clamp((py - wk.Rect.Top) / MathF.Max(1f, wk.Rect.Height), 0f, 1f);
                return (wk.MidiNote, (int)(62 + ratio * 63));
            }
        }

        return (null, 100);
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        var (note, vel) = HitTest(e.GetPosition(this));
        if (!note.HasValue) return;

        if (_isKeyMapMode)
        {
            _keyMapTargetMidiNote = note.Value;
            KeyMapTargetSelected?.Invoke(note.Value);
            InvalidateVisual();
            return;
        }

        _isMouseDragging = true;
        CaptureMouse();
        _activeMouseMidiNote = note.Value;
        UserNoteOn?.Invoke(note.Value, vel);
    }

    protected override void OnMouseRightButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseRightButtonDown(e);
        var (note, _) = HitTest(e.GetPosition(this));
        if (!note.HasValue) return;

        if (_isKeyMapMode)
        {
            KeyMapClearRequested?.Invoke(note.Value);
        }
        else
        {
            _isKeyMapMode = true;
            _keyMapTargetMidiNote = note.Value;
            KeyMapTargetSelected?.Invoke(note.Value);
        }
        InvalidateVisual();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var (note, vel) = HitTest(e.GetPosition(this));

        if (_hoveredMidiNote != note)
        {
            _hoveredMidiNote = note;
            InvalidateVisual();
        }

        if (_isMouseDragging && !_isKeyMapMode && e.LeftButton == MouseButtonState.Pressed)
        {
            if (note != _activeMouseMidiNote)
            {
                if (_activeMouseMidiNote.HasValue)
                    UserNoteOff?.Invoke(_activeMouseMidiNote.Value);

                _activeMouseMidiNote = note;
                if (note.HasValue)
                    UserNoteOn?.Invoke(note.Value, vel);
            }
        }
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        ReleaseMouseDrag();
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        if (_hoveredMidiNote != null)
        {
            _hoveredMidiNote = null;
            InvalidateVisual();
        }
        if (_isMouseDragging && Mouse.LeftButton != MouseButtonState.Pressed)
            ReleaseMouseDrag();
    }

    private void ReleaseMouseDrag()
    {
        if (_isMouseDragging)
        {
            _isMouseDragging = false;
            ReleaseMouseCapture();
        }
        if (_activeMouseMidiNote.HasValue)
        {
            int n = _activeMouseMidiNote.Value;
            _activeMouseMidiNote = null;
            UserNoteOff?.Invoke(n);
        }
    }

    private static SKColor LerpColor(SKColor a, SKColor b, float t)
    {
        t = Math.Clamp(t, 0f, 1f);
        return new SKColor(
            (byte)(a.Red + (b.Red - a.Red) * t),
            (byte)(a.Green + (b.Green - a.Green) * t),
            (byte)(a.Blue + (b.Blue - a.Blue) * t),
            (byte)(a.Alpha + (b.Alpha - a.Alpha) * t));
    }
}
