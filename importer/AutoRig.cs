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
