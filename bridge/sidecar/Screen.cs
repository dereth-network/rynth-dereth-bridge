// ============================================================================
//  rynth-sidecar - Screen.cs
//  The client's window as the frame facts tell it: its size, the camera the world is drawn
//  with, and where the game's radar is. The plugin API's GetViewportSize, WorldToScreen and
//  GetRadarRect read it (BridgeTable). With none, each answers that it can't, as the engine's
//  do before the first frame.
// ============================================================================

namespace RynthSidecar;

/// <summary>
/// The camera a frame's world is drawn with, in the frame of the player's landblock (metres, Z up):
/// <paramref name="View"/> takes a point there to the camera's frame and <paramref name="Projection"/>
/// the camera's to clip space (X and Y from -1 to 1 across the viewport, Y up), each 16 numbers row by
/// row for column vectors; the viewport is where in the window the world is drawn, in pixels.
/// </summary>
public sealed record CameraView(double[] View, double[] Projection, int X, int Y, int Width, int Height)
{
    /// <summary>
    /// The window pixel a point of the player's landblock lands on; false behind the camera (a point
    /// in front of it but off the viewport still lands, outside it).
    /// </summary>
    public bool Project(double x, double y, double z, out float sx, out float sy)
    {
        sx = sy = 0f;
        if (View.Length != 16 || Projection.Length != 16 || Width <= 0 || Height <= 0) return false;
        Span<double> cam = stackalloc double[4];
        Span<double> clip = stackalloc double[4];
        for (int r = 0; r < 4; r++)
            cam[r] = View[r * 4] * x + View[r * 4 + 1] * y + View[r * 4 + 2] * z + View[r * 4 + 3];
        for (int r = 0; r < 4; r++)
            clip[r] = Projection[r * 4] * cam[0] + Projection[r * 4 + 1] * cam[1] + Projection[r * 4 + 2] * cam[2] + Projection[r * 4 + 3] * cam[3];
        if (clip[3] <= 1e-3) return false;
        double nx = clip[0] / clip[3], ny = clip[1] / clip[3];
        sx = (float)(X + (1 + nx) * Width / 2);
        sy = (float)(Y + (1 - ny) * Height / 2);
        return true;
    }
}

/// <summary>The game's radar on the screen, in pixels.</summary>
public readonly record struct RadarBox(int X, int Y, int Width, int Height);

/// <summary>The client's window: its client area in pixels, the camera while a world is drawn, the radar while one is shown.</summary>
public sealed record ScreenView(int Width, int Height, CameraView? Camera, RadarBox? Radar);
