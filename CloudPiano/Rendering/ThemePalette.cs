using CloudPiano.Models;
using SkiaSharp;

namespace CloudPiano.Rendering;

public sealed class ThemePalette
{
    public SKColor CanvasTop { get; init; }
    public SKColor CanvasBottom { get; init; }
    public SKColor GridLine { get; init; }
    public SKColor OctaveLine { get; init; }
    public SKColor KeybedTop { get; init; }
    public SKColor KeybedFeltTop { get; init; }
    public SKColor KeybedFeltBottom { get; init; }
    public SKColor KeybedGlow { get; init; }

    public SKColor WhiteKeyTop { get; init; }
    public SKColor WhiteKeyMid { get; init; }
    public SKColor WhiteKeyBottom { get; init; }
    public SKColor WhiteKeyLip { get; init; }
    public SKColor WhiteKeyBorder { get; init; }
    public SKColor WhiteKeyPressedTop { get; init; }
    public SKColor WhiteKeyPressedBottom { get; init; }

    public SKColor BlackKeyTop { get; init; }
    public SKColor BlackKeyFaceTop { get; init; }
    public SKColor BlackKeyFaceBottom { get; init; }
    public SKColor BlackKeySide { get; init; }
    public SKColor BlackKeyPressedTop { get; init; }
    public SKColor BlackKeyPressedBottom { get; init; }

    public SKColor AccentPrimary { get; init; }
    public SKColor AccentSecondary { get; init; }
    public SKColor RightHandBarTop { get; init; }
    public SKColor RightHandBarBottom { get; init; }
    public SKColor LeftHandBarTop { get; init; }
    public SKColor LeftHandBarBottom { get; init; }
    public SKColor BlackNoteBarTop { get; init; }
    public SKColor BlackNoteBarBottom { get; init; }

    public SKColor KeyLabelWhite { get; init; }
    public SKColor KeyLabelBlack { get; init; }
    public SKColor KeyBindPillBgWhite { get; init; }
    public SKColor KeyBindPillTextWhite { get; init; }
    public SKColor KeyBindPillBgBlack { get; init; }
    public SKColor KeyBindPillTextBlack { get; init; }

    public SKColor ScaleGuideDot { get; init; }
    public SKColor ScaleRootDot { get; init; }
    public SKColor WaitTargetGlow { get; init; }
    public SKColor KeyMapSelectGlow { get; init; }

    public SKColor ScopeBgTop { get; init; }
    public SKColor ScopeBgBottom { get; init; }
    public SKColor ScopeTrace { get; init; }
    public SKColor ScopeFill { get; init; }

    public static ThemePalette For(PianoTheme theme) => theme == PianoTheme.ModernNeon
        ? CreateModernNeon()
        : CreateClassicGrand();

    private static ThemePalette CreateClassicGrand() => new()
    {
        CanvasTop = SKColor.Parse("#0B0A0D"),
        CanvasBottom = SKColor.Parse("#17131A"),
        GridLine = SKColor.Parse("#18E2B466"),
        OctaveLine = SKColor.Parse("#2CE2B466"),

        KeybedTop = SKColor.Parse("#120E10"),
        KeybedFeltTop = SKColor.Parse("#9E1826"),
        KeybedFeltBottom = SKColor.Parse("#5E0B13"),
        KeybedGlow = SKColor.Parse("#FFE6B35A"),

        WhiteKeyTop = SKColor.Parse("#FAF6EE"),
        WhiteKeyMid = SKColor.Parse("#F2ECE0"),
        WhiteKeyBottom = SKColor.Parse("#E3DAC8"),
        WhiteKeyLip = SKColor.Parse("#C4B9A3"),
        WhiteKeyBorder = SKColor.Parse("#544A3D"),
        WhiteKeyPressedTop = SKColor.Parse("#FFE4A8"),
        WhiteKeyPressedBottom = SKColor.Parse("#E5A949"),

        BlackKeyTop = SKColor.Parse("#1B191E"),
        BlackKeyFaceTop = SKColor.Parse("#38343E"),
        BlackKeyFaceBottom = SKColor.Parse("#161519"),
        BlackKeySide = SKColor.Parse("#0A090C"),
        BlackKeyPressedTop = SKColor.Parse("#C48A32"),
        BlackKeyPressedBottom = SKColor.Parse("#634114"),

        AccentPrimary = SKColor.Parse("#F2BE63"),
        AccentSecondary = SKColor.Parse("#E25A78"),

        RightHandBarTop = SKColor.Parse("#FFE08A"),
        RightHandBarBottom = SKColor.Parse("#CC7A1F"),
        LeftHandBarTop = SKColor.Parse("#F57A96"),
        LeftHandBarBottom = SKColor.Parse("#9E2546"),
        BlackNoteBarTop = SKColor.Parse("#FFD060"),
        BlackNoteBarBottom = SKColor.Parse("#B25A14"),

        KeyLabelWhite = SKColor.Parse("#5C5142"),
        KeyLabelBlack = SKColor.Parse("#C5BAA8"),
        KeyBindPillBgWhite = SKColor.Parse("#24201C"),
        KeyBindPillTextWhite = SKColor.Parse("#F6D28B"),
        KeyBindPillBgBlack = SKColor.Parse("#3A2B18"),
        KeyBindPillTextBlack = SKColor.Parse("#FFE19C"),

        ScaleGuideDot = SKColor.Parse("#D8A64A"),
        ScaleRootDot = SKColor.Parse("#FF5E7E"),
        WaitTargetGlow = SKColor.Parse("#3EE68A"),
        KeyMapSelectGlow = SKColor.Parse("#FFB830"),

        ScopeBgTop = SKColor.Parse("#0C0A0E"),
        ScopeBgBottom = SKColor.Parse("#17131A"),
        ScopeTrace = SKColor.Parse("#F5C469"),
        ScopeFill = SKColor.Parse("#3AF5C469")
    };

    private static ThemePalette CreateModernNeon() => new()
    {
        CanvasTop = SKColor.Parse("#070A12"),
        CanvasBottom = SKColor.Parse("#10182B"),
        GridLine = SKColor.Parse("#1A00E5FF"),
        OctaveLine = SKColor.Parse("#307C4DFF"),

        KeybedTop = SKColor.Parse("#080B14"),
        KeybedFeltTop = SKColor.Parse("#00D8FF"),
        KeybedFeltBottom = SKColor.Parse("#6E38FF"),
        KeybedGlow = SKColor.Parse("#FF00E5FF"),

        WhiteKeyTop = SKColor.Parse("#F6FAFF"),
        WhiteKeyMid = SKColor.Parse("#E8F0FC"),
        WhiteKeyBottom = SKColor.Parse("#D3E0F2"),
        WhiteKeyLip = SKColor.Parse("#A7B9D4"),
        WhiteKeyBorder = SKColor.Parse("#334460"),
        WhiteKeyPressedTop = SKColor.Parse("#9AF6FF"),
        WhiteKeyPressedBottom = SKColor.Parse("#00B4E6"),

        BlackKeyTop = SKColor.Parse("#141926"),
        BlackKeyFaceTop = SKColor.Parse("#2B334A"),
        BlackKeyFaceBottom = SKColor.Parse("#101420"),
        BlackKeySide = SKColor.Parse("#070910"),
        BlackKeyPressedTop = SKColor.Parse("#B96BFF"),
        BlackKeyPressedBottom = SKColor.Parse("#5B21B6"),

        AccentPrimary = SKColor.Parse("#00E5FF"),
        AccentSecondary = SKColor.Parse("#C06BFF"),

        RightHandBarTop = SKColor.Parse("#59F5FF"),
        RightHandBarBottom = SKColor.Parse("#0082C8"),
        LeftHandBarTop = SKColor.Parse("#D580FF"),
        LeftHandBarBottom = SKColor.Parse("#6A1FD6"),
        BlackNoteBarTop = SKColor.Parse("#FF6BD6"),
        BlackNoteBarBottom = SKColor.Parse("#8B1FB8"),

        KeyLabelWhite = SKColor.Parse("#3D4D66"),
        KeyLabelBlack = SKColor.Parse("#B6C5E0"),
        KeyBindPillBgWhite = SKColor.Parse("#131C2E"),
        KeyBindPillTextWhite = SKColor.Parse("#4CEBFF"),
        KeyBindPillBgBlack = SKColor.Parse("#221738"),
        KeyBindPillTextBlack = SKColor.Parse("#E2A8FF"),

        ScaleGuideDot = SKColor.Parse("#00E5FF"),
        ScaleRootDot = SKColor.Parse("#FF47B3"),
        WaitTargetGlow = SKColor.Parse("#36F59C"),
        KeyMapSelectGlow = SKColor.Parse("#00E5FF"),

        ScopeBgTop = SKColor.Parse("#080C16"),
        ScopeBgBottom = SKColor.Parse("#111A2E"),
        ScopeTrace = SKColor.Parse("#00E5FF"),
        ScopeFill = SKColor.Parse("#3800E5FF")
    };
}
