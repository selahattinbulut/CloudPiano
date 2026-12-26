using System;
using CloudPiano.Audio;
using CloudPiano.Models;
using SkiaSharp;
using SkiaSharp.Views.Desktop;
using SkiaSharp.Views.WPF;

namespace CloudPiano.Rendering;

/// <summary>
/// Sıfır-blur, ultra hafif OLED osiloskop ve stereo peak-hold VU metre.
/// Sessizlikte otomatik uyur, ses geldiğinde 60 FPS akıcı tepki verir.
/// </summary>
public sealed class StudioMeterControl : SKElement
{
    private readonly float[] _scopeBuffer = new float[StudioMasterRack.ScopeLength];
    private StudioMasterRack? _masterRack;
    private ThemePalette _palette = ThemePalette.For(PianoTheme.ClassicGrand);
    private float _peakHoldL;
    private float _peakHoldR;
    private bool _wasActive = true;

    private readonly SKPaint _fillPaint = new() { IsAntialias = true, Style = SKPaintStyle.Fill };
    private readonly SKPaint _strokePaint = new() { IsAntialias = true, Style = SKPaintStyle.Stroke };

    public StudioMeterControl()
    {
        Focusable = false;
    }

    public void AttachMasterRack(StudioMasterRack rack) => _masterRack = rack;

    public void SetTheme(PianoTheme theme)
    {
        _palette = ThemePalette.For(theme);
        _wasActive = true;
        InvalidateVisual();
    }

    public void RefreshFrame()
    {
        if (_masterRack == null) return;

        float l = _masterRack.LeftMeter;
        float r = _masterRack.RightMeter;
        _peakHoldL = l > _peakHoldL ? l : MathF.Max(0f, _peakHoldL - 0.015f);
        _peakHoldR = r > _peakHoldR ? r : MathF.Max(0f, _peakHoldR - 0.015f);

        bool active = l > 0.001f || r > 0.001f || _peakHoldL > 0.001f || _peakHoldR > 0.001f;
        if (!active && !_wasActive)
            return;

        _wasActive = active;
        _masterRack.CopyScope(_scopeBuffer);
        InvalidateVisual();
    }

    protected override void OnPaintSurface(SKPaintSurfaceEventArgs e)
    {
        base.OnPaintSurface(e);
        var canvas = e.Surface.Canvas;
        int w = e.Info.Width;
        int h = e.Info.Height;
        canvas.Clear(SKColors.Transparent);
        if (w <= 8 || h <= 8) return;

        var pal = _palette;
        var bounds = new SKRect(0, 0, w, h);

        using (var bgShader = SKShader.CreateLinearGradient(
            new SKPoint(0, 0), new SKPoint(0, h),
            new[] { pal.ScopeBgTop, pal.ScopeBgBottom },
            SKShaderTileMode.Clamp))
        {
            _fillPaint.Color = SKColors.White;
            _fillPaint.Shader = bgShader;
            canvas.DrawRoundRect(bounds, 8f, 8f, _fillPaint);
            _fillPaint.Shader = null;
        }

        _strokePaint.StrokeWidth = 1f;
        _strokePaint.Color = pal.AccentPrimary.WithAlpha(55);
        canvas.DrawRoundRect(new SKRect(0.5f, 0.5f, w - 0.5f, h - 0.5f), 8f, 8f, _strokePaint);

        float vuSectionW = 34f;
        float scopeW = MathF.Max(40f, w - vuSectionW - 10f);
        float midY = h * 0.5f;

        _strokePaint.Color = pal.AccentPrimary.WithAlpha(24);
        canvas.DrawLine(6, midY, scopeW, midY, _strokePaint);
        canvas.DrawLine(6, h * 0.25f, scopeW, h * 0.25f, _strokePaint);
        canvas.DrawLine(6, h * 0.75f, scopeW, h * 0.75f, _strokePaint);

        using var pathBuilder = new SKPathBuilder();
        using var fillBuilder = new SKPathBuilder();
        float xStart = 6f;
        float xStep = (scopeW - xStart) / (_scopeBuffer.Length - 1);
        float ampH = h * 0.43f;

        fillBuilder.MoveTo(xStart, midY);
        for (int i = 0; i < _scopeBuffer.Length; i++)
        {
            float x = xStart + i * xStep;
            float y = midY - Math.Clamp(_scopeBuffer[i] * 1.45f, -1f, 1f) * ampH;
            if (i == 0) pathBuilder.MoveTo(x, y);
            else pathBuilder.LineTo(x, y);
            fillBuilder.LineTo(x, y);
        }
        fillBuilder.LineTo(scopeW, midY);
        fillBuilder.Close();

        using var path = pathBuilder.Detach();
        using var fillPath = fillBuilder.Detach();

        _fillPaint.Color = pal.ScopeFill;
        canvas.DrawPath(fillPath, _fillPaint);

        // Sıfır CPU blur -> çift katmanlı OLED fosfor izi
        _strokePaint.StrokeWidth = 3.8f;
        _strokePaint.Color = pal.ScopeTrace.WithAlpha(62);
        canvas.DrawPath(path, _strokePaint);

        _strokePaint.StrokeWidth = 1.6f;
        _strokePaint.Color = pal.ScopeTrace;
        canvas.DrawPath(path, _strokePaint);

        float vuX = scopeW + 8f;
        float barW = 9f;
        float topY = 8f;
        float botY = h - 8f;
        float meterL = _masterRack?.LeftMeter ?? 0f;
        float meterR = _masterRack?.RightMeter ?? 0f;

        DrawVuBar(canvas, vuX, topY, barW, botY - topY, meterL, _peakHoldL, pal);
        DrawVuBar(canvas, vuX + barW + 4f, topY, barW, botY - topY, meterR, _peakHoldR, pal);
    }

    private void DrawVuBar(SKCanvas canvas, float x, float y, float w, float h, float level, float peakHold, ThemePalette pal)
    {
        const int segments = 12;
        float gap = 2f;
        float segH = (h - gap * (segments - 1)) / segments;
        float scaled = MathF.Pow(Math.Clamp(level * 1.35f, 0f, 1f), 0.72f);
        float peakScaled = MathF.Pow(Math.Clamp(peakHold * 1.35f, 0f, 1f), 0.72f);
        int litCount = (int)MathF.Round(scaled * segments);
        int peakIdx = (int)MathF.Round(peakScaled * segments) - 1;

        _fillPaint.Shader = null;
        for (int i = 0; i < segments; i++)
        {
            float segY = y + h - (i + 1) * segH - i * gap;
            bool isLit = i < litCount || i == peakIdx;

            SKColor activeCol = i >= 10
                ? SKColor.Parse("#FF4D6D")
                : (i >= 7 ? SKColor.Parse("#FFB74D") : pal.AccentPrimary);

            _fillPaint.Color = isLit ? activeCol : activeCol.WithAlpha(28);
            canvas.DrawRoundRect(new SKRect(x, segY, x + w, segY + segH), 1.8f, 1.8f, _fillPaint);
        }
    }
}
