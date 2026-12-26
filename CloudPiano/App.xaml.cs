using System;
using System.IO;
using System.Windows;
using System.Windows.Media;
using CloudPiano.Models;

namespace CloudPiano;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        DispatcherUnhandledException += (_, args) =>
        {
            LogCrash("DispatcherUnhandledException", args.Exception);
        };
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            if (args.ExceptionObject is Exception ex)
                LogCrash("AppDomainUnhandledException", ex);
        };
        base.OnStartup(e);
    }

    private static void LogCrash(string kind, Exception ex)
    {
        try
        {
            string dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "CloudPiano");
            Directory.CreateDirectory(dir);
            File.AppendAllText(Path.Combine(dir, "error.log"),
                $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {kind}: {ex}\r\n\r\n");
        }
        catch { }
    }

    public static void ApplyWpfTheme(PianoTheme theme)
    {
        var res = Current.Resources;
        if (theme == PianoTheme.ModernNeon)
        {
            SetBrush(res, "BgRootBrush", "#070A12");
            SetBrush(res, "BgHeaderBrush", "#0B101D");
            SetBrush(res, "BgCardBrush", "#101729");
            SetBrush(res, "BgCardAltBrush", "#162038");
            SetBrush(res, "BgInputBrush", "#0A0F1C");
            SetBrush(res, "BorderSubtleBrush", "#22304F");
            SetBrush(res, "BorderAccentBrush", "#1B5B78");
            SetBrush(res, "TextPrimaryBrush", "#EDF4FF");
            SetBrush(res, "TextSecondaryBrush", "#93A8CC");
            SetBrush(res, "TextMutedBrush", "#5B6F94");
            SetBrush(res, "AccentBrush", "#00E5FF");
            SetBrush(res, "AccentHoverBrush", "#66F2FF");
            SetBrush(res, "AccentSoftBrush", "#2800E5FF");
            SetBrush(res, "AccentSecondaryBrush", "#C06BFF");
            SetBrush(res, "OledBgBrush", "#060911");
        }
        else
        {
            SetBrush(res, "BgRootBrush", "#0B0A0D");
            SetBrush(res, "BgHeaderBrush", "#121015");
            SetBrush(res, "BgCardBrush", "#17141B");
            SetBrush(res, "BgCardAltBrush", "#1F1B24");
            SetBrush(res, "BgInputBrush", "#100E13");
            SetBrush(res, "BorderSubtleBrush", "#2F2835");
            SetBrush(res, "BorderAccentBrush", "#634C2C");
            SetBrush(res, "TextPrimaryBrush", "#F5EFE4");
            SetBrush(res, "TextSecondaryBrush", "#B0A28F");
            SetBrush(res, "TextMutedBrush", "#756958");
            SetBrush(res, "AccentBrush", "#EBB95E");
            SetBrush(res, "AccentHoverBrush", "#F8D184");
            SetBrush(res, "AccentSoftBrush", "#2CEBB95E");
            SetBrush(res, "AccentSecondaryBrush", "#E25A78");
            SetBrush(res, "OledBgBrush", "#0A080C");
        }
    }

    private static void SetBrush(ResourceDictionary res, string key, string hex)
    {
        var color = (Color)ColorConverter.ConvertFromString(hex);
        res[key] = new SolidColorBrush(color);
    }
}
