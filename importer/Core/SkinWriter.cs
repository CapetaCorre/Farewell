using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace FarewellImporter
{
    /// Escreve a pasta de skin: model.fwm, texturas .dds, skin.ini e preview.png.
    /// O formato .fwm esta descrito em importer/FORMATO-FWM.md e e lido por src/SkinPackage.cs.
    internal static class SkinWriter
    {
        public const int FormatVersion = 1;

        sealed class Output { public string File; public byte Use; }

        public static void Write(Model m, Rig rig, double[][] w, Result res, Options o, string display, string character)
        {
            Directory.CreateDirectory(res.Folder);
            var used = new bool[m.Materials.Count];
            foreach (int t in m.TriMaterial) used[t] = true;
            bool[] weapon = o.WeaponMaterials.Count > 0 ? Converter.Pick(m, o.WeaponMaterials) : null;

            // Cada imagem e lida e gravada uma vez so, mesmo que varios materiais usem copias dela
            var files = new List<Output>();
            var byContent = new Dictionary<string, int>();
            var decoded = new Dictionary<string, Pixels>();
            var slots = new int[m.Materials.Count, 3];
            var preview = new Pixels[m.Materials.Count];
            var white = new Pixels(4, 4);
            Array.Fill(white.D, (byte)255);
            for (int i = 0; i < used.Length; i++)
            {
                slots[i, 0] = slots[i, 1] = slots[i, 2] = -1;
                if (!used[i]) continue;
                ModelMaterial mat = m.Materials[i];
                string hash;
                Pixels color = Load(m, mat, mat.Color, decoded, out hash);
                preview[i] = color ?? white;
                if (mat.Alpha == AlphaKind.Auto || mat.Alpha == AlphaKind.Blend) mat.Alpha = color != null ? FromTexture(m, i, color, mat.Alpha) : AlphaKind.Opaque;
                if (color != null)
                {
                    bool alpha = mat.Alpha != AlphaKind.Opaque && Transparent(color);
                    slots[i, 0] = Save(res.Folder, files, byContent, hash + (alpha ? "a" : "c"), color, alpha ? DdsKind.Dxt5 : DdsKind.Dxt1, 0, o.MaxTexture);
                }
                Pixels normal = Load(m, mat, mat.Normal, decoded, out hash);
                if (normal != null) slots[i, 1] = Save(res.Folder, files, byContent, hash + "n", normal, DdsKind.Normal, 1, o.MaxTexture);
                else mat.Normal = null;
                bool glows = mat.EmR + mat.EmG + mat.EmB > .003;
                Pixels emit = glows ? Load(m, mat, mat.Emission, decoded, out hash) : null;
                if (emit != null) slots[i, 2] = Save(res.Folder, files, byContent, hash + "e", emit, DdsKind.Dxt1, 2, o.MaxTexture);
            }
            res.Textures = files.Count;
            res.SourceTriangles = m.TriMaterial.Count;

            string sync;
            using (FileStream f = File.OpenRead(o.Input)) sync = Convert.ToHexString(SHA256.HashData(f)).Substring(0, 16);

            List<Part> parts = MeshBuilder.Build(m, w, null, o.MaxTriangles);
            foreach (Part p in parts) { res.Vertices += p.Vertices.Count; res.Triangles += p.Triangles.Length / 3; }
            WriteFwm(Path.Combine(res.Folder, "model.fwm"), m, rig, w != null, parts, files, slots, sync, character);
            if (weapon != null)
            {
                List<Part> bare = MeshBuilder.Build(m, w, weapon, o.MaxTriangles);
                if (bare.Count == 0) throw new ImportException("Os materiais da arma cobrem o modelo inteiro.");
                WriteFwm(Path.Combine(res.Folder, "model_no_weapon.fwm"), m, rig, w != null, bare, files, slots, sync, character);
            }
            if (res.Triangles > 50000) m.Warn("O modelo tem " + res.Triangles + " triângulos, e isso pesa no jogo. O ideal é reduzir para 50000.");
            else if (res.Triangles > 35000) m.Warn("O modelo tem " + res.Triangles + " triângulos. Acima de 35000 o jogo pode ficar mais lento.");

            res.Preview = Preview.Render(m, preview, 96, 96, 20);
            res.Preview.SavePng(Path.Combine(res.Folder, "preview.png"));

            var ini = new StringBuilder();
            ini.Append("name=").Append(display).Append('\n');
            ini.Append("character=").Append(character).Append('\n');
            ini.Append("mode=").Append(res.Mode).Append('\n');
            ini.Append("hideWeapon=").Append(o.HideWeapon ? "true" : "false").Append('\n');
            if (weapon != null && o.WeaponFor != "Any") ini.Append("modWeapon=").Append(o.WeaponFor).Append('\n');
            ini.Append("notes=Farewell Importer\n");
            File.WriteAllText(Path.Combine(res.Folder, "skin.ini"), ini.ToString(), new UTF8Encoding(false));
        }

        static Pixels Load(Model m, ModelMaterial mat, TextureRef t, Dictionary<string, Pixels> decoded, out string hash)
        {
            hash = "";
            if (t == null) return null;
            byte[] b;
            try { b = t.Read(); }
            catch (IOException) { b = new byte[0]; }
            catch (UnauthorizedAccessException) { b = new byte[0]; }
            hash = Convert.ToHexString(SHA256.HashData(b));
            if (!decoded.TryGetValue(hash, out Pixels p)) decoded[hash] = p = Pixels.Decode(b);
            if (p == null) m.Warn("Não consegui ler uma textura do material '" + mat.Name + "'. Use PNG, JPEG, BMP ou TGA de até " + Pixels.MaxSource + " pontos.");
            return p;
        }

        static int Save(string folder, List<Output> files, Dictionary<string, int> byContent, string key, Pixels p, DdsKind kind, byte use, int max)
        {
            if (byContent.TryGetValue(key, out int i)) return i;
            byContent[key] = i = files.Count;
            string name = "tex_" + i.ToString("00") + (use == 1 ? "_normal" : use == 2 ? "_glow" : "") + ".dds";
            files.Add(new Output { File = name, Use = use });
            Dds.Write(Path.Combine(folder, name), p.ForGame(max), kind);
            return i;
        }

        static bool Transparent(Pixels p)
        {
            for (int i = 3; i < p.D.Length; i += 4) if (p.D[i] < 250) return true;
            return false;
        }

        /// Olha o alfa so onde as faces passam, porque atlas costuma ter sobra transparente. Muito arquivo marca o corpo
        /// inteiro como translucido sem ser, e isso faria a skin aparecer do avesso no jogo.
        static AlphaKind FromTexture(Model m, int mat, Pixels p, AlphaKind said)
        {
            int n = 0, holes = 0, half = 0;
            for (int t = 0; t < m.TriMaterial.Count; t++)
            {
                if (m.TriMaterial[t] != mat) continue;
                Corner a = m.Corners[t * 3], b = m.Corners[t * 3 + 1], c = m.Corners[t * 3 + 2];
                for (int k = 0; k < 4; k++)
                {
                    double x = k == 1 ? .7 : k == 0 ? 1 / 3.0 : .15, y = k == 2 ? .7 : k == 0 ? 1 / 3.0 : .15, z = 1 - x - y;
                    double u = a.U * x + b.U * y + c.U * z, v = a.T * x + b.T * y + c.T * z;
                    int px = Math.Min(p.W - 1, (int)((u - Math.Floor(u)) * p.W)), py = Math.Min(p.H - 1, (int)((1 - (v - Math.Floor(v))) * p.H));
                    int alpha = p.D[(py * p.W + px) * 4 + 3];
                    n++;
                    if (alpha < 128) holes++;
                    if (alpha > 20 && alpha < 235) half++;
                }
            }
            if (said == AlphaKind.Blend && half * 10 > n) return AlphaKind.Blend;
            return holes * 100 > n ? AlphaKind.Cutout : AlphaKind.Opaque;
        }

        static void WriteFwm(string path, Model m, Rig rig, bool skinned, List<Part> parts, List<Output> files, int[,] slots, string sync, string character)
        {
            using (var f = new BinaryWriter(File.Create(path), new UTF8Encoding(false)))
            {
                f.Write(0x314D5746);    // "FWM1"
                f.Write(FormatVersion);
                f.Write(skinned ? 1 : 0);
                f.Write(sync);
                f.Write("Farewell Importer " + Cli.Version);

                string prefix = character == "Ruby" ? "Bip001" : character == "Any" ? "Weiss" : character;
                f.Write(skinned ? Slots.Count : 0);
                for (int s = 0; skinned && s < Slots.Count; s++)
                {
                    f.Write(prefix + " " + Slots.GameNames[s]);
                    f.Write((byte)0);   // 0 corpo, 1 dedo, 2 mola
                    f.Write((short)Slots.Parent[s]);
                    Vec(f, rig.Heads[s]); Vec(f, rig.Tails[s]);
                }

                f.Write(files.Count);
                foreach (Output t in files) { f.Write(t.File); f.Write(t.Use); }

                // So os materiais que alguma parte usa
                var map = new Dictionary<int, int>();
                foreach (Part p in parts) map.TryAdd(p.Material, map.Count);
                f.Write(map.Count);
                foreach (int i in map.Keys)
                {
                    ModelMaterial mat = m.Materials[i];
                    f.Write(mat.Name);
                    for (int k = 0; k < 3; k++) f.Write((short)slots[i, k]);
                    f.Write((float)mat.R); f.Write((float)mat.G); f.Write((float)mat.B); f.Write(1f);
                    f.Write((float)mat.EmR); f.Write((float)mat.EmG); f.Write((float)mat.EmB);
                    f.Write((byte)mat.Alpha);
                    f.Write((float)mat.Cutoff);
                    f.Write((byte)(mat.DoubleSided ? 1 : 0));
                }

                f.Write(parts.Count);
                foreach (Part p in parts)
                {
                    f.Write((short)map[p.Material]);
                    f.Write((byte)(p.Tangents ? 1 : 0));
                    f.Write(p.Vertices.Count);
                    f.Write(p.Triangles.Length);
                    foreach (Vertex v in p.Vertices)
                    {
                        f.Write(v.Px); f.Write(v.Py); f.Write(v.Pz);
                        f.Write(v.Nx); f.Write(v.Ny); f.Write(v.Nz);
                        f.Write(v.U); f.Write(v.V);
                        if (p.Tangents) { f.Write(v.Tx); f.Write(v.Ty); f.Write(v.Tz); f.Write(v.Tw); }
                        if (skinned)
                        {
                            f.Write(v.B0); f.Write(v.B1); f.Write(v.B2); f.Write(v.B3);
                            f.Write(v.W0); f.Write(v.W1); f.Write(v.W2); f.Write(v.W3);
                        }
                    }
                    foreach (int i in p.Triangles) f.Write((ushort)i);
                }
            }
        }

        static void Vec(BinaryWriter f, V3 p) { f.Write((float)-p.X); f.Write((float)p.Y); f.Write((float)p.Z); }
    }
}
