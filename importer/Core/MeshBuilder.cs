using System;
using System.Collections.Generic;

namespace FarewellImporter
{
    /// Pedaco de malha pronto para a Unity: eixos dela, ate 64.998 vertices e um so material.
    internal sealed class Part
    {
        public int Material;
        public readonly List<Vertex> Vertices = new List<Vertex>();
        public bool Tangents;
        public int[] Triangles;
    }

    internal struct Vertex : IEquatable<Vertex>
    {
        public float Px, Py, Pz, Nx, Ny, Nz, U, V, W0, W1, W2, W3, Tx, Ty, Tz, Tw;
        public byte B0, B1, B2, B3;

        public bool Equals(Vertex o)
        {
            return Px == o.Px && Py == o.Py && Pz == o.Pz && Nx == o.Nx && Ny == o.Ny && Nz == o.Nz && U == o.U && V == o.V
                && W0 == o.W0 && W1 == o.W1 && W2 == o.W2 && W3 == o.W3 && Tx == o.Tx && Ty == o.Ty && Tz == o.Tz && Tw == o.Tw
                && B0 == o.B0 && B1 == o.B1 && B2 == o.B2 && B3 == o.B3;
        }
        public override bool Equals(object o) { return o is Vertex v && Equals(v); }
        public override int GetHashCode() { return HashCode.Combine(Px, Py, Pz, HashCode.Combine(Nx, Ny, Nz), U, V, HashCode.Combine(Tx, Ty, Tz, Tw), HashCode.Combine(W0, W1, B0, B1)); }
    }

    internal static class MeshBuilder
    {
        const int MaxVertices = 64998;

        public static List<Part> Build(Model m, double[][] weights, bool[] skip, int maxTriangles)
        {
            int count = m.Materials.Count, total = 0;
            var corners = new List<int>[count];
            for (int t = 0; t < m.TriMaterial.Count; t++)
            {
                int mat = m.TriMaterial[t];
                if (skip != null && skip[mat]) continue;
                if (corners[mat] == null) corners[mat] = new List<int>();
                corners[mat].Add(t); total++;
            }
            var packed = new Vertex[m.Positions.Count];
            var order = new int[Slots.Count];
            for (int i = 0; weights != null && i < packed.Length; i++) Pack(weights[i], order, ref packed[i]);

            var parts = new List<Part>();
            for (int mat = 0; mat < count; mat++)
            {
                if (corners[mat] == null) continue;
                var list = new List<Vertex>(); var ids = new Dictionary<Vertex, int>();
                var index = new List<uint>();
                foreach (int t in corners[mat])
                    for (int k = 0; k < 3; k++) index.Add(Id(Make(m, packed, t * 3 + (3 - k) % 3), list, ids));   // eixo espelhado, face ao contrario

                uint[] ix = index.ToArray();
                if (maxTriangles > 0 && total > maxTriangles) ix = Simplify(list, ix, (long)Math.Max(12, (double)ix.Length * maxTriangles / total));
                if (m.Materials[mat].DoubleSided) ix = BackFaces(list, ix);
                Split(parts, list, ix, mat, m.Materials[mat].Normal != null);
            }
            return parts;
        }

        static uint Id(Vertex v, List<Vertex> list, Dictionary<Vertex, int> ids)
        {
            if (!ids.TryGetValue(v, out int i)) { ids[v] = i = list.Count; list.Add(v); }
            return (uint)i;
        }

        static float R(double v, double q) { return (float)(Math.Round(v * q) / q + 0.0); }

        static Vertex Make(Model m, Vertex[] packed, int corner)
        {
            Corner c = m.Corners[corner];
            V3 p = m.Positions[c.V], n = c.N;
            Vertex v = packed[c.V];
            // x negado: de mao direita para a mao esquerda da Unity
            v.Px = R(-p.X, 1e6); v.Py = R(p.Y, 1e6); v.Pz = R(p.Z, 1e6);
            v.Nx = R(-n.X, 1e4); v.Ny = R(n.Y, 1e4); v.Nz = R(n.Z, 1e4);
            v.U = R(c.U, 1e6); v.V = R(c.T, 1e6);
            return v;
        }

        /// Quatro maiores pesos, somando exatamente 1.
        static void Pack(double[] w, int[] order, ref Vertex v)
        {
            for (int i = 0; i < order.Length; i++) order[i] = i;
            Array.Sort(order, (a, b) => w[a] != w[b] ? w[b].CompareTo(w[a]) : a.CompareTo(b));
            double sum = w[order[0]] + w[order[1]] + w[order[2]] + w[order[3]];
            float a1 = R(w[order[1]] / sum, 1e4), a2 = R(w[order[2]] / sum, 1e4), a3 = R(w[order[3]] / sum, 1e4);
            v.B0 = (byte)order[0]; v.W0 = 1 - a1 - a2 - a3;
            if (a1 > 0) { v.B1 = (byte)order[1]; v.W1 = a1; }
            if (a2 > 0) { v.B2 = (byte)order[2]; v.W2 = a2; }
            if (a3 > 0) { v.B3 = (byte)order[3]; v.W3 = a3; }
        }

        static float[] Floats(List<Vertex> l, int size, Action<Vertex, float[], int> set)
        {
            var r = new float[l.Count * size];
            for (int i = 0; i < l.Count; i++) set(l[i], r, i * size);
            return r;
        }

        static uint[] Simplify(List<Vertex> list, uint[] ix, long target)
        {
            float[] pos = Floats(list, 3, (v, r, i) => { r[i] = v.Px; r[i + 1] = v.Py; r[i + 2] = v.Pz; });
            float[] attr = Floats(list, 5, (v, r, i) => { r[i] = v.Nx; r[i + 1] = v.Ny; r[i + 2] = v.Nz; r[i + 3] = v.U; r[i + 4] = v.V; });
            var result = new uint[ix.Length];
            long n = Native.fw_simplify(result, ix, ix.Length, pos, list.Count, attr, new[] { .4f, .4f, .4f, 1f, 1f }, 5, target / 3 * 3, .05f);
            if (n < 0) throw new OutOfMemoryException();
            if (n < 3) return ix;
            Array.Resize(ref result, (int)n);
            return result;
        }

        /// Os shaders do jogo escondem o verso. Saia, capa e cabelo ganham o verso de verdade; corpo fechado nao precisa.
        static uint[] BackFaces(List<Vertex> list, uint[] ix)
        {
            var weld = new Dictionary<(float, float, float), int>();
            var at = new int[list.Count];
            for (int i = 0; i < at.Length; i++)
            {
                var key = (list[i].Px, list[i].Py, list[i].Pz);
                if (!weld.TryGetValue(key, out at[i])) weld[key] = at[i] = weld.Count;
            }
            var parent = new int[weld.Count];
            for (int i = 0; i < parent.Length; i++) parent[i] = i;
            int Root(int i) { while (parent[i] != i) i = parent[i] = parent[parent[i]]; return i; }
            var edges = new Dictionary<(int, int), int>();
            for (int t = 0; t < ix.Length; t += 3)
                for (int k = 0; k < 3; k++)
                {
                    int a = at[ix[t + k]], b = at[ix[t + (k + 1) % 3]];
                    parent[Root(a)] = Root(b);
                    var e = a < b ? (a, b) : (b, a);
                    edges[e] = edges.TryGetValue(e, out int n) ? n + 1 : 1;
                }
            var open = new int[parent.Length]; var all = new int[parent.Length];
            foreach (var e in edges) { int r = Root(e.Key.Item1); all[r]++; if (e.Value == 1) open[r]++; }

            var res = new List<uint>(ix);
            var back = new Dictionary<uint, uint>();
            for (int t = 0; t < ix.Length; t += 3)
            {
                int r = Root(at[ix[t]]);
                if (open[r] * 100 <= all[r]) continue;
                for (int k = 2; k >= 0; k--)
                {
                    uint i = ix[t + k];
                    if (!back.TryGetValue(i, out uint j))
                    {
                        Vertex v = list[(int)i];
                        v.Nx = -v.Nx; v.Ny = -v.Ny; v.Nz = -v.Nz;
                        back[i] = j = (uint)list.Count; list.Add(v);
                    }
                    res.Add(j);
                }
            }
            return res.ToArray();
        }

        static void Split(List<Part> parts, List<Vertex> list, uint[] ix, int mat, bool tangents)
        {
            float[] tan = null;
            if (tangents)
            {
                int n = ix.Length;
                float[] p = new float[n * 3], q = new float[n * 3], uv = new float[n * 2];
                for (int i = 0; i < n; i++)
                {
                    Vertex v = list[(int)ix[i]];
                    p[i * 3] = v.Px; p[i * 3 + 1] = v.Py; p[i * 3 + 2] = v.Pz; q[i * 3] = v.Nx; q[i * 3 + 1] = v.Ny; q[i * 3 + 2] = v.Nz;
                    uv[i * 2] = v.U; uv[i * 2 + 1] = v.V;
                }
                tan = new float[n * 4];
                if (Native.fw_tangents(p, q, uv, n / 3, tan) == 0) throw new OutOfMemoryException();
            }

            Part part = null; Dictionary<Vertex, int> ids = null; List<uint> index = null;
            void Close() { if (part != null) { Finish(part, index); parts.Add(part); } }
            for (int t = 0; t < ix.Length; t += 3)
            {
                if (part == null || part.Vertices.Count + 3 > MaxVertices)
                {
                    Close();
                    part = new Part { Material = mat, Tangents = tangents }; ids = new Dictionary<Vertex, int>(); index = new List<uint>();
                }
                for (int k = 0; k < 3; k++)
                {
                    Vertex v = list[(int)ix[t + k]];
                    if (tangents)
                    {
                        int o = (t + k) * 4;
                        v.Tx = R(tan[o], 1e4); v.Ty = R(tan[o + 1], 1e4); v.Tz = R(tan[o + 2], 1e4);
                        v.Tw = tan[o + 3];
                    }
                    index.Add(Id(v, part.Vertices, ids));
                }
            }
            Close();
        }

        static void Finish(Part p, List<uint> index)
        {
            uint[] ix = index.ToArray(); var remap = new uint[p.Vertices.Count];
            int n = Native.fw_optimize(ix, ix.Length, remap, remap.Length);
            if (n < 0) throw new OutOfMemoryException();
            var old = p.Vertices.ToArray();
            var sorted = new Vertex[n];
            for (int i = 0; i < old.Length; i++) if (remap[i] != uint.MaxValue) sorted[remap[i]] = old[i];
            p.Vertices.Clear(); p.Vertices.AddRange(sorted);
            p.Triangles = new int[ix.Length];
            for (int i = 0; i < ix.Length; i++) p.Triangles[i] = (int)remap[ix[i]];
        }
    }
}
