// The player's colour theme and the engine's fonts for a plugin's own windows (the plugin API's GetUiColor and
// GetUiFont), as the engine answers them: each token the theme colour or the font the engine's own faces draw
// with, so a plugin's windows look like the faces beside them.

using System;
using RynthCore.Engine.ImGuiBackend;

namespace RynthCore.Faces
{
    public static partial class FacesHost
    {
        /// <summary>The theme colour for a GetUiColor token (ImGui's packed ABGR); 0 for an unknown token.</summary>
        public static uint ThemeColor(int token) => token switch
        {
            0 => RynthTheme.Text,
            1 => RynthTheme.MuteAlt,
            2 => RynthTheme.Accent,
            3 => RynthTheme.Highlight,
            4 => RynthTheme.Button,
            5 => RynthTheme.Border,
            6 => RynthTheme.Field,
            7 => RynthTheme.Selected,
            8 => RynthTheme.RowAlt,
            9 => RynthTheme.Background,
            10 => RynthTheme.PanelGlass,
            11 => RynthTheme.AccentFill,
            12 => RynthTheme.BoxBg,
            13 => RynthTheme.FrameBg,
            14 => RynthTheme.FrameHover,
            15 => RynthTheme.FrameActive,
            16 => RynthTheme.Argb(0xFF33CC66),   // the faces' green
            17 => RynthTheme.Argb(0xFFE05A5A),   // the faces' red
            18 => RynthTheme.TitleBar,
            19 => RynthTheme.WindowBorder,
            20 => RynthTheme.TextMuted,
            21 => RynthTheme.KeyFace,
            22 => RynthTheme.Hairline,
            23 => RynthTheme.Inset,
            24 => RynthTheme.Faint,
            _ => 0,
        };

        /// <summary>The engine font for a GetUiFont token, in the faces' atlas; zero for an unknown token or before the faces start.</summary>
        public static IntPtr ThemeFont(int token)
        {
            if (!_started) return IntPtr.Zero;
            Engine.ImGuiBackend.UiFont? font = token switch
            {
                0 => Engine.ImGuiBackend.UiFont.Ui9,
                1 => Engine.ImGuiBackend.UiFont.Ui10,
                2 => Engine.ImGuiBackend.UiFont.Ui11,
                3 => Engine.ImGuiBackend.UiFont.Ui14,
                4 => Engine.ImGuiBackend.UiFont.Ui18,
                5 => Engine.ImGuiBackend.UiFont.UiBold11,
                6 => Engine.ImGuiBackend.UiFont.UiBold14,
                7 => Engine.ImGuiBackend.UiFont.Mono9,
                8 => Engine.ImGuiBackend.UiFont.Mono10,
                9 => Engine.ImGuiBackend.UiFont.Mono12,
                10 => Engine.ImGuiBackend.UiFont.Chat10,
                11 => Engine.ImGuiBackend.UiFont.Chat12,
                12 => Engine.ImGuiBackend.UiFont.Chat14,
                13 => Engine.ImGuiBackend.UiFont.Dash9,
                14 => Engine.ImGuiBackend.UiFont.Dash10,
                15 => Engine.ImGuiBackend.UiFont.Dash11,
                16 => Engine.ImGuiBackend.UiFont.Dash14,
                17 => Engine.ImGuiBackend.UiFont.Narrow9,
                18 => Engine.ImGuiBackend.UiFont.Narrow10,
                19 => Engine.ImGuiBackend.UiFont.Narrow11,
                20 => Engine.ImGuiBackend.UiFont.NarrowBold11,
                21 => Engine.ImGuiBackend.UiFont.NarrowBold13,
                _ => null,
            };
            if (font is not { } f) return IntPtr.Zero;
            unsafe { return (IntPtr)ImGuiFonts.Get(f).NativePtr; }
        }
    }
}
