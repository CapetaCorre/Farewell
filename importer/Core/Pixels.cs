using System;
using System.IO;
using StbImageSharp;

namespace FarewellImporter
{
    /// Imagem RGBA de 8 bits, primeira linha no topo.
    internal sealed class Pixels
    {
        public const int MaxSource = 8192;
        public readonly int W, H;
        public readonly byte[] D;
        public Pixels(int w, int h) : this(w, h, new byte[checked(w * h * 4)]) { }
        public Pixels(int w, int h, byte[] d) { W = w; H = h; D = d; }

        /// PNG, JPEG, BMP, TGA, PSD ou GIF. Devolve null se nao der para ler.
        public static Pixels Decode(byte[] bytes)
        {
            try
            {
                using (var ms = new MemoryStream(bytes))
                {
                    ImageInfo? info = ImageInfo.FromStream(ms);
                    if (info == null || info.Value.Width < 1 || info.Value.Height < 1 || info.Value.Width > MaxSource || info.Value.Height > MaxSource) return null;
                }
                ImageResult r = ImageResult.FromMemory(bytes, ColorComponents.RedGreenBlueAlpha);
                return new Pixels(r.Width, r.Height, r.Data);
            }
            // A biblioteca lanca varios tipos de erro para imagem estragada
            catch (Exception e) when (!(e is OutOfMemoryException)) { return null; }
        }

        public void SavePng(string path)
        {
            using (FileStream f = File.Create(path))
                new StbImageWriteSharp.ImageWriter().WritePng(D, W, H, StbImageWriteSharp.ColorComponents.RedGreenBlueAlpha, f);
        }

        static int PowerOfTwo(int v, int max)
        {
            int p = 4;
            while (p < max && p * 1.42 < v) p *= 2;
            return p;
        }

        /// Lados em potencia de dois (exigencia do DXT com mipmaps em qualquer placa), sem passar do limite.
        public Pixels ForGame(int max) { return Resize(PowerOfTwo(W, max), PowerOfTwo(H, max)); }

        public Pixels Resize(int w, int h)
        {
            if (w == W && h == H) return this;
            // Duas passadas com filtro triangular; a cor entra multiplicada pelo alfa para nao vazar borda
            var a = new float[W * H * 4];
            for (int i = 0; i < a.Length; i += 4)
            {
                float k = D[i + 3] / 255f;
                a[i] = D[i] * k; a[i + 1] = D[i + 1] * k; a[i + 2] = D[i + 2] * k; a[i + 3] = D[i + 3];
            }
            a = Pass(a, W, H, w);     // sai transposta
            a = Pass(a, H, w, h);
            var r = new Pixels(w, h);
            for (int i = 0; i < a.Length; i += 4)
            {
                float k = a[i + 3] > .01f ? 255f / a[i + 3] : 0;
                r.D[i] = Byte(a[i] * k); r.D[i + 1] = Byte(a[i + 1] * k); r.D[i + 2] = Byte(a[i + 2] * k); r.D[i + 3] = Byte(a[i + 3]);
            }
            return r;
        }

        public static byte Byte(double v) { return (byte)Math.Max(0, Math.Min(255, Math.Round(v))); }

        static float[] Pass(float[] s, int w, int h, int to)
        {
            var r = new float[to * h * 4];
            double scale = (double)w / to, radius = Math.Max(1, scale);
            for (int x = 0; x < to; x++)
            {
                double c = (x + .5) * scale - .5;
                int a = (int)Math.Ceiling(c - radius), b = (int)Math.Floor(c + radius);
                var weight = new float[b - a + 1];
                double sum = 0;
                for (int i = a; i <= b; i++) { double k = Math.Max(0, 1 - Math.Abs(i - c) / radius); weight[i - a] = (float)k; sum += k; }
                for (int y = 0; y < h; y++)
                {
                    float p0 = 0, p1 = 0, p2 = 0, p3 = 0;
                    for (int i = a; i <= b; i++)
                    {
                        int q = (y * w + Math.Max(0, Math.Min(w - 1, i))) * 4;
                        float k = weight[i - a];
                        p0 += s[q] * k; p1 += s[q + 1] * k; p2 += s[q + 2] * k; p3 += s[q + 3] * k;
                    }
                    int o = (x * h + y) * 4; float n = (float)(1 / sum);
                    r[o] = p0 * n; r[o + 1] = p1 * n; r[o + 2] = p2 * n; r[o + 3] = p3 * n;
                }
            }
            return r;
        }

        public Pixels Half(bool normal)
        {
            var r = new Pixels(Math.Max(1, W / 2), Math.Max(1, H / 2));
            for (int y = 0; y < r.H; y++)
                for (int x = 0; x < r.W; x++)
                {
                    double s0 = 0, s1 = 0, s2 = 0, al = 0, w = 0;
                    for (int j = 0; j < 2; j++)
                        for (int i = 0; i < 2; i++)
                        {
                            int q = (Math.Min(H - 1, y * 2 + j) * W + Math.Min(W - 1, x * 2 + i)) * 4;
                            double k = normal ? 1 : D[q + 3] + .001;
                            s0 += D[q] * k; s1 += D[q + 1] * k; s2 += D[q + 2] * k; w += k; al += D[q + 3];
                        }
                    int o = (y * r.W + x) * 4;
                    s0 /= w; s1 /= w; s2 /= w;
                    if (normal)
                    {
                        var n = new V3(s0 / 127.5 - 1, s1 / 127.5 - 1, s2 / 127.5 - 1).Normalized;
                        s0 = (n.X + 1) * 127.5; s1 = (n.Y + 1) * 127.5; s2 = (n.Z + 1) * 127.5;
                    }
                    r.D[o] = Byte(s0); r.D[o + 1] = Byte(s1); r.D[o + 2] = Byte(s2); r.D[o + 3] = Byte(al / 4);
                }
            return r;
        }
    }
}
