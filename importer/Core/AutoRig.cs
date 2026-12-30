using System;
using System.Collections.Generic;

namespace FarewellImporter
{
    /// Cria os 19 ossos e os pesos de um modelo sem esqueleto, em pe e de frente para +Z.
    internal static class AutoRig
    {
        // Proporcoes da Weiss (1,60 m), as mesmas do import_glb_skin.py
        static readonly double[,] Rest = {
            {0,.54,0},{0,.72,0},{0,1.00,0},{0,1.24,0},{0,1.34,0},
            {.04,1.04,-.02},{.19,1.00,-.02},{.25,.80,-.02},{.26,.62,.01},
            {-.04,1.04,-.02},{-.19,1.00,-.02},{-.25,.80,-.02},{-.26,.62,.01},
            {.09,.54,0},{.09,.28,0},{.09,.06,0},{-.09,.54,0},{-.09,.28,0},{-.09,.06,0} };

        /// O modelo ja deve ter os pes em Y=0 e a altura h.
        public static Rig Fit(Model m, double h)
        {
            var r = new Rig { Method = "ossos criados pelo importador" };
            for (int i = 0; i < Slots.Count; i++)
            {
                r.Source[i] = -1;
                r.Heads[i] = new V3(Rest[i, 0], Rest[i, 1], Rest[i, 2]) * (h / 1.6);
            }
            V3 min, max;
            m.Bounds(out min, out max);
            // Bracos: procura o alcance lateral na metade de cima
            var tips = new V3[2]; var shoulders = new V3[2]; var ok = new bool[2];
            for (int side = 0; side < 2; side++)
            {
                double sg = side == 0 ? 1 : -1, reach = 0;
                foreach (V3 p in m.Positions) if (p.Y >= .42 * h && p.Y <= .9 * h) reach = Math.Max(reach, p.X * sg);
                if (reach < .24 * h) continue;
                V3 tip = new V3(), sh = new V3(); int nt = 0, ns = 0;
                foreach (V3 p in m.Positions)
                {
                    if (p.Y < .42 * h || p.Y > .9 * h) continue;
                    double x = p.X * sg;
                    if (x >= reach * .86) { tip += p; nt++; }
                    if (x >= .13 * h && x <= .22 * h && p.Y > .6 * h) { sh += p; ns++; }
                }
                tip = tip * (1.0 / nt);
                sh = ns > 0 ? sh * (1.0 / ns) : new V3(0, .76 * h, tip.Z);
                shoulders[side] = new V3(sg * .11 * h, sh.Y, sh.Z);
                tips[side] = new V3(sg * reach * .88, tip.Y, tip.Z);
                ok[side] = true;
            }
            if (ok[0] && ok[1])
            {
                for (int side = 0; side < 2; side++)
                {
                    int a = side == 0 ? Slots.ArmL : Slots.ArmR;
                    r.Heads[a] = new V3((side == 0 ? 1 : -1) * .035 * h, shoulders[side].Y + .01 * h, shoulders[side].Z);
                    r.Heads[a + 1] = shoulders[side];
                    r.Heads[a + 2] = V3.Lerp(shoulders[side], tips[side], .5);
                    r.Heads[a + 3] = tips[side];
                }
                double sy = (shoulders[0].Y + shoulders[1].Y) / 2, sz = (shoulders[0].Z + shoulders[1].Z) / 2;
                r.Heads[Slots.Spine1] = new V3(0, .6 * h, sz);
                r.Heads[Slots.Neck] = new V3(0, sy + .02 * h, sz);
                r.Heads[Slots.Head] = new V3(0, sy + .08 * h, sz);
            }
            else if (ArmsDown(m, r, h))
            {
                m.Warn("Os braços estão junto do corpo. Eles foram separados do tronco pelo formato, e o resultado precisa ser conferido no jogo.");
                r.ComputeTails();
                return r;
            }
            else m.Warn("Os braços estão junto do corpo, então os ossos deles ficaram em posição estimada. O melhor é usar o modelo em pose T ou A.");

            for (int side = 0; side < 2; side++)
            {
                double sg = side == 0 ? 1 : -1; V3 leg = new V3(); int nl = 0;
                foreach (V3 p in m.Positions) if (p.Y >= .08 * h && p.Y <= .35 * h && p.X * sg > .015 * h && p.X * sg < .25 * h) { leg += p; nl++; }
                if (nl < 8) continue;
                leg = leg * (1.0 / nl);
                double x = sg * Math.Max(.045 * h, Math.Min(.18 * h, leg.X * sg));
                int l = side == 0 ? Slots.LegL : Slots.LegR;
                r.Heads[l] = new V3(x, .48 * h, leg.Z);
                r.Heads[l + 1] = new V3(x, .26 * h, leg.Z);
                r.Heads[l + 2] = new V3(x, .055 * h, leg.Z);
                r.Heads[Slots.Pelvis] = new V3(0, .49 * h, leg.Z);
                r.Heads[Slots.Spine] = new V3(0, .54 * h, leg.Z);
            }
            r.ComputeTails();
            return r;
        }

        // Partes do corpo quando os bracos estao colados: tronco, braco E/D, perna E/D
        const byte Torso = 0, SideArm = 1, SideLeg = 3;

        /// Bracos caidos: acha o vao entre braco e tronco em fatias horizontais e marca a que parte cada vertice pertence.
        /// Sem vao dos dois lados devolve false e nao muda nada.
        static bool ArmsDown(Model m, Rig r, double h)
        {
            var grid = new Voxels(m, h);
            int rows, cols;
            bool[] slice = grid.Front(out rows, out cols);
            double size = grid.Size;
            Func<double, int> rowOf = y => Math.Max(0, Math.Min(rows - 1, (int)((y - grid.Origin.Y) / size)));
            Func<int, double> yOf = q => grid.Origin.Y + (q + .5) * size, xOf = c => grid.Origin.X + (c + .5) * size;

            // Meio do tronco pela metade de cima: um objeto na mao desloca o centro calculado pelos pes
            var mids = new List<double>();
            for (int q = rowOf(.7 * h); q <= rowOf(.9 * h); q++)
            {
                int a = -1, b = -1;
                for (int c = 0; c < cols; c++) if (slice[q * cols + c]) { if (a < 0) a = c; b = c; }
                if (a >= 0) mids.Add((xOf(a) + xOf(b)) / 2);
            }
            if (mids.Count == 0) return false;
            mids.Sort();
            double center = mids[mids.Count / 2];

            // Vao mais proximo do tronco, em cada lado, na altura do antebraco
            var half = new double[2];
            for (int side = 0; side < 2; side++)
            {
                var gaps = new List<double>();
                for (int q = rowOf(.4 * h); q <= rowOf(.62 * h); q++) { double g = Gap(slice, cols, q, center, side == 0 ? 1 : -1, xOf, size); if (g > .04 * h) gaps.Add(g); }
                if (gaps.Count < 3) return false;
                gaps.Sort();
                half[side] = gaps[gaps.Count / 2];
            }
            center += (half[0] - half[1]) / 2;
            double wide = (half[0] + half[1]) / 2;

            // Virilha: a fatia mais alta em que as pernas ja estao separadas
            int mid = (int)((center - grid.Origin.X) / size), crotchRow = -1;
            for (int q = rowOf(.2 * h); q <= rowOf(.55 * h); q++) if (!slice[q * cols + mid]) crotchRow = q;
            if (crotchRow < 0) return false;
            double crotch = yOf(crotchRow) + size;

            var top = new double[2]; var low = new double[2];
            for (int side = 0; side < 2; side++)
            {
                double sg = side == 0 ? 1 : -1;
                Func<int, bool> outside = q => { for (int c = 0; c < cols; c++) if (slice[q * cols + c] && (xOf(c) - center) * sg > wide + 1.5 * size) return true; return false; };
                int q0 = rowOf(.5 * h), a = q0, b = q0;
                if (!outside(q0)) return false;
                while (a + 1 < rows && outside(a + 1)) a++;
                while (b > 0 && outside(b - 1)) b--;
                top[side] = yOf(a); low[side] = yOf(b);
                if (top[side] > .92 * h || top[side] < .55 * h) return false;
            }
            // Um lado que desce ate o chao segura alguma coisa: a mao fica na altura da outra
            double shoulder = Math.Min(top[0], top[1]) - .02 * h;
            for (int side = 0; side < 2; side++)
                if (low[side] < .2 * h) low[side] = low[1 - side] >= .2 * h ? low[1 - side] : shoulder - .32 * h;

            m.Transform(Mat.Translate(new V3(-center, 0, 0)));
            int n = m.Positions.Count;
            r.Region = new byte[n];
            for (int i = 0; i < n; i++)
            {
                V3 p = m.Positions[i];
                int side = p.X >= 0 ? 0 : 1, q = rowOf(p.Y);
                double sg = side == 0 ? 1 : -1, x = Math.Abs(p.X), y = p.Y;
                double edge = 1e30;
                if (y <= top[side] + size)
                {
                    // Abaixo da virilha a referencia e a propria perna; acima, o tronco
                    double g = Gap(slice, cols, q, center + (y < crotch ? sg * wide * .5 : 0), sg, xOf, size);
                    if (g > 0) edge = y < crotch ? g + wide * .5 : g;
                    if (y >= low[side] - size && (edge > wide + 2 * size || edge < wide * .6)) edge = wide;
                }
                r.Region[i] = (byte)(x > edge ? SideArm + side : y < crotch - 2 * size ? SideLeg + side : Torso);   // a barra do tronco fica no tronco
            }
            Islands(m, r.Region);

            for (int side = 0; side < 2; side++)
            {
                double sg = side == 0 ? 1 : -1, wrist = low[side] + .25 * (shoulder - low[side]), elbow = (shoulder + wrist) / 2;
                int a = side == 0 ? Slots.ArmL : Slots.ArmR, l = side == 0 ? Slots.LegL : Slots.LegR;
                byte arm = (byte)(SideArm + side), leg = (byte)(SideLeg + side);
                V3 none = new V3(sg * wide, 0, 0), s = Middle(m, r.Region, arm, shoulder, .03 * h, none);
                r.Heads[a] = new V3(sg * wide * .3, shoulder + .01 * h, s.Z);
                r.Heads[a + 1] = new V3(sg * wide, shoulder, s.Z);
                r.Heads[a + 2] = Middle(m, r.Region, arm, elbow, .02 * h, none);
                r.Heads[a + 3] = Middle(m, r.Region, arm, wrist, .02 * h, r.Heads[a + 2]);
                V3 hip = Middle(m, r.Region, leg, crotch - .04 * h, .03 * h, new V3(sg * wide * .5, 0, 0));
                r.Heads[l] = new V3(hip.X, crotch - .01 * h, hip.Z);
                r.Heads[l + 1] = Middle(m, r.Region, leg, crotch * .53, .02 * h, hip);
                r.Heads[l + 2] = Middle(m, r.Region, leg, .06 * h, .02 * h, hip);
            }
            double z = (r.Heads[Slots.LegL].Z + r.Heads[Slots.LegR].Z) / 2;
            r.Heads[Slots.Pelvis] = new V3(0, crotch + .01 * h, z);
            r.Heads[Slots.Spine1] = new V3(0, shoulder - .13 * h, z);
            r.Heads[Slots.Spine] = V3.Lerp(r.Heads[Slots.Pelvis], r.Heads[Slots.Spine1], .35);
            r.Heads[Slots.Neck] = new V3(0, shoulder + .03 * h, z);
            r.Heads[Slots.Head] = new V3(0, shoulder + .09 * h, z);
            return true;
        }

        /// Pedaco de tronco ou perna que so encosta no braco e parte da mao: um dedo virado para dentro, por exemplo.
        static void Islands(Model m, byte[] region)
        {
            int n = region.Length; var root = new int[n]; var same = new Dictionary<(long, long, long), int>();
            for (int i = 0; i < n; i++)
            {
                V3 p = m.Positions[i]; var k = ((long)Math.Round(p.X * 1e5), (long)Math.Round(p.Y * 1e5), (long)Math.Round(p.Z * 1e5));
                if (!same.TryGetValue(k, out root[i])) same[k] = root[i] = i;
            }
            int Find(int i) { while (root[i] != i) i = root[i] = root[root[i]]; return i; }
            bool Arm(int i) { return region[i] == SideArm || region[i] == SideArm + 1; }
            var links = new List<(int Body, int Arm)>();
            for (int c = 0; c < m.Corners.Count; c++)
            {
                int a = m.Corners[c].V, b = m.Corners[c % 3 == 2 ? c - 2 : c + 1].V;
                if (Arm(a) != Arm(b)) links.Add(Arm(a) ? (b, a) : (a, b));
                else if (!Arm(a)) root[Find(a)] = Find(b);
            }
            var size = new int[n]; int all = 0;
            for (int i = 0; i < n; i++) if (!Arm(i)) { size[Find(i)]++; all++; }
            var side = new Dictionary<int, byte>();
            foreach (var l in links) if (size[Find(l.Body)] < all * .02) side[Find(l.Body)] = region[l.Arm];
            for (int i = 0; i < n; i++) if (!Arm(i) && side.TryGetValue(Find(i), out byte s)) region[i] = s;
        }

        /// Distancia do ponto x0 ate o primeiro vao que ainda tem corpo do outro lado; 0 se nao ha.
        static double Gap(bool[] slice, int cols, int row, double x0, double sg, Func<int, double> xOf, double size)
        {
            int c = (int)Math.Round((x0 - xOf(0)) / size), dir = sg > 0 ? 1 : -1;
            // Se o ponto cair num vao (entre as pernas), anda ate o corpo
            while (c >= 0 && c < cols && !slice[row * cols + c]) c += dir;
            while (c >= 0 && c < cols && slice[row * cols + c]) c += dir;
            int gap = c;
            while (c >= 0 && c < cols && !slice[row * cols + c]) c += dir;
            return c < 0 || c >= cols ? 0 : Math.Max(0, (xOf(gap) - x0) * sg);
        }

        static V3 Middle(Model m, byte[] region, byte part, double y, double band, V3 none)
        {
            V3 min = new V3(1e30, 1e30, 1e30), max = new V3(-1e30, -1e30, -1e30); int n = 0;
            for (int i = 0; i < region.Length; i++)
            {
                V3 p = m.Positions[i];
                if (region[i] != part || Math.Abs(p.Y - y) > band) continue;
                min = new V3(Math.Min(min.X, p.X), 0, Math.Min(min.Z, p.Z)); max = new V3(Math.Max(max.X, p.X), 0, Math.Max(max.Z, p.Z)); n++;
            }
            return n < 4 ? new V3(none.X, y, none.Z) : new V3((min.X + max.X) / 2, y, (min.Z + max.Z) / 2);
        }

        /// Ossos que podem mexer cada parte.
        static bool Allowed(byte part, int slot, V3 p, Rig rig, double h)
        {
            if (part == Torso) return slot < Slots.ArmL;
            if (part >= SideLeg) { int l = part == SideLeg ? Slots.LegL : Slots.LegR; return slot >= l && slot < l + 3; }
            int a = part == SideArm ? Slots.ArmL : Slots.ArmR;
            if (p.Y < rig.Heads[a + 3].Y - .02 * h) return slot == a + 3;   // mao e o que ela segura
            return slot > a && slot < a + 4;
        }

        /// Pesos por distancia medida por dentro do corpo, para um braco nao puxar o tronco ao lado.
        public static double[][] Weights(Model m, Rig rig, double h)
        {
            var grid = new Voxels(m, h);
            int n = m.Positions.Count;
            var dist = new double[Slots.Count][];
            for (int s = 0; s < Slots.Count; s++) dist[s] = grid.Distance(rig.Heads[s], rig.Tails[s]);

            // Junta vertices na mesma posicao (costuras de UV) para suavizar sem rasgar
            var weld = new int[n];
            var first = new Dictionary<V3, int>();
            for (int i = 0; i < n; i++)
            {
                int k;
                V3 p = m.Positions[i];
                var key = new V3(Math.Round(p.X / h * 5000), Math.Round(p.Y / h * 5000), Math.Round(p.Z / h * 5000));
                if (!first.TryGetValue(key, out k)) first[key] = k = i;
                weld[i] = k;
            }
            var w = new double[n][];
            for (int i = 0; i < n; i++)
            {
                if (weld[i] != i) continue;
                w[i] = new double[Slots.Count];
                int cell = grid.CellOf(m.Positions[i]);
                double best = 1e30;
                var d = new double[Slots.Count];
                for (int s = 0; s < Slots.Count; s++)
                {
                    if (rig.Region != null)
                    {
                        d[s] = Allowed(rig.Region[i], s, m.Positions[i], rig, h) ? Math.Max(.004 * h, Segment(m.Positions[i], rig.Heads[s], rig.Tails[s])) : 1e30;
                        best = Math.Min(best, d[s]);
                        continue;
                    }
                    double e = Segment(m.Positions[i], rig.Heads[s], rig.Tails[s]);
                    double g = dist[s][cell];
                    d[s] = Math.Max(.004 * h, g < 1e29 ? Math.Max(e, g) : 1e30);
                    best = Math.Min(best, d[s]);
                }
                if (best > 1e29) for (int s = 0; s < Slots.Count; s++) { d[s] = Math.Max(.004 * h, Segment(m.Positions[i], rig.Heads[s], rig.Tails[s])); best = Math.Min(best, d[s]); }
                double sum = 0;
                for (int s = 0; s < Slots.Count; s++) { double q = Math.Pow(best / d[s], 4); if (q < .04) q = 0; w[i][s] = q; sum += q; }
                for (int s = 0; s < Slots.Count; s++) w[i][s] /= sum;
            }

            for (int pass = 0; pass < 3; pass++)
            {
                var acc = new double[n][]; var cnt = new int[n];
                for (int t = 0; t < m.TriMaterial.Count; t++)
                    for (int k = 0; k < 3; k++)
                    {
                        int a = weld[m.Corners[t * 3 + k].V], b = weld[m.Corners[t * 3 + (k + 1) % 3].V];
                        if (a == b) continue;
                        Add(acc, cnt, a, w[b]); Add(acc, cnt, b, w[a]);
                    }
                for (int i = 0; i < n; i++)
                    if (cnt[i] > 0) for (int s = 0; s < Slots.Count; s++) w[i][s] = w[i][s] * .5 + acc[i][s] / cnt[i] * .5;
            }
            for (int i = 0; i < n; i++) w[i] = w[weld[i]];
            return w;
        }

        static void Add(double[][] acc, int[] cnt, int i, double[] w)
        {
            if (acc[i] == null) acc[i] = new double[Slots.Count];
            for (int s = 0; s < Slots.Count; s++) acc[i][s] += w[s];
            cnt[i]++;
        }

        public static double Segment(V3 p, V3 a, V3 b)
        {
            V3 ab = b - a;
            double l = ab.Dot(ab);
            double t = l < 1e-12 ? 0 : Math.Max(0, Math.Min(1, (p - a).Dot(ab) / l));
            return (p - (a + ab * t)).Length;
        }

        sealed class Voxels
        {
            readonly double size;
            readonly V3 origin;
            readonly int nx, ny, nz;
            readonly bool[] solid;

            public Voxels(Model m, double h)
            {
                V3 min, max;
                m.Bounds(out min, out max);
                size = h / 90;
                V3 ext = max - min;
                while ((ext.X / size + 4) * (ext.Y / size + 4) * (ext.Z / size + 4) > 4e6
                    || Math.Max(ext.X, Math.Max(ext.Y, ext.Z)) / size > 500) size *= 1.15;
                nx = (int)(ext.X / size) + 4; ny = (int)(ext.Y / size) + 4; nz = (int)(ext.Z / size) + 4;
                origin = min - new V3(size * 1.5, size * 1.5, size * 1.5);
                solid = new bool[nx * ny * nz];
                for (int t = 0; t < m.TriMaterial.Count; t++)
                {
                    V3 a = m.Positions[m.Corners[t * 3].V], b = m.Positions[m.Corners[t * 3 + 1].V], c = m.Positions[m.Corners[t * 3 + 2].V];
                    int steps = 1 + (int)(Math.Max((b - a).Length, Math.Max((c - a).Length, (c - b).Length)) / (size * .5));
                    for (int i = 0; i <= steps; i++)
                        for (int j = 0; j <= steps - i; j++)
                            solid[CellOf(a + (b - a) * ((double)i / steps) + (c - a) * ((double)j / steps))] = true;
                }
                // O que a agua de fora nao alcanca e o interior
                var outside = new bool[solid.Length];
                var q = new Queue<int>();
                q.Enqueue(0); outside[0] = true;
                int[] step = { 1, -1, nx, -nx, nx * ny, -nx * ny };
                while (q.Count > 0)
                {
                    int c = q.Dequeue(), x = c % nx, y = c / nx % ny, z = c / (nx * ny);
                    for (int k = 0; k < 6; k++)
                    {
                        if (k == 0 && x == nx - 1 || k == 1 && x == 0 || k == 2 && y == ny - 1 || k == 3 && y == 0 || k == 4 && z == nz - 1 || k == 5 && z == 0) continue;
                        int d = c + step[k];
                        if (outside[d] || solid[d]) continue;
                        outside[d] = true; q.Enqueue(d);
                    }
                }
                for (int i = 0; i < solid.Length; i++) solid[i] = !outside[i];
            }

            public double Size { get { return size; } }
            public V3 Origin { get { return origin; } }

            /// O corpo visto de frente: [linha * colunas + coluna].
            public bool[] Front(out int rows, out int cols)
            {
                rows = ny; cols = nx;
                var r = new bool[nx * ny];
                for (int i = 0; i < solid.Length; i++) if (solid[i]) r[i % (nx * ny)] = true;
                return r;
            }

            static int Clamp(int v, int n) { return v < 0 ? 0 : v >= n ? n - 1 : v; }

            public int CellOf(V3 p)
            {
                V3 q = (p - origin) * (1 / size);
                return Clamp((int)q.X, nx) + nx * (Clamp((int)q.Y, ny) + ny * Clamp((int)q.Z, nz));
            }

            /// Distancia de cada celula ate o osso, andando so por dentro do corpo.
            public double[] Distance(V3 a, V3 b)
            {
                var cost = new int[solid.Length];
                for (int i = 0; i < cost.Length; i++) cost[i] = int.MaxValue;
                var buckets = new List<int>[18];
                for (int i = 0; i < 18; i++) buckets[i] = new List<int>();
                int steps = 1 + (int)((b - a).Length / (size * .5)), seeds = 0;
                for (int i = 0; i <= steps; i++)
                {
                    int c = CellOf(V3.Lerp(a, b, (double)i / steps));
                    if (!solid[c] || cost[c] == 0) continue;
                    cost[c] = 0; buckets[0].Add(c); seeds++;
                }
                if (seeds == 0)
                {
                    // Osso fora da malha: comeca pela celula cheia mais proxima
                    int bestCell = -1; double best = 1e30;
                    for (int c = 0; c < solid.Length; c++)
                    {
                        if (!solid[c]) continue;
                        V3 p = origin + new V3(c % nx + .5, c / nx % ny + .5, c / (nx * ny) + .5) * size;
                        double d = Segment(p, a, b);
                        if (d < best) { best = d; bestCell = c; }
                    }
                    cost[bestCell] = 0; buckets[0].Add(bestCell);
                }
                int pending = buckets[0].Count;
                for (int now = 0; pending > 0; now++)
                {
                    List<int> bucket = buckets[now % 18];
                    for (int i = 0; i < bucket.Count; i++)
                    {
                        int c = bucket[i];
                        pending--;
                        if (cost[c] != now) continue;
                        int x = c % nx, y = c / nx % ny, z = c / (nx * ny);
                        for (int dz = -1; dz <= 1; dz++)
                            for (int dy = -1; dy <= 1; dy++)
                                for (int dx = -1; dx <= 1; dx++)
                                {
                                    int k = Math.Abs(dx) + Math.Abs(dy) + Math.Abs(dz);
                                    int X = x + dx, Y = y + dy, Z = z + dz;
                                    if (k == 0 || X < 0 || Y < 0 || Z < 0 || X >= nx || Y >= ny || Z >= nz) continue;
                                    int d = X + nx * (Y + ny * Z), nc = now + (k == 1 ? 10 : k == 2 ? 14 : 17);
                                    if (!solid[d] || cost[d] <= nc) continue;
                                    cost[d] = nc; buckets[nc % 18].Add(d); pending++;
                                }
                    }
                    bucket.Clear();
                }
                var r = new double[cost.Length];
                for (int i = 0; i < r.Length; i++) r[i] = cost[i] == int.MaxValue ? 1e30 : cost[i] * size / 10;
                return r;
            }
        }
    }
}
