// The frames the windows send, drawn in software to a PNG: what a host would show, to look at in a test.

using System.IO.Compression;
using RemotePlugin.Sdk;

namespace RynthSidecar.Tests;

internal static class FrameRaster
{
    /// <summary>
    /// The last frame and the textures among <paramref name="calls"/>, drawn at <paramref name="width"/> by
    /// <paramref name="height"/>: each command's triangles, its texture sampled at the nearest texel times
    /// the vertex color, blended with straight alpha, inside its clip cut to its window. RGBA.
    /// </summary>
    public static byte[] Draw(IReadOnlyList<(string Op, PluginValue Args)> calls, int width, int height)
    {
        var textures = new Dictionary<long, (int W, int H, byte[] Rgba)>();
        foreach (var (op, a) in calls.Where(c => c.Op == "ui.immediate.texture"))
        {
            long id = a["id"].AsInt64();
            if (a["region"].Kind == ValueKind.List)
            {
                var r = a["region"].AsList().Select(v => (int)v.AsInt64()).ToArray();
                if (!textures.TryGetValue(id, out var t)) continue;
                byte[] px = a["pixels"].AsBytes().ToArray();
                for (int row = 0; row < r[3]; row++)
                    Array.Copy(px, row * r[2] * 4, t.Rgba, ((r[1] + row) * t.W + r[0]) * 4, r[2] * 4);
                continue;
            }
            int w = (int)a["width"].AsInt64(), h = (int)a["height"].AsInt64();
            byte[] rgba = a["pixels"].Kind == ValueKind.Bytes ? a["pixels"].AsBytes().ToArray() : new byte[w * h * 4];
            textures[id] = (w, h, rgba);
        }
        var img = new byte[width * height * 4];
        for (int i = 0; i < img.Length; i += 4) { img[i] = 24; img[i + 1] = 28; img[i + 2] = 32; img[i + 3] = 255; }
        var frame = calls.Last(c => c.Op == "ui.immediate.frame").Args;
        byte[] data = frame["data"].AsBytes().ToArray();
        foreach (var win in frame["frame"]["windows"].AsList())
        {
            var rect = win["rect"].AsList().Select(v => (float)v.AsDouble()).ToArray();
            foreach (var list in win["lists"].AsList())
            {
                int vAt = list["vertices"]["at"].AsInt32(), iAt = list["indices"]["at"].AsInt32();
                foreach (var cmd in list["commands"].AsList())
                {
                    var clip = cmd["clip"].AsList().Select(v => (float)v.AsDouble()).ToArray();
                    float cx0 = Math.Max(clip[0], rect[0]), cy0 = Math.Max(clip[1], rect[1]);
                    float cx1 = Math.Min(clip[2], rect[0] + rect[2]), cy1 = Math.Min(clip[3], rect[1] + rect[3]);
                    textures.TryGetValue(cmd["texture"].AsInt64(), out var tex);
                    int first = cmd["first"].AsInt32(), count = cmd["count"].AsInt32();
                    int vbase = cmd["base"].Kind == ValueKind.Null ? 0 : cmd["base"].AsInt32();
                    for (int k = 0; k + 2 < count; k += 3)
                    {
                        var v = new (float X, float Y, float U, float V, byte[] C)[3];
                        for (int j = 0; j < 3; j++)
                        {
                            int idx = (int)BitConverter.ToUInt32(data, iAt + (first + k + j) * 4) + vbase;
                            int o = vAt + idx * 20;
                            v[j] = (BitConverter.ToSingle(data, o), BitConverter.ToSingle(data, o + 4),
                                BitConverter.ToSingle(data, o + 8), BitConverter.ToSingle(data, o + 12), data[(o + 16)..(o + 20)]);
                        }
                        Triangle(img, width, height, v, tex, cx0, cy0, cx1, cy1);
                    }
                }
            }
        }
        return img;
    }

    private static void Triangle(byte[] img, int w, int h, (float X, float Y, float U, float V, byte[] C)[] v,
        (int W, int H, byte[] Rgba) tex, float cx0, float cy0, float cx1, float cy1)
    {
        float area = (v[1].X - v[0].X) * (v[2].Y - v[0].Y) - (v[2].X - v[0].X) * (v[1].Y - v[0].Y);
        if (Math.Abs(area) < 1e-6f) return;
        int x0 = (int)Math.Max(Math.Floor(Math.Min(v[0].X, Math.Min(v[1].X, v[2].X))), Math.Max(0, cx0));
        int x1 = (int)Math.Min(Math.Ceiling(Math.Max(v[0].X, Math.Max(v[1].X, v[2].X))), Math.Min(w, cx1));
        int y0 = (int)Math.Max(Math.Floor(Math.Min(v[0].Y, Math.Min(v[1].Y, v[2].Y))), Math.Max(0, cy0));
        int y1 = (int)Math.Min(Math.Ceiling(Math.Max(v[0].Y, Math.Max(v[1].Y, v[2].Y))), Math.Min(h, cy1));
        Span<float> col = stackalloc float[4];
        for (int y = y0; y < y1; y++)
            for (int x = x0; x < x1; x++)
            {
                float px = x + 0.5f, py = y + 0.5f;
                float a = ((v[1].X - px) * (v[2].Y - py) - (v[2].X - px) * (v[1].Y - py)) / area;
                float b = ((v[2].X - px) * (v[0].Y - py) - (v[0].X - px) * (v[2].Y - py)) / area;
                float c = 1 - a - b;
                if (a < 0 || b < 0 || c < 0) continue;
                float u = a * v[0].U + b * v[1].U + c * v[2].U, t = a * v[0].V + b * v[1].V + c * v[2].V;
                for (int i = 0; i < 4; i++) col[i] = (a * v[0].C[i] + b * v[1].C[i] + c * v[2].C[i]) / 255f;
                if (tex.Rgba != null)
                {
                    int tx = Math.Clamp((int)(u * tex.W), 0, tex.W - 1), ty = Math.Clamp((int)(t * tex.H), 0, tex.H - 1);
                    for (int i = 0; i < 4; i++) col[i] *= tex.Rgba[(ty * tex.W + tx) * 4 + i] / 255f;
                }
                int o = (y * w + x) * 4;
                for (int i = 0; i < 3; i++) img[o + i] = (byte)(col[i] * 255 * col[3] + img[o + i] * (1 - col[3]));
            }
    }

    /// <summary>RGBA as a PNG file.</summary>
    public static void Png(string path, byte[] rgba, int w, int h)
    {
        using var raw = new MemoryStream();
        for (int y = 0; y < h; y++)
        {
            raw.WriteByte(0);
            raw.Write(rgba, y * w * 4, w * 4);
        }
        using var z = new MemoryStream();
        using (var zs = new ZLibStream(z, CompressionLevel.Fastest, leaveOpen: true)) raw.WriteTo(zs);
        using var f = File.Create(path);
        f.Write(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 });
        void Chunk(string type, byte[] body)
        {
            byte[] t = System.Text.Encoding.ASCII.GetBytes(type);
            f.Write(BitConverter.GetBytes(System.Buffers.Binary.BinaryPrimitives.ReverseEndianness((uint)body.Length)));
            f.Write(t);
            f.Write(body);
            uint crc = Crc(t.Concat(body).ToArray());
            f.Write(BitConverter.GetBytes(System.Buffers.Binary.BinaryPrimitives.ReverseEndianness(crc)));
        }
        var ihdr = new byte[13];
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(ihdr, (uint)w);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(ihdr.AsSpan(4), (uint)h);
        ihdr[8] = 8; ihdr[9] = 6;
        Chunk("IHDR", ihdr);
        Chunk("IDAT", z.ToArray());
        Chunk("IEND", Array.Empty<byte>());
    }

    private static uint Crc(byte[] b)
    {
        uint c = 0xFFFFFFFF;
        foreach (byte x in b)
        {
            c ^= x;
            for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1;
        }
        return ~c;
    }
}
