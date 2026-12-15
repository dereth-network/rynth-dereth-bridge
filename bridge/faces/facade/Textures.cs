// The faces' textures (the retail pictures, the world map's tiles): made by the host (the bridge sends them
// to the host's window as RGBA) where the engine makes Direct3D 9 textures.

using System;

namespace RynthCore.Faces
{
    /// <summary>Textures for the faces' drawing, made by the host.</summary>
    public interface ITextures
    {
        /// <summary>A texture of <paramref name="rgba"/> (<paramref name="width"/> x <paramref name="height"/>),
        /// as ImGui draws it; zero when it can't be made.</summary>
        IntPtr Create(ReadOnlySpan<byte> rgba, int width, int height);
        void Release(IntPtr texture);
    }

    public static partial class FacesHost
    {
        /// <summary>The host's textures; null: none (the faces draw their stand-ins).</summary>
        public static ITextures? Textures { get; set; }
    }
}

namespace RynthCore.Engine.ImGuiBackend
{
    using RynthCore.Faces;

    internal static partial class DX9Backend
    {
        public static IntPtr CreateTextureRgba(IntPtr pDevice, int width, int height, ReadOnlySpan<byte> rgba) =>
            width > 0 && height > 0 && rgba.Length >= width * height * 4
                ? FacesHost.Textures?.Create(rgba[..(width * height * 4)], width, height) ?? IntPtr.Zero
                : IntPtr.Zero;

        /// <summary>DXT1 blocks (the world map's tiles), decoded to RGBA here: the host takes RGBA only.</summary>
        public static IntPtr CreateTextureDxt1(IntPtr pDevice, int width, int height, ReadOnlySpan<byte> blocks)
        {
            if (width <= 0 || height <= 0 || width % 4 != 0 || height % 4 != 0 || blocks.Length < width / 4 * (height / 4) * 8)
                return IntPtr.Zero;
            byte[] rgba = RynthCore.Imaging.DxtUtil.DecompressDxt1(blocks.ToArray(), width, height);
            return CreateTextureRgba(pDevice, width, height, rgba);
        }

        public static void ReleaseTexture(IntPtr tex)
        {
            if (tex != IntPtr.Zero) FacesHost.Textures?.Release(tex);
        }
    }
}
