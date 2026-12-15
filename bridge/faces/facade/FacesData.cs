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
        /// The player's Documents, for reading only: where another program keeps a file a face imports (Sense's
        /// import of Virindi Sense's list). Nothing of the faces writes there.
        /// </summary>
        public static string ReadOnlyDocuments() => Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
    }
}
