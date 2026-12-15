// The host's ui.immediate.input events fed into ImGui's IO.

using System;
using System.Collections.Generic;
using ImGuiNET;
using RemotePlugin.Sdk;

namespace RemotePlugin.ImGui;

/// <summary>
/// Feeds one <c>ui.immediate.input</c> event into ImGui's IO queue: the pointer's place, buttons and
/// wheel, the pointer leaving, keys with their modifiers, typed text and pasted text (typed in as it
/// is, as the host reads the clipboard only on the player's own paste keystroke). A window losing the
/// focus asks for ImGui's focus to go too, at the next frame, unless another of these windows has it
/// by then: a press on a popup (a window of its own) moves the host's focus to it from the window that
/// opened it, and ImGui's focus going would close the popup before its line takes the click. ImGui
/// trickles a press and its release over separate frames itself, so a click told in one event pair
/// still lands.
/// </summary>
public sealed class InputFeeder
{
    /// <summary>The event the host tells input in.</summary>
    public const string InputEvent = "ui.immediate.input";

    /// <summary>The last text pasted, which ImGui's clipboard read answers.</summary>
    public string Pasted { get; private set; } = "";

    /// <summary>A window lost the focus since the last frame: ImGui's focus is to go.</summary>
    public bool Blurred { get; set; }

    private static readonly Dictionary<string, ImGuiKey> Keys = BuildKeys();

    private static Dictionary<string, ImGuiKey> BuildKeys()
    {
        var k = new Dictionary<string, ImGuiKey>(StringComparer.Ordinal)
        {
            ["backspace"] = ImGuiKey.Backspace,
            ["tab"] = ImGuiKey.Tab,
            ["enter"] = ImGuiKey.Enter,
            ["escape"] = ImGuiKey.Escape,
            ["space"] = ImGuiKey.Space,
            ["page_up"] = ImGuiKey.PageUp,
            ["page_down"] = ImGuiKey.PageDown,
            ["end"] = ImGuiKey.End,
            ["home"] = ImGuiKey.Home,
            ["left"] = ImGuiKey.LeftArrow,
            ["up"] = ImGuiKey.UpArrow,
            ["right"] = ImGuiKey.RightArrow,
            ["down"] = ImGuiKey.DownArrow,
            ["insert"] = ImGuiKey.Insert,
            ["delete"] = ImGuiKey.Delete,
            ["shift"] = ImGuiKey.LeftShift,
            ["ctrl"] = ImGuiKey.LeftCtrl,
            ["alt"] = ImGuiKey.LeftAlt,
        };
        for (char c = 'a'; c <= 'z'; c++)
        {
            k[c.ToString()] = ImGuiKey.A + (c - 'a');
        }
        for (char c = '0'; c <= '9'; c++)
        {
            k[c.ToString()] = ImGuiKey._0 + (c - '0');
            k["keypad_" + c] = ImGuiKey.Keypad0 + (c - '0');
        }
        for (int f = 1; f <= 24; f++)
        {
            k["f" + f] = ImGuiKey.F1 + (f - 1);
        }
        return k;
    }

    /// <summary>ImGui's key for the host's name of it, if it has one.</summary>
    public static ImGuiKey? Key(string name) => Keys.TryGetValue(name, out var k) ? k : null;

    /// <summary>Feed one event's data into <paramref name="io"/>.</summary>
    public void Feed(ImGuiIOPtr io, PluginValue e)
    {
        float Num(string key) => e[key].Kind is ValueKind.Integer or ValueKind.Number ? (float)e[key].AsDouble() : 0f;
        switch (e.GetString("kind"))
        {
            case "move":
                io.AddMousePosEvent(Num("x"), Num("y"));
                break;
            case "down":
            case "up":
                io.AddMousePosEvent(Num("x"), Num("y"));
                int button = e.GetString("button") switch { "right" => 1, "middle" => 2, _ => 0 };
                io.AddMouseButtonEvent(button, e.GetString("kind") == "down");
                break;
            case "wheel":
                io.AddMousePosEvent(Num("x"), Num("y"));
                io.AddMouseWheelEvent(0, Num("wheel"));
                break;
            case "left":
                io.AddMousePosEvent(-float.MaxValue, -float.MaxValue);
                break;
            case "blur":
                Blurred = true;
                break;
            case "focus":
                // The focus moved to another of these windows: ImGui keeps its own.
                Blurred = false;
                break;
            case "key":
                bool held(string m) => e[m].Kind == ValueKind.Bool && e[m].AsBool();
                io.AddKeyEvent(ImGuiKey.ModCtrl, held("ctrl"));
                io.AddKeyEvent(ImGuiKey.ModShift, held("shift"));
                io.AddKeyEvent(ImGuiKey.ModAlt, held("alt"));
                if (e.GetString("key") is { } name && Key(name) is { } key)
                {
                    io.AddKeyEvent(key, held("down"));
                }
                break;
            case "text":
                if (e.GetString("text") is { Length: > 0 } typed)
                {
                    io.AddInputCharactersUTF8(typed);
                }
                break;
            case "paste":
                if (e.GetString("text") is { } pasted)
                {
                    Pasted = pasted;
                    io.AddInputCharactersUTF8(pasted);
                }
                break;
        }
    }
}
