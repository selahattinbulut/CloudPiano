using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Input;

namespace CloudPiano.Input;

/// <summary>
/// Windows aktif klavye düzenine (ör. Türkçe Q) göre tuş etiketlerini (Ğ, Ü, Ş, İ, Ö, Ç, 1, Q...) doğru döndürür.
/// </summary>
public static class KeyLabelHelper
{
    [DllImport("user32.dll")]
    private static extern uint MapVirtualKey(uint uCode, uint uMapType);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int ToUnicode(
        uint wVirtKey,
        uint wScanCode,
        byte[] lpKeyState,
        [Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pwszBuff,
        int cchBuff,
        uint wFlags);

    public static string FormatBinding(Key key, bool shift)
    {
        string baseLabel = GetKeyDisplayLabel(key);
        return shift ? $"S+{baseLabel}" : baseLabel;
    }

    public static string GetKeyDisplayLabel(Key key)
    {
        switch (key)
        {
            case Key.Space: return "SPACE";
            case Key.Tab: return "TAB";
            case Key.Return: return "ENT";
            case Key.Back: return "BKSP";
            case Key.Escape: return "ESC";
            case Key.Left: return "←";
            case Key.Right: return "→";
            case Key.Up: return "↑";
            case Key.Down: return "↓";
            case Key.D0: return "0";
            case Key.D1: return "1";
            case Key.D2: return "2";
            case Key.D3: return "3";
            case Key.D4: return "4";
            case Key.D5: return "5";
            case Key.D6: return "6";
            case Key.D7: return "7";
            case Key.D8: return "8";
            case Key.D9: return "9";
            case Key.NumPad0: return "N0";
            case Key.NumPad1: return "N1";
            case Key.NumPad2: return "N2";
            case Key.NumPad3: return "N3";
            case Key.NumPad4: return "N4";
            case Key.NumPad5: return "N5";
            case Key.NumPad6: return "N6";
            case Key.NumPad7: return "N7";
            case Key.NumPad8: return "N8";
            case Key.NumPad9: return "N9";
            case Key.Add: return "N+";
            case Key.Subtract: return "N-";
            case Key.Multiply: return "N*";
            case Key.Divide: return "N/";
        }

        if (key >= Key.F1 && key <= Key.F12)
            return key.ToString();

        int vk = KeyInterop.VirtualKeyFromKey(key);
        if (vk > 0)
        {
            uint scanCode = MapVirtualKey((uint)vk, 0);
            var sb = new StringBuilder(4);
            var state = new byte[256];
            int res = ToUnicode((uint)vk, scanCode, state, sb, sb.Capacity, 0);
            if (res > 0)
            {
                string ch = sb.ToString().Trim();
                if (!string.IsNullOrEmpty(ch) && !char.IsControl(ch[0]))
                    return ch.ToUpperInvariant();
            }
        }

        return key.ToString().Replace("Oem", "");
    }
}
