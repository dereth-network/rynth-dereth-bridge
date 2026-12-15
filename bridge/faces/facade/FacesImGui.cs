// ImGui widgets the faces use as RynthCore's own cimgui build runs them, where the sidecar's (ImGui.NET's, with
// its asserts) would stop: a number field that takes its value on Enter. ImGui's InputScalar asserts against
// EnterReturnsTrue (an assert ends the process, or on Windows waits on a dialog no one sees); faces/faces.toml
// rewrites each such call to these.

using ImGuiNET;

namespace RynthCore.Faces
{
    internal static class FacesImGui
    {
        /// <summary>
        /// An int field whose value counts once the player is done with it: Enter (or leaving the field after
        /// typing), or a step button at once. While they type, <paramref name="v"/> follows the text.
        /// </summary>
        public static bool InputIntOnEnter(string label, ref int v, int step, int stepFast)
        {
            int was = v;
            ImGui.InputInt(label, ref v, step, stepFast);
            return Done(v != was);
        }

        /// <summary>A double field taken on Enter (or leaving it after typing), as <see cref="InputIntOnEnter"/>.</summary>
        public static bool InputDoubleOnEnter(string label, ref double v, double step, double stepFast, string format)
        {
            double was = v;
            ImGui.InputDouble(label, ref v, step, stepFast, format);
            return Done(v != was);
        }

        // Typed: when the field lets go after an edit. A step button: the change itself, the field not being typed in.
        private static bool Done(bool changed) => ImGui.IsItemDeactivatedAfterEdit() || (changed && !ImGui.IsItemActive());
    }
}
