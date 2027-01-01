using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Win32;

namespace YTdwn
{
    /// <summary>Colors the window to match the Windows light or dark app mode, and follows it when it changes.</summary>
    static class Theme
    {
        // Key, light, dark. The same palette as Stem Splitter.
        static readonly string[,] Palette = {
            { "Paper",      "#E9ECEE", "#15191C" },
            { "Surface",    "#F8F9FA", "#1E2428" },
            { "Well",       "#DDE2E5", "#12161A" },
            { "Line",       "#C9D0D5", "#323A40" },
            { "Ink",        "#1A2126", "#E8ECEE" },
            { "Muted",      "#53606A", "#9AA7B0" },
            { "Accent",     "#14606B", "#63C3CF" },
            { "OnAccent",   "#FFFFFF", "#0C1D20" },
            { "AccentSoft", "#E1EAEC", "#283A3F" },
            { "Danger",     "#A32A1C", "#FF9A8B" }
        };

        const int SettingChange = 0x001A;

        [DllImport("dwmapi.dll")]
        static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);

        public static void Follow(Window window)
        {
            Apply(window, SystemIsDark());
            window.SourceInitialized += (s, e) =>
            {
                TitleBar(window, SystemIsDark());
                HwndSource.FromHwnd(new WindowInteropHelper(window).Handle).AddHook(
                    (IntPtr h, int msg, IntPtr w, IntPtr l, ref bool handled) =>
                    {
                        if (msg == SettingChange && l != IntPtr.Zero && Marshal.PtrToStringUni(l) == "ImmersiveColorSet")
                            Apply(window, SystemIsDark());
                        return IntPtr.Zero;
                    });
            };
        }

        static bool SystemIsDark()
        {
            object light = Registry.GetValue(
                @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1);
            return light is int && (int)light == 0;
        }

        static void Apply(Window window, bool dark)
        {
            for (int i = 0; i < Palette.GetLength(0); i++)
            {
                var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(Palette[i, dark ? 2 : 1]));
                brush.Freeze();
                window.Resources[Palette[i, 0]] = brush;
            }
            TitleBar(window, dark);
        }

        static void TitleBar(Window window, bool dark)
        {
            IntPtr handle = new WindowInteropHelper(window).Handle;
            int on = dark ? 1 : 0;
            if (handle != IntPtr.Zero) DwmSetWindowAttribute(handle, 20, ref on, sizeof(int)); // ignored by older Windows 10
        }
    }
}
