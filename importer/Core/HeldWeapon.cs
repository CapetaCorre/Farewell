using System;
using System.Collections.Generic;

namespace FarewellImporter
{
    /// Arma soldada na mao do modelo: acha o eixo dela, separa em um material proprio e fecha os cortes no punho.
    internal static class HeldWeapon
    {
        public const string Material = "Arma na mão";

        /// Devolve os pesos, com os pontos novos no fim.
        public static double[][] Split(Model m, double[][] w, Rig rig, double h)
        {
            if (rig.Region == null) throw new ImportException("A arma da mão só é separada em modelo sem esqueleto e com os braços para baixo. Nos outros, use --weapon-materials.");
            int count = m.Positions.Count;
            int[] same = Weld(m);
            var near = new HashSet<int>[count];
            for (int t = 0; t < m.TriMaterial.Count; t++)
                for (int k = 0; k < 3; k++)
                {
                    int a = same[m.Corners[t * 3 + k].V], b = same[m.Corners[t * 3 + (k + 1) % 3].V];
                    (near[a] ??= new HashSet<int>()).Add(b); (near[b] ??= new HashSet<int>()).Add(a);
                }

            // A mao que segura algo e a que alcanca mais longe do punho
            int hand = 0; double reach = 0;
            foreach (int s in new[] { Slots.ArmL + 3, Slots.ArmR + 3 })
                for (int i = 0; i < count; i++)
                    if (w[i][s] > .5) { double d = (m.Positions[i] - rig.Heads[s]).Length; if (d > reach) { reach = d; hand = s; } }
            if (reach < .2 * h) throw new ImportException("Não achei uma arma na mão deste modelo.");
            V3 wrist = rig.Heads[hand];

            // Eixo pela parte longe da mao; o passo das fatias acompanha o tamanho do modelo
            var far = new List<V3>();
            for (int i = 0; i < count; i++) if (w[i][hand] > .5 && (m.Positions[i] - wrist).Length > .45 * reach) far.Add(m.Positions[i]);
            if (far.Count < 12) throw new ImportException("Não achei uma arma na mão deste modelo.");
            V3 c = new V3(); foreach (V3 p in far) c += p; c = c * (1.0 / far.Count);
            V3 axis = (c - wrist).Normalized;
            for (int k = 0; k < 60; k++) { V3 n = new V3(); foreach (V3 p in far) n += (p - c) * (p - c).Dot(axis); axis = n.Normalized; }
            var along = new double[count]; var off = new double[count];
            for (int i = 0; i < count; i++) { V3 d = m.Positions[i] - c; along[i] = d.Dot(axis); off[i] = (d - axis * along[i]).Length; }

            // Grossura da arma, da ponta para a mao. Perto do cabo ela so pode afinar.
            double step = .015 * h, lo = (wrist - c).Dot(axis) - reach; int bins = (int)(2.5 * reach / step) + 2;
            Func<int, int> bin = i => (int)Math.Floor((along[i] - lo) / step);
            var slices = new List<double>[bins];
            for (int i = 0; i < count; i++)
            {
                int b = bin(i);
                if (w[i][hand] > .5 && b >= 0 && b < bins) (slices[b] ??= new List<double>()).Add(off[i]);
            }
            int middle = (int)(-lo / step), grip = -1;
            var limit = new double[bins];
            double radius = Radius(slices[middle], 1e9);
            for (int b = middle; b < bins; b++) limit[b] = 1e9;
            for (int b = middle - 1; b >= 0; b--)
            {
                List<double> s = slices[b];
                if (s != null && s.Count > 5)
                {
                    int wide = 0; foreach (double r in s) if (r > radius * 1.3 + .003 * h) wide++;
                    if (wide * 4 > s.Count) { grip = b; break; }
                    radius = Math.Min(radius, Radius(s, radius * 1.3 + .003 * h));
                }
                limit[b] = radius * 1.3 + .003 * h;
            }
            for (int b = 0; b <= grip; b++) limit[b] = radius * 1.3 + .003 * h;
            if (grip < 0) throw new ImportException("A arma não termina na mão do modelo, e não deu para separar as duas.");

            var gun = new bool[count];
            for (int i = 0; i < count; i++) { int b = bin(i); gun[i] = w[i][hand] > .5 && b > grip && b < bins && off[i] < limit[b]; }
            double knuckle = -1e9;   // onde os dedos encostam no cabo
            for (int i = 0; i < count; i++)
                if (gun[i] && near[i] != null) foreach (int o in near[i]) { int b = Math.Max(0, Math.Min(bins - 1, bin(o))); if (!gun[o] && b < middle && off[o] >= limit[b]) knuckle = Math.Max(knuckle, along[i]); }
            for (int i = 0; i < count; i++) if (along[i] <= knuckle) gun[i] = false;
            // O cabo do outro lado do punho: a peca fina, no mesmo eixo, que chega mais longe.
            // Um desvio pequeno do eixo na ponta fica grande la atras, entao ele e refeito com as duas partes ate assentar.
            V3 mouth = c + axis * Math.Max(knuckle, lo + (grip + 1) * step);
            double thin = radius * 1.3 + .004 * h;
            List<int> tail = null;
            for (int round = 0; round < 8; round++)
            {
                Refit(m, gun, tail, step, ref c, ref axis);
                double front = (mouth - c).Dot(axis), end = front - .1 * h;
                for (int i = 0; i < count; i++) { V3 d = m.Positions[i] - c; along[i] = d.Dot(axis); off[i] = (d - axis * along[i]).Length; }
                bool Thin(int i) { return off[i] < thin && along[i] < front && !gun[i]; }
                var seen = new bool[count]; tail = null;
                for (int i = 0; i < count; i++)
                {
                    if (seen[i] || same[i] != i || near[i] == null || !Thin(i)) continue;
                    var part = new List<int> { i }; seen[i] = true; double min = along[i];
                    for (int k = 0; k < part.Count; k++)
                    {
                        min = Math.Min(min, along[part[k]]);
                        foreach (int o in near[part[k]]) if (!seen[o] && Thin(o)) { seen[o] = true; part.Add(o); }
                    }
                    if (min < end && part.Count > 12) { end = min; tail = part; }
                }
                if (tail == null) break;
            }
            if (tail != null)
            {
                double touch = 1e9;   // onde a mao encosta no cabo
                foreach (int i in tail) foreach (int o in near[i]) if (off[o] >= thin) touch = Math.Min(touch, along[i]);
                touch += .02 * h;     // o que sobra ali e so um toco
                foreach (int i in tail) if (along[i] < touch) gun[i] = true;
                // O resto do cabo, dentro do punho, tambem e da mao
                double top = (mouth - c).Dot(axis);
                for (int i = 0; i < count; i++)
                    if (along[i] >= touch - step && along[i] <= top && off[i] < thin * 1.25) { Array.Clear(w[i], 0, w[i].Length); w[i][hand] = 1; }
            }
            for (int i = 0; i < count; i++) gun[i] = gun[same[i]] || gun[i];

            // Triangulos da arma ganham um material igual, so com outro nome
            var copy = new Dictionary<int, int>(); int total = m.TriMaterial.Count, taken = 0;
            var isGun = new bool[total];
            for (int t = 0; t < total; t++)
            {
                if (!gun[m.Corners[t * 3].V] || !gun[m.Corners[t * 3 + 1].V] || !gun[m.Corners[t * 3 + 2].V]) continue;
                isGun[t] = true; taken++;
            }
            if (taken < 20 || taken > total / 2) throw new ImportException("Não deu para separar a arma da mão deste modelo.");
            for (int i = 0; i < count; i++) if (gun[i]) { Array.Clear(w[i], 0, w[i].Length); w[i][hand] = 1; }

            var border = new Dictionary<int, (Corner A, Corner B, int Material)>(); var owner = new HashSet<(int, int)>();
            for (int t = 0; t < total; t++) if (isGun[t]) for (int k = 0; k < 3; k++) owner.Add((same[m.Corners[t * 3 + k].V], same[m.Corners[t * 3 + (k + 1) % 3].V]));
            for (int t = 0; t < total; t++)
            {
                if (isGun[t]) continue;
                for (int k = 0; k < 3; k++)
                {
                    Corner a = m.Corners[t * 3 + k], b = m.Corners[t * 3 + (k + 1) % 3];
                    if (owner.Contains((same[b.V], same[a.V]))) border[same[b.V]] = (b, a, m.TriMaterial[t]);
                }
            }
            for (int t = 0; t < total; t++)
            {
                if (!isGun[t]) continue;
                int from = m.TriMaterial[t];
                if (!copy.TryGetValue(from, out int to))
                {
                    copy[from] = to = m.Materials.Count;
                    m.Materials.Add(m.Materials[from].Copy(Material + (copy.Count > 1 ? " " + copy.Count : "")));
                }
                m.TriMaterial[t] = to;
            }
            byte arm = (byte)(hand == Slots.ArmL + 3 ? 1 : 2);
            for (int i = 0; i < count; i++) if (w[i][hand] >= 1) rig.Region[i] = arm;   // o cabo pode passar rente ao tronco
            w = Close(m, w, border, same);
            int old = rig.Region.Length; Array.Resize(ref rig.Region, w.Length);
            for (int i = old; i < w.Length; i++) rig.Region[i] = arm;
            return w;
        }

        /// Braco fundido na lateral do tronco: abaixo da axila, tira os triangulos que ligam um ao outro e tampa os dois lados.
        /// Sem isso a malha estica entre a mao e o corpo quando o braco se mexe.
        public static double[][] FreeArms(Model m, double[][] w, Rig rig, double h)
        {
            double armpit = Math.Min(rig.Heads[Slots.ArmL + 1].Y, rig.Heads[Slots.ArmR + 1].Y) - .06 * h;
            int[] same = Weld(m); int total = m.TriMaterial.Count, kept = 0;
            var gone = new HashSet<(int, int)>(); var cut = new bool[total];
            for (int t = 0; t < total; t++)
            {
                int arms = 0; double y = -1e30;
                for (int k = 0; k < 3; k++) { int v = m.Corners[t * 3 + k].V; if (rig.Region[v] == 1 || rig.Region[v] == 2) arms++; y = Math.Max(y, m.Positions[v].Y); }
                cut[t] = arms > 0 && arms < 3 && y < armpit;
                if (cut[t]) for (int k = 0; k < 3; k++) gone.Add((same[m.Corners[t * 3 + k].V], same[m.Corners[t * 3 + (k + 1) % 3].V]));
            }
            if (gone.Count == 0) return w;
            // Lascas que o corte deixou soltas tambem saem
            var root = new int[same.Length]; for (int i = 0; i < root.Length; i++) root[i] = i;
            int Find(int i) { while (root[i] != i) i = root[i] = root[root[i]]; return i; }
            for (int t = 0; t < total; t++) if (!cut[t]) for (int k = 1; k < 3; k++) root[Find(same[m.Corners[t * 3 + k].V])] = Find(same[m.Corners[t * 3].V]);
            var size = new int[root.Length]; var edge = new HashSet<int>();
            for (int t = 0; t < total; t++) if (!cut[t]) size[Find(same[m.Corners[t * 3].V])]++;
            foreach (var g in gone) edge.Add(Find(g.Item1));
            for (int t = 0; t < total; t++) { int q = Find(same[m.Corners[t * 3].V]); if (!cut[t] && edge.Contains(q) && size[q] < total * .005) cut[t] = true; }

            var border = new Dictionary<int, (Corner A, Corner B, int Material)>();
            for (int t = 0; t < total; t++)
            {
                if (cut[t]) continue;
                for (int k = 0; k < 3; k++)
                {
                    Corner a = m.Corners[t * 3 + k], b = m.Corners[t * 3 + (k + 1) % 3];
                    if (gone.Contains((same[b.V], same[a.V]))) border[same[b.V]] = (b, a, m.TriMaterial[t]);
                }
                for (int k = 0; k < 3; k++) m.Corners[kept * 3 + k] = m.Corners[t * 3 + k];
                m.TriMaterial[kept++] = m.TriMaterial[t];
            }
            m.Corners.RemoveRange(kept * 3, m.Corners.Count - kept * 3); m.TriMaterial.RemoveRange(kept, total - kept);
            w = Close(m, w, border, same);
            Array.Resize(ref rig.Region, w.Length);
            return w;
        }

        /// Reta pelo meio de cada fatia da arma.
        static void Refit(Model m, bool[] gun, List<int> tail, double step, ref V3 c, ref V3 axis)
        {
            var ends = new Dictionary<int, (V3 Min, V3 Max)>();
            var use = tail != null ? new List<int>(tail) : new List<int>();
            for (int i = 0; i < gun.Length; i++) if (gun[i]) use.Add(i);
            foreach (int i in use)
            {
                double t = (m.Positions[i] - c).Dot(axis); int b = (int)Math.Floor(t / step);
                V3 p = m.Positions[i] - axis * t;
                if (!ends.TryGetValue(b, out var e)) e = (p, p);
                ends[b] = (new V3(Math.Min(e.Min.X, p.X), Math.Min(e.Min.Y, p.Y), Math.Min(e.Min.Z, p.Z)), new V3(Math.Max(e.Max.X, p.X), Math.Max(e.Max.Y, p.Y), Math.Max(e.Max.Z, p.Z)));
            }
            var mids = new List<V3>(); V3 mid = new V3();
            foreach (var e in ends) { V3 p = (e.Value.Min + e.Value.Max) * .5 + axis * ((e.Key + .5) * step); mids.Add(p); mid += p; }
            c = mid * (1.0 / mids.Count);
            for (int k = 0; k < 60; k++) { V3 n = new V3(); foreach (V3 p in mids) n += (p - c) * (p - c).Dot(axis); axis = n.Normalized; }
        }

        /// Tampa cada buraco com um leque ate o centro.
        static double[][] Close(Model m, double[][] w, Dictionary<int, (Corner A, Corner B, int Material)> border, int[] same)
        {
            var rows = new List<double[]>(w);
            while (border.Count > 0)
            {
                int first = 0; foreach (int k in border.Keys) { first = k; break; }
                var loop = new List<(Corner A, Corner B, int Material)>();
                for (int k = first; border.Remove(k, out var e); k = same[e.B.V]) loop.Add(e);
                if (loop.Count < 3) continue;
                V3 mid = new V3(), n = new V3();
                foreach (var e in loop) { mid += m.Positions[e.A.V]; }
                mid = mid * (1.0 / loop.Count);
                foreach (var e in loop) n += (m.Positions[e.A.V] - mid).Cross(m.Positions[e.B.V] - mid);
                n = n.Normalized;
                int id = m.Positions.Count;
                m.Positions.Add(mid);
                if (m.Weights.Count > 0) m.Weights.Add(new Influence[0]);
                rows.Add((double[])w[loop[0].A.V].Clone());
                Corner center = new Corner { V = id, N = n };
                foreach (var e in loop) { Corner a = e.A, b = e.B; a.N = b.N = n; center.U = a.U; center.T = a.T; m.AddTriangle(e.Material, a, b, center); }
            }
            return rows.ToArray();
        }

        static double Radius(List<double> s, double max)
        {
            var r = new List<double>();
            if (s != null) foreach (double x in s) if (x <= max) r.Add(x);
            if (r.Count == 0) return max < 1e8 ? max : throw new ImportException("Não achei uma arma na mão deste modelo.");
            r.Sort();
            return r[(int)(.9 * (r.Count - 1))];
        }

        static int[] Weld(Model m)
        {
            var ids = new Dictionary<(long, long, long), int>(); var same = new int[m.Positions.Count];
            for (int i = 0; i < same.Length; i++)
            {
                V3 p = m.Positions[i]; var k = ((long)Math.Round(p.X * 1e5), (long)Math.Round(p.Y * 1e5), (long)Math.Round(p.Z * 1e5));
                if (!ids.TryGetValue(k, out same[i])) ids[k] = same[i] = i;
            }
            return same;
        }

        /// Troca esquerda por direita, para a arma cair na mao com que a personagem luta.
        public static void Mirror(Model m)
        {
            if (m.HasRig) throw new ImportException("Só dá para espelhar um modelo sem esqueleto.");
            for (int i = 0; i < m.Positions.Count; i++) { V3 p = m.Positions[i]; m.Positions[i] = new V3(-p.X, p.Y, p.Z); }
            for (int i = 0; i < m.Corners.Count; i++) { Corner c = m.Corners[i]; c.N = new V3(-c.N.X, c.N.Y, c.N.Z); m.Corners[i] = c; }
            for (int i = 0; i < m.Corners.Count; i += 3) { Corner c = m.Corners[i]; m.Corners[i] = m.Corners[i + 1]; m.Corners[i + 1] = c; }
        }
    }
}
