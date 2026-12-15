// What RynthChat's faces ask of the engine: its chat hooks, the chat input line's keys (the engine feeds them
// from the game window's message loop; here, from the host's key, text and paste events while the line has
// the keyboard), the clipboard (the host's: a copy is sent to it, a paste comes from the player's own paste),
// and the Discord relay, which isn't here (no network out of the sidecar).

using System;
using System.IO;
using RynthCore.Faces;

namespace RynthCore.Engine.Compatibility
{
    internal static partial class ChatHooks
    {
        /// <summary>The "Hide retail chat" option: the host's chat stays (it is Dereth's own).</summary>
        public static bool SuppressOriginalChat;
        public static volatile bool ChatPanelShown;
        /// <summary>
        /// RynthChat's window is a working chat while it shows and the player is in the world. It is a second chat
        /// here: the host's own chat bar stays the host's, and the keys come to RynthChat's line only while it has
        /// them (the engine's meaning adds hiding the retail chat, which the host decides).
        /// </summary>
        public static bool RynthChatOwnsChat => ChatPanelShown && (FacesHost.Objects?.InWorld ?? false);
    }

    internal static partial class SessionStateRegistry
    {
        internal static string LastCharacterName => FacesHost.Objects?.CharacterName ?? string.Empty;
    }

    internal static partial class RynthCoreChatCommands
    {
        // Above 0 while a line the player typed is handed on, as the engine counts it.
        [ThreadStatic] private static int _playerLineDepth;

        internal static PlayerLineScope PlayerLine()
        {
            _playerLineDepth++;
            return default;
        }
    }

    internal static partial class ClientObjectHooks
    {
        public static bool TryGetItemType(uint objectId, out uint itemType)
        {
            itemType = 0;
            return FacesHost.Objects?.TryGetItemType(objectId, out itemType) ?? false;
        }
    }
}

namespace RynthCore.Engine.ImGuiBackend
{
    internal static partial class Win32Backend
    {
        /// <summary>The chat input line has the keyboard: the host's keys go to it, not to ImGui.</summary>
        public static volatile bool ChatCaptureActive;
        public static Action? OnChatTellSelected;
        public static Action? OnChatCaptureActivated;
        public static Action<char>? OnChatChar;
        public static Action<bool>? OnChatBackspace;
        public static Action<bool>? OnChatDelete;
        public static Action? OnChatSend;
        public static Action? OnChatCancel;
        public static Action<bool, bool>? OnChatLeft;
        public static Action<bool, bool>? OnChatRight;
        public static Action<bool>? OnChatHome;
        public static Action<bool>? OnChatEnd;
        public static Action? OnChatUp;
        public static Action? OnChatDown;
        public static Action? OnChatPaste;
        public static Action? OnChatCopy;
        public static Action? OnChatCut;
        public static Action? OnChatSelectAll;
        public static Func<bool>? OnChatSelectionCopy;

        public static void RequestTellSelected() => OnChatTellSelected?.Invoke();
    }
}

namespace RynthCore.Engine.UI
{
    internal static partial class AvaloniaOverlay
    {
        internal static volatile bool ChatCtrlGatedClickThrough;
    }
}

namespace RynthCore.Engine.UI.Data.Discord
{
    /// <summary>RynthChat's Discord relay isn't in the sidecar: nothing leaves it.</summary>
    internal static partial class ChatDiscord
    {
        public static void PumpTick() { }
        public static void PumpRead(System.Collections.Generic.IReadOnlyList<RynthCore.Engine.UI.Data.ChatLine> added) { }
        public static void PumpSourceReset() { }
        public static string SwitchLine() => "Discord relay:";
        public static string StatusLine() => "not available here.";
    }
}

namespace RynthCore.Engine.ImGuiBackend.Panels
{
    internal sealed partial class ChatDiscordFace
    {
        public const string Title = "Discord";
        public static void DrawSwitch() => ImGuiNET.ImGui.TextDisabled("Discord relay: not available here.");
    }
}

namespace RynthCore.Engine.Plugins
{
    internal static partial class EngineSettings
    {
        /// <summary>The engine's own window layout isn't kept here (the host keeps its windows): off.</summary>
        public static bool RememberWindowLayout { get; set; }
        /// <summary>The faces are ImGui's here.</summary>
        public static bool EnableImGuiBackend { get; set; } = true;
    }

    internal static partial class EngineSettingsFile
    {
        /// <summary>The file's bytes, written beside it and moved over it, as the engine does.</summary>
        public static void WriteAtomic(string path, byte[] bytes)
        {
            string tmp = $"{path}.{Environment.ProcessId}.{Guid.NewGuid():N}.tmp";
            try
            {
                File.WriteAllBytes(tmp, bytes);
                File.Move(tmp, path, overwrite: true);
            }
            finally { if (File.Exists(tmp)) File.Delete(tmp); }
        }
    }
}

namespace RynthCore.Faces
{
    public static partial class FacesHost
    {
        /// <summary>Text a face copies: to the host's clipboard (the bridge's copy).</summary>
        public static Action<string>? CopyText { get; set; }

        /// <summary>The text the player last pasted (the host reads its clipboard only on their own paste).</summary>
        internal static string Pasted = "";

        internal static bool Copy(string text)
        {
            if (CopyText == null || string.IsNullOrEmpty(text)) return false;
            CopyText(text);
            return true;
        }

        /// <summary>A face's beep (a chat mention): the host has none to ring yet.</summary>
        internal static void Beep() { }

        /// <summary>
        /// The host's key, text or paste event while the chat input line has the keyboard: given to the line as
        /// the engine's window procedure gives it (true), instead of to ImGui. Any other time: false.
        /// </summary>
        public static bool ChatInput(string kind, string? key, string? text, bool down, bool ctrl, bool shift)
        {
            if (!RynthCore.Engine.ImGuiBackend.Win32Backend.ChatCaptureActive) return false;
            switch (kind)
            {
                case "text":
                    foreach (char c in text ?? "")
                        if (c >= 0x20) RynthCore.Engine.ImGuiBackend.Win32Backend.OnChatChar?.Invoke(c);
                    return true;
                case "paste":
                    Pasted = text ?? "";
                    RynthCore.Engine.ImGuiBackend.Win32Backend.OnChatPaste?.Invoke();
                    return true;
                case "key":
                    if (!down || key == null) return true;
                    ChatKey(key, ctrl, shift);
                    return true;
                default:
                    return false;
            }
        }

        private static void ChatKey(string key, bool ctrl, bool shift)
        {
            // Mirrors the engine's chat capture (its window procedure); paste arrives as its own event.
            if (ctrl && (key == "c" || key == "insert"))
            {
                if (RynthCore.Engine.ImGuiBackend.Win32Backend.OnChatSelectionCopy?.Invoke() != true)
                    RynthCore.Engine.ImGuiBackend.Win32Backend.OnChatCopy?.Invoke();
                return;
            }
            // The editing keys take Ctrl (by word) and Shift (select), as the engine passes them.
            Action? act = (ctrl, key) switch
            {
                (true, "x") => RynthCore.Engine.ImGuiBackend.Win32Backend.OnChatCut,
                (true, "a") => RynthCore.Engine.ImGuiBackend.Win32Backend.OnChatSelectAll,
                (_, "backspace") => () => RynthCore.Engine.ImGuiBackend.Win32Backend.OnChatBackspace?.Invoke(ctrl),
                (_, "delete") => () => RynthCore.Engine.ImGuiBackend.Win32Backend.OnChatDelete?.Invoke(ctrl),
                (_, "left") => () => RynthCore.Engine.ImGuiBackend.Win32Backend.OnChatLeft?.Invoke(shift, ctrl),
                (_, "right") => () => RynthCore.Engine.ImGuiBackend.Win32Backend.OnChatRight?.Invoke(shift, ctrl),
                (_, "home") => () => RynthCore.Engine.ImGuiBackend.Win32Backend.OnChatHome?.Invoke(shift),
                (_, "end") => () => RynthCore.Engine.ImGuiBackend.Win32Backend.OnChatEnd?.Invoke(shift),
                (_, "up") => RynthCore.Engine.ImGuiBackend.Win32Backend.OnChatUp,
                (_, "down") => RynthCore.Engine.ImGuiBackend.Win32Backend.OnChatDown,
                _ => null,
            };
            if (key == "enter")
            {
                RynthCore.Engine.ImGuiBackend.Win32Backend.ChatCaptureActive = false;
                RynthCore.Engine.ImGuiBackend.Win32Backend.OnChatSend?.Invoke();
                return;
            }
            if (key == "escape")
            {
                RynthCore.Engine.ImGuiBackend.Win32Backend.ChatCaptureActive = false;
                RynthCore.Engine.ImGuiBackend.Win32Backend.OnChatCancel?.Invoke();
                return;
            }
            act?.Invoke();
        }
    }
}
