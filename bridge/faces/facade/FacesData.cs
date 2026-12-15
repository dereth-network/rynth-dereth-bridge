// Where the faces keep their own settings (column widths, text size, theme, the tracker's rows): the folder
// RYNTH_FACES_DATA_DIR names, or, unset, the system folder RynthCore itself uses (faces/faces.toml's
// rewrites send each such path here).

using System;

namespace RynthCore.Faces
{
    internal static class FacesData
    {
        /// <summary><paramref name="folder"/>'s path, or RYNTH_FACES_DATA_DIR in its place when set.</summary>
        public static string Folder(Environment.SpecialFolder folder) =>
            Environment.GetEnvironmentVariable("RYNTH_FACES_DATA_DIR") is { Length: > 0 } dir ? dir : Environment.GetFolderPath(folder);

        /// <summary>
        /// <paramref name="folder"/> as the plugins see it, for a file a face shares with a plugin (the dashboard's state,
        /// whose look RynthAi reads): the plugins' profile folder's (RYNTH_PLUGIN_PROFILE_DIR, as the sidecar moves the
        /// plugins' AppData there), else <see cref="Folder"/>.
        /// </summary>
        public static string Shared(Environment.SpecialFolder folder)
        {
            if (Environment.GetEnvironmentVariable("RYNTH_PLUGIN_PROFILE_DIR") is not { Length: > 0 } profile) return Folder(folder);
            return folder switch
            {
                Environment.SpecialFolder.ApplicationData => System.IO.Path.Combine(profile, "AppData", "Roaming"),
                Environment.SpecialFolder.LocalApplicationData => System.IO.Path.Combine(profile, "AppData", "Local"),
                _ => Folder(folder),
            };
        }

        /// <summary>
        /// The player's Documents, for reading only: where another program keeps a file a face imports (Sense's
        /// import of Virindi Sense's list). Nothing of the faces writes there.
        /// </summary>
        public static string ReadOnlyDocuments() => Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
    }
}
