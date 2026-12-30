using System.IO;
using BCnEncoder.Encoder;
using BCnEncoder.Shared;

namespace FarewellImporter
{
    internal enum DdsKind { Dxt1, Dxt5, Normal }

    /// DDS com mipmaps, no recorte que o TexturePolicy.DDS do mod aceita.
    internal static class Dds
    {
        public static void Write(string path, Pixels p, DdsKind kind)
        {
            bool dxt1 = kind == DdsKind.Dxt1;
            var enc = new BcEncoder(dxt1 ? CompressionFormat.Bc1 : CompressionFormat.Bc3);
            enc.OutputOptions.GenerateMipMaps = false;
            enc.OutputOptions.Quality = CompressionQuality.Balanced;

            // A Unity guarda a linha de baixo primeiro, entao o arquivo tambem sai assim
            var cur = new Pixels(p.W, p.H);
            for (int y = 0; y < p.H; y++) System.Buffer.BlockCopy(p.D, (p.H - 1 - y) * p.W * 4, cur.D, y * p.W * 4, p.W * 4);

            int mips = 1;
            for (int n = System.Math.Max(p.W, p.H); n > 1; n /= 2) mips++;
            using (var w = new BinaryWriter(File.Create(path)))
            {
                w.Write(0x20534444); w.Write(124);
                w.Write(0x1 | 0x2 | 0x4 | 0x1000 | 0x20000 | 0x80000);
                w.Write(p.H); w.Write(p.W); w.Write(p.W / 4 * (p.H / 4) * (dxt1 ? 8 : 16));
                w.Write(0); w.Write(mips);
                for (int i = 0; i < 11; i++) w.Write(0);
                w.Write(32); w.Write(4); w.Write(dxt1 ? 0x31545844 : 0x35545844);
                for (int i = 0; i < 5; i++) w.Write(0);
                w.Write(0x1000 | 0x8 | 0x400000);
                for (int i = 0; i < 4; i++) w.Write(0);
                for (int i = 0; i < mips; i++)
                {
                    w.Write(enc.EncodeToRawBytes(kind == DdsKind.Normal ? Swizzle(cur) : cur.D, cur.W, cur.H, PixelFormat.Rgba32, 0, out int _, out int _));
                    cur = cur.Half(kind == DdsKind.Normal);
                }
            }
        }

        /// DXT5nm: X no alfa e Y no verde, como o UnpackNormal da Unity 5.4 le.
        static byte[] Swizzle(Pixels p)
        {
            var r = new byte[p.D.Length];
            for (int i = 0; i < r.Length; i += 4) { r[i] = 255; r[i + 1] = p.D[i + 1]; r[i + 2] = 255; r[i + 3] = p.D[i]; }
            return r;
        }
    }
}
