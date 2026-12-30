using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace FarewellImporter
{
    internal sealed class Options
    {
        public string Input, Name, Character = "Any", Mode = "auto";
        public double Height, Yaw;       // Height 0 = altura da personagem
        public bool HideWeapon, HeldWeapon, Mirror;   // HeldWeapon: arma soldada na mao; Mirror: troca os lados
        public string WeaponFor = "Any";            // quem usa a arma do modelo; as outras ficam com a propria
        public int MaxTexture = 2048, MaxTriangles;                 // MaxTriangles 0 = nao reduz
        public List<string> RemoveMaterials = new List<string>();   // somem da skin
        public List<string> WeaponMaterials = new List<string>();   // so existem na versao com arma
        public IDictionary<string, string> BoneMap;
    }

    internal sealed class Result
    {
        public string SkinId, Folder, Method, Mode;
        public int Vertices, Triangles, SourceTriangles, Textures;
        public Pixels Preview;
        public readonly List<string> Warnings = new List<string>();
        public readonly string[] Bones = new string[Slots.Count];
    }

    internal static class Converter
    {
        public static readonly string[] Characters = { "Any", "Ruby", "Weiss", "Blake", "Yang", "Jaune", "Nora", "Pyrrha", "Ren" };
        static readonly double[] Heights = { 1.60, 1.54, 1.60, 1.66, 1.72, 1.82, 1.56, 1.75, 1.74 };

        public static string SkinId(string name)
        {
            var sb = new StringBuilder();
            foreach (char c in name ?? "")
                sb.Append(char.IsLetterOrDigit(c) && c < 128 || c == '-' ? c : '_');
            string s = sb.ToString().Trim('_', '-');
            while (s.Contains("__")) s = s.Replace("__", "_");
            if (s.Length > 60) s = s.Substring(0, 60);
            if (s.Length > 0 && (name.Length < 3 || s.Length >= 2)) return s;
            // Nome todo fora do alfabeto latino (japones, por exemplo): codigo fixo a partir dele
            uint h = 2166136261;
            foreach (char c in name ?? "") h = (h ^ c) * 16777619;
            return "Skin_" + h.ToString("X8");
        }

        /// Converte para uma pasta nova dentro de outRoot. So escreve depois de tudo calculado.
        public static Result Run(Options o, string outRoot)
        {
            if (!File.Exists(o.Input)) throw new ImportException("Arquivo não encontrado: " + o.Input);
            int who = Array.FindIndex(Characters, c => c.Equals(o.Character, StringComparison.OrdinalIgnoreCase));
            if (who < 0) throw new ImportException("Personagem desconhecida: " + o.Character);
            string display = string.IsNullOrWhiteSpace(o.Name) ? Path.GetFileNameWithoutExtension(o.Input) : o.Name.Trim();
            display = display.Replace('\r', ' ').Replace('\n', ' ');

            Model m = ModelLoader.Load(o.Input);
            RemoveMaterials(m, o.RemoveMaterials);
            if (o.Mirror) HeldWeapon.Mirror(m);
            var res = new Result { SkinId = SkinId(display) };
            Rig rig = null;
            int[] boneToSlot = null;
            double target = o.Height > 0 ? o.Height : Heights[who];

            if (o.Mode != "static" && o.Mode != "unrigged" && m.HasRig)
            {
                rig = BoneMapper.Map(m, o.BoneMap, out boneToSlot);
                if (rig == null)
                {
                    if (o.Mode == "rigged") throw new ImportException("Não reconheci um esqueleto humano neste modelo.");
                    m.Warn("O esqueleto do arquivo não parece humano. Os ossos foram recriados, e o resultado precisa ser conferido no jogo.");
                }
            }
            else if (o.Mode == "rigged") throw new ImportException("Este modelo não tem esqueleto.");

            if (o.HeldWeapon && (rig != null || o.Mode == "static")) throw new ImportException("A arma da mão só é separada em modelo sem esqueleto. Neste, use --weapon-materials.");
            if (rig != null) FaceForward(m, rig);
            if (o.Yaw != 0) Turn(m, rig, Mat.RotateAxis(1, o.Yaw));
            double h = Place(m, rig, boneToSlot, target);

            double[][] w = null;
            if (o.Mode != "static")
            {
                if (rig == null)
                {
                    rig = AutoRig.Fit(m, h);
                    w = AutoRig.Weights(m, rig, h);
                    if (o.HeldWeapon) { w = HeldWeapon.Split(m, w, rig, h); foreach (ModelMaterial x in m.Materials) if (x.Name.StartsWith(HeldWeapon.Material)) o.WeaponMaterials.Add(x.Name); }
                    if (rig.Region != null) w = HeldWeapon.FreeArms(m, w, rig, h);
                    if (o.Yaw == 0) m.Warn("Sem esqueleto, não há como saber para que lado o modelo olha. Se ele sair de costas, gire 180 graus.");
                }
                else
                {
                    rig.ComputeTails();
                    w = Collect(m, rig, boneToSlot);
                    foreach (int s in rig.Estimated) m.Warn("O modelo não tem o osso: " + Slots.Friendly[s] + ". A posição foi estimada.");
                }
                res.Method = rig.Method;
                for (int s = 0; s < Slots.Count; s++) res.Bones[s] = rig.Source[s] >= 0 ? m.Bones[rig.Source[s]].Name : null;
            }
            res.Mode = w != null ? "skinned" : "static";
            for (int i = 0; i < m.Materials.Count; i++)
            {
                ModelMaterial mat = m.Materials[i];
                if (mat.MissingTexture != null && m.TriMaterial.Contains(i)) m.Warn("Não encontrei a textura '" + mat.MissingTexture + "' do material '" + mat.Name + "'. Deixe as texturas na pasta do modelo.");
            }

            res.Folder = Path.Combine(outRoot, res.SkinId);
            SkinWriter.Write(m, rig, w, res, o, display, Characters[who]);
            res.Warnings.AddRange(m.Warnings);
            return res;
        }

        public static bool[] Pick(Model m, List<string> names)
        {
            var hit = new bool[m.Materials.Count];
            foreach (string n in names)
            {
                bool any = false;
                for (int i = 0; i < hit.Length; i++) if (m.Materials[i].Name.Equals(n, StringComparison.OrdinalIgnoreCase)) hit[i] = any = true;
                if (!any) throw new ImportException("O modelo não tem o material '" + n + "'. Use --list-materials para ver os nomes.");
            }
            return hit;
        }

        static void RemoveMaterials(Model m, List<string> names)
        {
            if (names.Count == 0) return;
            bool[] gone = Pick(m, names);
            int o = 0;
            for (int t = 0; t < m.TriMaterial.Count; t++)
            {
                if (gone[m.TriMaterial[t]]) continue;
                for (int k = 0; k < 3; k++) m.Corners[o * 3 + k] = m.Corners[t * 3 + k];
                m.TriMaterial[o++] = m.TriMaterial[t];
            }
            if (o == 0) throw new ImportException("Não sobrou nenhuma parte do modelo depois de tirar os materiais.");
            m.Corners.RemoveRange(o * 3, m.Corners.Count - o * 3);
            m.TriMaterial.RemoveRange(o, m.TriMaterial.Count - o);
        }

        /// Topo da cabeca pelo meio do cranio. Orelhas altas, chifres e cabelo espetado nao encolhem o corpo.
        static double HeadTop(Model m, Rig rig, int[] boneToSlot, double max)
        {
            var head = new List<V3>();
            for (int i = 0; i < m.Positions.Count; i++)
            {
                if (m.Weights[i] == null) continue;
                double s = 0;
                foreach (Influence f in m.Weights[i]) if (boneToSlot[f.Bone] == Slots.Head) s += f.Weight;
                if (s > .5) head.Add(m.Positions[i]);
            }
            V3 c = rig.Heads[Slots.Head];
            if (head.Count < 30) return max;
            var side = new List<double>();
            foreach (V3 p in head) side.Add(Math.Abs(p.X - c.X));
            side.Sort();
            double half = side[side.Count * 9 / 10] * .35, top = double.MinValue;
            int n = 0;
            foreach (V3 p in head) if (Math.Abs(p.X - c.X) <= half) { top = Math.Max(top, p.Y); n++; }
            return n >= 8 && top > c.Y ? top : max;
        }

        static void Turn(Model m, Rig rig, Mat r)
        {
            m.Transform(r);
            if (rig != null) for (int s = 0; s < Slots.Count; s++) rig.Heads[s] = r.Point(rig.Heads[s]);
        }

        /// Poe o modelo em pe e de frente usando os proprios ossos, qualquer que seja o eixo do arquivo.
        static void FaceForward(Model m, Rig rig)
        {
            V3[] h = rig.Heads;
            V3 left = (h[Slots.ArmL + 1] - h[Slots.ArmR + 1]).Normalized + (h[Slots.LegL] - h[Slots.LegR]).Normalized;
            V3 up = V3.Lerp(h[Slots.ArmL + 1], h[Slots.ArmR + 1], .5) - V3.Lerp(h[Slots.LegL], h[Slots.LegR], .5);
            if (left.Length < .5 || up.Length < 1e-9) return;
            // Encaixa no eixo mais proximo, para nao entortar um modelo que so esta um pouco inclinado
            V3 y = Snap(up), x = left - y * left.Dot(y);
            if (x.Length < .3) return;
            x = Snap(x);
            V3 z = x.Cross(y);
            Turn(m, rig, Mat.Columns(x, y, z).Transposed3());
        }

        static V3 Snap(V3 v)
        {
            double a = Math.Abs(v.X), b = Math.Abs(v.Y), c = Math.Abs(v.Z);
            return a >= b && a >= c ? new V3(Math.Sign(v.X), 0, 0) : b >= c ? new V3(0, Math.Sign(v.Y), 0) : new V3(0, 0, Math.Sign(v.Z));
        }

        /// Ajusta a altura, apoia os pes em Y=0 e centraliza pelo quadril (nao pela caixa, que inclui cabelo e capa).
        static double Place(Model m, Rig rig, int[] boneToSlot, double target)
        {
            V3 min, max;
            m.Bounds(out min, out max);
            double floor = min.Y, top = max.Y, cx = (min.X + max.X) / 2, cz = (min.Z + max.Z) / 2;
            if (rig != null)
            {
                double feet = 1e30;
                for (int i = 0; i < m.Positions.Count; i++)
                {
                    if (m.Weights[i] == null) continue;
                    foreach (Influence f in m.Weights[i])
                    {
                        int s = boneToSlot[f.Bone];
                        if (f.Weight > .4 && (s == Slots.LegL + 2 || s == Slots.LegR + 2)) feet = Math.Min(feet, m.Positions[i].Y);
                    }
                }
                if (feet < 1e29) floor = feet;
                V3 hips = V3.Lerp(rig.Heads[Slots.LegL], rig.Heads[Slots.LegR], .5);
                cx = hips.X; cz = hips.Z;
                top = HeadTop(m, rig, boneToSlot, max.Y);
            }
            else
            {
                // Sem ossos: usa o meio das pernas, abaixo de 40% da altura
                double lim = min.Y + (max.Y - min.Y) * .4, x0 = 1e30, x1 = -1e30, sz = 0; int n = 0;
                foreach (V3 p in m.Positions) if (p.Y < lim) { x0 = Math.Min(x0, p.X); x1 = Math.Max(x1, p.X); sz += p.Z; n++; }
                if (n > 8) { cx = (x0 + x1) / 2; cz = sz / n; }
            }
            double height = top - floor;
            if (!(height > 1e-9)) throw new ImportException("O modelo não tem altura. Confira se ele está em pé.");
            double k = target / height;
            Mat place = Mat.Scale(new V3(k, k, k)) * Mat.Translate(new V3(-cx, -floor, -cz));
            Turn(m, rig, place);
            return target;
        }

        static double[][] Collect(Model m, Rig rig, int[] boneToSlot)
        {
            int n = m.Positions.Count, loose = 0;
            var w = new double[n][];
            for (int i = 0; i < n; i++)
            {
                w[i] = new double[Slots.Count];
                double sum = 0;
                if (m.Weights[i] != null)
                    foreach (Influence f in m.Weights[i]) { w[i][boneToSlot[f.Bone]] += f.Weight; sum += f.Weight; }
                if (sum > 1e-6) continue;
                loose++;
                int best = 0; double d = 1e30;
                for (int s = 0; s < Slots.Count; s++) { double e = AutoRig.Segment(m.Positions[i], rig.Heads[s], rig.Tails[s]); if (e < d) { d = e; best = s; } }
                w[i][best] = 1;
            }
            if (loose > n / 50) m.Warn(loose + " vértices não tinham osso e foram presos ao mais próximo.");
            return w;
        }
    }
}
