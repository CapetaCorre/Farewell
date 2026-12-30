using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace FarewellImporter
{
    /// Escreve a pasta de skin que o src/Skins.cs le: model.obj, weights.txt, bones.txt, skin.ini e PNGs.
    internal static class SkinWriter
    {
        const int MaxTexture = 2048;
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
        static readonly HashSet<string> Reserved = new HashSet<string>(StringComparer.OrdinalIgnoreCase) {
            "skin", "main", "diffuse", "albedo", "normal", "bump", "emission", "emissive", "glow", "preview", "thumb", "thumbnail", "icon",
            "con", "prn", "aux", "nul" };

        public static void Write(Model m, Rig rig, double[][] w, Result res, string display, string character, bool hideWeapon)
        {
            string[] names = MaterialNames(m);
            var used = new bool[m.Materials.Count];
            foreach (int t in m.TriMaterial) used[t] = true;

            Directory.CreateDirectory(res.Folder);
            var tex = new Bitmap[m.Materials.Count];
            try
            {
                int best = -1, count = 0, bestTris = 0;
                var tris = new int[m.Materials.Count];
                foreach (int t in m.TriMaterial) tris[t]++;
                for (int i = 0; i < tex.Length; i++)
                {
                    if (!used[i]) continue;
                    count++;
                    tex[i] = Texture(m, m.Materials[i]);
                    Save(tex[i], Path.Combine(res.Folder, names[i] + ".png"));
                    if (best < 0 || tris[i] > bestTris) { best = i; bestTris = tris[i]; }
                }
                // Reserva para o mod: a textura do material com mais faces. Pequena se ja existir uma por material
                using (var small = Resize(tex[best], count > 1 ? 64 : MaxTexture)) Save(small, Path.Combine(res.Folder, "skin.png"));
                if (count == 1)
                {
                    ModelMaterial mat = m.Materials[best];
                    Bitmap e = mat.EmissionBytes != null || mat.EmissionPath != null ? Decode(mat.EmissionBytes, mat.EmissionPath) : null;
                    if (e != null) using (e) Save(e, Path.Combine(res.Folder, "emission.png"));
                }
                WriteMesh(m, rig, w, res, names, character);
                using (Bitmap p = Preview.Render(m, tex, 96, 96, 20)) Save(p, Path.Combine(res.Folder, "preview.png"));
            }
            finally { foreach (Bitmap b in tex) if (b != null) b.Dispose(); }

            var ini = new StringBuilder();
            ini.Append("name=").Append(display).Append('\n');
            ini.Append("character=").Append(character).Append('\n');
            ini.Append("mode=").Append(res.Mode).Append('\n');
            ini.Append("hideWeapon=").Append(hideWeapon ? "true" : "false").Append('\n');
            ini.Append("notes=Farewell Importer\n");
            Text(Path.Combine(res.Folder, "skin.ini"), ini.ToString());
        }

        static void Text(string path, string s) { File.WriteAllText(path, s, new UTF8Encoding(false)); }

        static string[] MaterialNames(Model m)
        {
            var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var r = new string[m.Materials.Count];
            for (int i = 0; i < r.Length; i++)
            {
                string s = Converter.SkinId(m.Materials[i].Name);
                if (Reserved.Contains(s)) s = "Mat_" + s;
                string b = s;
                for (int k = 2; !taken.Add(s); k++) s = b + "_" + k;
                r[i] = s;
            }
            return r;
        }

        static void WriteMesh(Model m, Rig rig, double[][] w, Result res, string[] names, string character)
        {
            // Junta vertices iguais em posicao e pesos: menos linhas, mesmo resultado no jogo
            var rows = new Dictionary<string, int>();
            var remap = new int[m.Positions.Count];
            for (int i = 0; i < remap.Length; i++) remap[i] = -1;
            var obj = new StringBuilder("# Farewell Importer\n");
            var weights = new StringBuilder();
            string prefix = character == "Ruby" ? "Bip001" : character == "Any" ? "Weiss" : character;
            if (w != null)
            {
                weights.Append("BONES:");
                for (int s = 0; s < Slots.Count; s++) weights.Append(s > 0 ? "|" : "").Append(prefix).Append(' ').Append(Slots.GameNames[s]);
                weights.Append('\n');
            }
            var order = new int[Slots.Count];
            foreach (Corner c in m.Corners)
            {
                if (remap[c.V] >= 0) continue;
                V3 p = m.Positions[c.V];
                string v = "v " + F(-p.X, 6) + " " + F(p.Y, 6) + " " + F(p.Z, 6), row = "";
                if (w != null) row = Row(w[c.V], order);
                int at;
                if (!rows.TryGetValue(v + "|" + row, out at))
                {
                    at = rows.Count;
                    rows[v + "|" + row] = at;
                    obj.Append(v).Append('\n');
                    if (w != null) weights.Append(row).Append('\n');
                }
                remap[c.V] = at;
            }
            var vt = new Dictionary<string, int>(); var vn = new Dictionary<string, int>();
            var faces = new StringBuilder();
            // As faces ja saem agrupadas por material
            for (int mat = 0; mat < names.Length; mat++)
            {
                bool head = false;
                for (int t = 0; t < m.TriMaterial.Count; t++)
                {
                    if (m.TriMaterial[t] != mat) continue;
                    if (!head) { faces.Append("usemtl ").Append(names[mat]).Append('\n'); head = true; }
                    faces.Append('f');
                    for (int k = 0; k < 3; k++)
                    {
                        Corner c = m.Corners[t * 3 + k];
                        faces.Append(' ').Append(remap[c.V] + 1)
                             .Append('/').Append(Index(vt, obj, "vt " + F(c.U, 6) + " " + F(c.T, 6)))
                             .Append('/').Append(Index(vn, obj, "vn " + F(-c.N.X, 5) + " " + F(c.N.Y, 5) + " " + F(c.N.Z, 5)));
                    }
                    faces.Append('\n');
                    res.Triangles++;
                }
            }
            res.Vertices = rows.Count;
            obj.Append(faces);
            Text(Path.Combine(res.Folder, "model.obj"), obj.ToString());
            if (w == null) return;
            Text(Path.Combine(res.Folder, "weights.txt"), weights.ToString());
            var bones = new StringBuilder();
            for (int s = 0; s < Slots.Count; s++)
            {
                V3 a = rig.Heads[s], b = rig.Tails[s];
                bones.Append(prefix).Append(' ').Append(Slots.GameNames[s]).Append('|').Append(Slots.Parent[s]);
                foreach (double d in new[] { -a.X, a.Y, a.Z, -b.X, b.Y, b.Z }) bones.Append('|').Append(F(d, 5));
                bones.Append('\n');
            }
            Text(Path.Combine(res.Folder, "bones.txt"), bones.ToString());
        }

        static int Index(Dictionary<string, int> d, StringBuilder obj, string line)
        {
            int i;
            if (d.TryGetValue(line, out i)) return i;
            d[line] = i = d.Count + 1;
            obj.Append(line).Append('\n');
            return i;
        }

        static string F(double v, int digits)
        {
            v = Math.Round(v, digits);
            return (v == 0 ? 0 : v).ToString("F" + digits, Inv);
        }

        /// Quatro maiores pesos, somando exatamente 1 com quatro casas.
        static string Row(double[] w, int[] order)
        {
            for (int i = 0; i < order.Length; i++) order[i] = i;
            Array.Sort(order, (a, b) => w[a] != w[b] ? w[b].CompareTo(w[a]) : a.CompareTo(b));
            double sum = 0;
            for (int k = 0; k < 4; k++) sum += w[order[k]];
            var units = new int[4]; int rest = 10000;
            for (int k = 1; k < 4; k++) { units[k] = (int)Math.Round(w[order[k]] / sum * 10000); rest -= units[k]; }
            units[0] = rest;
            var sb = new StringBuilder();
            for (int k = 0; k < 4; k++)
                sb.Append(k > 0 ? " " : "").Append(units[k] > 0 ? order[k] : 0).Append(' ').Append((units[k] / 10000.0).ToString("F4", Inv));
            return sb.ToString();
        }

        static void Save(Bitmap b, string path) { b.Save(path, ImageFormat.Png); }

        static Bitmap Texture(Model m, ModelMaterial mat)
        {
            Bitmap b = null;
            if (mat.ImageBytes != null || mat.ImagePath != null)
            {
                b = Decode(mat.ImageBytes, mat.ImagePath);
                if (b == null) m.Warn("Não consegui ler a textura do material '" + mat.Name + "'. Use PNG, JPEG, BMP ou TGA.");
            }
            if (b == null)
            {
                b = new Bitmap(16, 16, PixelFormat.Format32bppArgb);
                using (Graphics g = Graphics.FromImage(b)) g.Clear(Color.FromArgb(Byte(mat.R), Byte(mat.G), Byte(mat.B)));
                return b;
            }
            if (mat.R > .995 && mat.G > .995 && mat.B > .995) return b;
            // A cor base multiplica a textura
            BitmapData d = b.LockBits(new Rectangle(0, 0, b.Width, b.Height), ImageLockMode.ReadWrite, PixelFormat.Format32bppArgb);
            var px = new byte[d.Stride * d.Height];
            Marshal.Copy(d.Scan0, px, 0, px.Length);
            for (int i = 0; i + 3 < px.Length; i += 4)
            {
                px[i] = (byte)(px[i] * Clamp(mat.B)); px[i + 1] = (byte)(px[i + 1] * Clamp(mat.G)); px[i + 2] = (byte)(px[i + 2] * Clamp(mat.R));
            }
            Marshal.Copy(px, 0, d.Scan0, px.Length);
            b.UnlockBits(d);
            return b;
        }
        static double Clamp(double v) { return Math.Max(0, Math.Min(1, v)); }
        static int Byte(double v) { return (int)Math.Round(Clamp(v) * 255); }

        static Bitmap Decode(byte[] bytes, string path)
        {
            try
            {
                if (bytes == null) bytes = Files.Read(path);
                Bitmap raw = null;
                try { using (var ms = new MemoryStream(bytes)) using (var img = Image.FromStream(ms)) raw = Resize(img, MaxTexture); }
                catch (ArgumentException) { }
                if (raw != null) return raw;
                using (Bitmap t = Tga(bytes)) return t == null ? null : Resize(t, MaxTexture);
            }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
            catch (ExternalException) { return null; }
            catch (IndexOutOfRangeException) { return null; }
            catch (OutOfMemoryException) { return null; }
        }

        static Bitmap Resize(Image src, int max)
        {
            double k = Math.Min(1, (double)max / Math.Max(src.Width, src.Height));
            var b = new Bitmap(Math.Max(1, (int)Math.Round(src.Width * k)), Math.Max(1, (int)Math.Round(src.Height * k)), PixelFormat.Format32bppArgb);
            using (Graphics g = Graphics.FromImage(b))
            using (var wrap = new ImageAttributes())
            {
                wrap.SetWrapMode(WrapMode.TileFlipXY);
                g.CompositingMode = CompositingMode.SourceCopy;
                g.InterpolationMode = k < 1 ? InterpolationMode.HighQualityBicubic : InterpolationMode.NearestNeighbor;
                g.PixelOffsetMode = PixelOffsetMode.Half;
                g.DrawImage(src, new Rectangle(0, 0, b.Width, b.Height), 0, 0, src.Width, src.Height, GraphicsUnit.Pixel, wrap);
            }
            return b;
        }

        /// TGA de 8, 24 e 32 bits, com ou sem RLE. Comum em modelos de MMD e de jogos.
        static Bitmap Tga(byte[] b)
        {
            if (b.Length < 18) return null;
            int kind = b[2], w = b[12] | b[13] << 8, h = b[14] | b[15] << 8, bpp = b[16] / 8;
            bool rle = kind == 10 || kind == 11;
            if (b[1] != 0 || !(kind == 2 || kind == 3 || rle) || w == 0 || h == 0 || w > 16384 || h > 16384 || !(bpp == 1 || bpp == 3 || bpp == 4)) return null;
            int p = 18 + b[0], i = 0, n = w * h;
            var px = new byte[n * 4];
            bool top = (b[17] & 0x20) != 0;
            while (i < n)
            {
                int run = n - i; bool same = false;
                if (rle) { int c = b[p++]; run = Math.Min(n - i, (c & 127) + 1); same = (c & 128) != 0; }
                for (int k = 0; k < run; k++, i++)
                {
                    int o = ((top ? i / w : h - 1 - i / w) * w + i % w) * 4;
                    px[o] = b[p]; px[o + 1] = b[bpp == 1 ? p : p + 1]; px[o + 2] = b[bpp == 1 ? p : p + 2]; px[o + 3] = bpp == 4 ? b[p + 3] : (byte)255;
                    if (!same) p += bpp;
                }
                if (same) p += bpp;
            }
            var bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb);
            BitmapData d = bmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
            Marshal.Copy(px, 0, d.Scan0, px.Length);
            bmp.UnlockBits(d);
            return bmp;
        }
    }

    /// Desenha o modelo sem placa de video, para a miniatura e a janela.
    internal static class Preview
    {
        public static Bitmap Render(Model m, Bitmap[] textures, int width, int height, double yaw)
        {
            const int ss = 3;
            int W = width * ss, H = height * ss;
            var depth = new double[W * H]; var acc = new double[W * H * 4];
            for (int i = 0; i < depth.Length; i++) depth[i] = -1e30;
            Mat r = Mat.RotateAxis(1, yaw);
            var pts = new V3[m.Positions.Count];
            for (int i = 0; i < pts.Length; i++) pts[i] = r.Point(m.Positions[i]);
            double x0 = 1e30, x1 = -1e30, y0 = 1e30, y1 = -1e30;
            foreach (Corner c in m.Corners) { V3 p = pts[c.V]; x0 = Math.Min(x0, p.X); x1 = Math.Max(x1, p.X); y0 = Math.Min(y0, p.Y); y1 = Math.Max(y1, p.Y); }
            double k = .94 * Math.Min(W / Math.Max(1e-9, x1 - x0), H / Math.Max(1e-9, y1 - y0));
            double ox = W / 2.0 - (x0 + x1) / 2 * k, oy = H / 2.0 + (y0 + y1) / 2 * k;
            var tex = new byte[textures.Length][]; var tw = new int[textures.Length]; var th = new int[textures.Length];
            for (int i = 0; i < textures.Length; i++)
            {
                if (textures[i] == null) continue;
                Bitmap b = textures[i];
                tw[i] = b.Width; th[i] = b.Height;
                BitmapData d = b.LockBits(new Rectangle(0, 0, b.Width, b.Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
                tex[i] = new byte[b.Width * b.Height * 4];
                for (int y = 0; y < b.Height; y++) Marshal.Copy(new IntPtr(d.Scan0.ToInt64() + (long)y * d.Stride), tex[i], y * b.Width * 4, b.Width * 4);
                b.UnlockBits(d);
            }
            V3 light = new V3(.35, .55, .75).Normalized;
            for (int t = 0; t < m.TriMaterial.Count; t++)
            {
                Corner a = m.Corners[t * 3], b = m.Corners[t * 3 + 1], c = m.Corners[t * 3 + 2];
                V3 A = pts[a.V], B = pts[b.V], C = pts[c.V];
                double ax = A.X * k + ox, ay = oy - A.Y * k, bx = B.X * k + ox, by = oy - B.Y * k, cx = C.X * k + ox, cy = oy - C.Y * k;
                double area = (bx - ax) * (cy - ay) - (by - ay) * (cx - ax);
                if (Math.Abs(area) < 1e-9) continue;
                int mat = m.TriMaterial[t];
                V3 na = r.Dir(a.N), nb = r.Dir(b.N), nc = r.Dir(c.N);
                int X0 = Math.Max(0, (int)Math.Floor(Math.Min(ax, Math.Min(bx, cx)))), X1 = Math.Min(W - 1, (int)Math.Ceiling(Math.Max(ax, Math.Max(bx, cx))));
                int Y0 = Math.Max(0, (int)Math.Floor(Math.Min(ay, Math.Min(by, cy)))), Y1 = Math.Min(H - 1, (int)Math.Ceiling(Math.Max(ay, Math.Max(by, cy))));
                for (int y = Y0; y <= Y1; y++)
                    for (int x = X0; x <= X1; x++)
                    {
                        double px = x + .5, py = y + .5;
                        double u = ((bx - px) * (cy - py) - (by - py) * (cx - px)) / area, v = ((cx - px) * (ay - py) - (cy - py) * (ax - px)) / area, w = 1 - u - v;
                        if (u < 0 || v < 0 || w < 0) continue;
                        double z = A.Z * u + B.Z * v + C.Z * w;
                        int at = y * W + x;
                        if (z <= depth[at]) continue;
                        double tu = a.U * u + b.U * v + c.U * w, tv = a.T * u + b.T * v + c.T * w;
                        int ix = (int)((tu - Math.Floor(tu)) * tw[mat]), iy = (int)((1 - (tv - Math.Floor(tv))) * th[mat]);
                        int q = (Math.Min(iy, th[mat] - 1) * tw[mat] + Math.Min(ix, tw[mat] - 1)) * 4;
                        if (tex[mat][q + 3] < 100) continue;
                        double lit = .45 + .6 * Math.Max(0, (na * u + nb * v + nc * w).Normalized.Dot(light));
                        depth[at] = z;
                        for (int ch = 0; ch < 3; ch++) acc[at * 4 + ch] = Math.Min(255, tex[mat][q + ch] * lit);
                        acc[at * 4 + 3] = 255;
                    }
            }
            var bmp = new Bitmap(width, height, PixelFormat.Format32bppArgb);
            var o = new byte[width * height * 4];
            for (int y = 0; y < height; y++)
                for (int x = 0; x < width; x++)
                {
                    double alpha = 0; var s = new double[3];
                    for (int j = 0; j < ss * ss; j++)
                    {
                        int at = ((y * ss + j / ss) * W + x * ss + j % ss) * 4;
                        alpha += acc[at + 3];
                        for (int ch = 0; ch < 3; ch++) s[ch] += acc[at + ch] * acc[at + 3];
                    }
                    for (int ch = 0; ch < 3; ch++) o[(y * width + x) * 4 + ch] = (byte)(alpha > 0 ? s[ch] / alpha : 0);
                    o[(y * width + x) * 4 + 3] = (byte)(alpha / (ss * ss));
                }
            BitmapData bd = bmp.LockBits(new Rectangle(0, 0, width, height), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
            Marshal.Copy(o, 0, bd.Scan0, o.Length);
            bmp.UnlockBits(bd);
            return bmp;
        }
    }
}
