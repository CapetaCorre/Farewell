using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace FarewellImporter
{
    internal static class ObjReader
    {
        static readonly char[] Blank = { ' ', '\t' };

        public static Model Load(string path)
        {
            var m = new Model();
            var uvs = new List<double[]>();
            var normals = new List<V3>();
            var byName = new Dictionary<string, int>();
            int mat = -1;
            if (new FileInfo(path).Length > 512L * 1024 * 1024) throw new ImportException("Arquivo grande demais (limite de 512 MB).");
            using (var sr = new StreamReader(path))
            {
                string line, more;
                while ((line = sr.ReadLine()) != null)
                {
                    while (line.EndsWith("\\") && (more = sr.ReadLine()) != null) line = line.Substring(0, line.Length - 1) + " " + more;
                    line = line.Trim();
                    if (line.Length < 2 || line[0] == '#') continue;
                    string[] p = line.Split(Blank, StringSplitOptions.RemoveEmptyEntries);
                    switch (p[0])
                    {
                        case "v": m.Positions.Add(new V3(Files.Num(p[1]), Files.Num(p[2]), Files.Num(p[3]))); break;
                        case "vt": uvs.Add(new[] { Files.Num(p[1]), p.Length > 2 ? Files.Num(p[2]) : 0 }); break;
                        case "vn": normals.Add(new V3(Files.Num(p[1]), Files.Num(p[2]), Files.Num(p[3])).Normalized); break;
                        case "mtllib": ReadMtl(m, path, line.Substring(6).Trim(), byName); break;
                        case "usemtl": mat = Material(m, byName, line.Substring(6).Trim()); break;
                        case "f":
                            if (mat < 0) mat = Material(m, byName, "Material");
                            var cs = new Corner[p.Length - 1];
                            for (int i = 1; i < p.Length; i++)
                            {
                                string[] t = p[i].Split('/');
                                var c = new Corner { V = Index(t[0], m.Positions.Count) };
                                if (t.Length > 1 && t[1].Length > 0) { double[] uv = uvs[Index(t[1], uvs.Count)]; c.U = uv[0]; c.T = uv[1]; }
                                if (t.Length > 2 && t[2].Length > 0) c.N = normals[Index(t[2], normals.Count)];
                                cs[i - 1] = c;
                            }
                            Polygon.Add(m, mat, cs);
                            break;
                    }
                }
            }
            return m;
        }

        static int Index(string s, int count)
        {
            int i = int.Parse(s);
            return i < 0 ? count + i : i - 1;
        }

        static int Material(Model m, Dictionary<string, int> byName, string name)
        {
            int i;
            if (byName.TryGetValue(name, out i)) return i;
            byName[name] = m.Materials.Count;
            m.Materials.Add(new ModelMaterial { Name = name.Length > 0 ? name : "Material" });
            return m.Materials.Count - 1;
        }

        static void ReadMtl(Model m, string path, string file, Dictionary<string, int> byName)
        {
            string found = Files.FindTexture(path, file);
            if (found == null) { m.Warn("Falta o arquivo de materiais '" + file + "'. O modelo vai sair sem texturas."); return; }
            ModelMaterial cur = null;
            foreach (string raw in File.ReadAllLines(found))
            {
                string line = raw.Trim();
                int sp = line.IndexOfAny(Blank);
                if (sp < 0) continue;
                string key = line.Substring(0, sp).ToLowerInvariant(), val = line.Substring(sp).Trim();
                if (key == "newmtl") { cur = m.Materials[Material(m, byName, val)]; continue; }
                if (cur == null) continue;
                if (key == "kd")
                {
                    string[] c = val.Split(Blank, StringSplitOptions.RemoveEmptyEntries);
                    if (c.Length >= 3) { cur.R = Files.Num(c[0]); cur.G = Files.Num(c[1]); cur.B = Files.Num(c[2]); }
                }
                else if (key == "map_kd" || key == "map_ke" || key == "norm")
                {
                    // As opcoes (-s 1 1 1) vem antes do nome; tenta o texto inteiro e depois a ultima palavra
                    string tex = Files.FindTexture(path, val) ?? Files.FindTexture(path, val.Substring(val.LastIndexOfAny(Blank) + 1));
                    TextureRef t = tex == null ? null : new TextureRef { Path = tex };
                    if (key == "norm") cur.Normal = t;
                    else if (key == "map_ke") { cur.Emission = t; cur.EmR = cur.EmG = cur.EmB = 1; }
                    else { cur.Color = t; if (tex == null) cur.MissingTexture = val; else cur.R = cur.G = cur.B = 1; }
                }
            }
        }
    }

    internal static class Polygon
    {
        /// Triangula um poligono. Os concavos usam corte de orelhas; os simples, leque.
        public static void Add(Model m, int mat, Corner[] c)
        {
            int n = c.Length;
            if (n < 3) return;
            if (n == 3) { m.AddTriangle(mat, c[0], c[1], c[2]); return; }
            if (n > 256) { for (int i = 1; i + 1 < n; i++) m.AddTriangle(mat, c[0], c[i], c[i + 1]); return; }
            var pts = new V3[n];
            V3 normal = new V3();
            for (int i = 0; i < n; i++) pts[i] = m.Positions[c[i].V];
            for (int i = 1; i + 1 < n; i++) normal += (pts[i] - pts[0]).Cross(pts[i + 1] - pts[0]);
            var left = new List<int>();
            for (int i = 0; i < n; i++) left.Add(i);
            while (left.Count > 3)
            {
                int ear = -1;
                for (int i = 0; i < left.Count && ear < 0; i++)
                {
                    int a = left[(i + left.Count - 1) % left.Count], b = left[i], d = left[(i + 1) % left.Count];
                    if ((pts[b] - pts[a]).Cross(pts[d] - pts[b]).Dot(normal) <= 0) continue;
                    bool inside = false;
                    foreach (int k in left)
                        if (k != a && k != b && k != d && Inside(pts[k], pts[a], pts[b], pts[d], normal)) { inside = true; break; }
                    if (!inside) ear = i;
                }
                if (ear < 0) ear = 1;
                m.AddTriangle(mat, c[left[(ear + left.Count - 1) % left.Count]], c[left[ear]], c[left[(ear + 1) % left.Count]]);
                left.RemoveAt(ear);
            }
            m.AddTriangle(mat, c[left[0]], c[left[1]], c[left[2]]);
        }

        static bool Inside(V3 p, V3 a, V3 b, V3 c, V3 n)
        {
            return (b - a).Cross(p - a).Dot(n) >= 0 && (c - b).Cross(p - b).Dot(n) >= 0 && (a - c).Cross(p - c).Dot(n) >= 0;
        }
    }

    /// STL: Z para cima, frente em -Y (padrao do Blender). Nao tem cor nem ossos.
    internal static class StlReader
    {
        public static Model Load(string path)
        {
            byte[] b = Files.Read(path);
            var m = new Model();
            m.Materials.Add(new ModelMaterial { Name = "STL", R = .75, G = .75, B = .75 });
            m.Warn("O formato .stl não guarda cor nem textura. A skin vai sair cinza.");
            var weld = new Dictionary<V3, int>();
            if (b.Length >= 84 && 84L + 50L * BitConverter.ToUInt32(b, 80) == b.Length)
            {
                int n = (int)BitConverter.ToUInt32(b, 80);
                for (int i = 0; i < n; i++)
                {
                    var c = new Corner[3];
                    for (int k = 0; k < 3; k++)
                    {
                        int p = 84 + i * 50 + 12 + k * 12;
                        c[k].V = Weld(m, weld, BitConverter.ToSingle(b, p), BitConverter.ToSingle(b, p + 4), BitConverter.ToSingle(b, p + 8));
                    }
                    m.AddTriangle(0, c[0], c[1], c[2]);
                }
                return m;
            }
            var tri = new List<Corner>();
            foreach (string raw in Encoding.ASCII.GetString(b).Split('\n'))
            {
                string[] p = raw.Trim().Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                if (p.Length != 4 || p[0] != "vertex") continue;
                tri.Add(new Corner { V = Weld(m, weld, Files.Num(p[1]), Files.Num(p[2]), Files.Num(p[3])) });
                if (tri.Count == 3) { m.AddTriangle(0, tri[0], tri[1], tri[2]); tri.Clear(); }
            }
            return m;
        }

        static int Weld(Model m, Dictionary<V3, int> weld, double x, double y, double z)
        {
            var p = new V3(x, z, -y);
            int i;
            if (weld.TryGetValue(p, out i)) return i;
            weld[p] = m.Positions.Count;
            m.Positions.Add(p);
            return m.Positions.Count - 1;
        }
    }

    /// PMX 2.0 e 2.1 (MikuMikuDance). Mao esquerda, frente em -Z: basta inverter Z.
    internal static class PmxReader
    {
        public static Model Load(string path)
        {
            var m = new Model();
            using (var r = new BinaryReader(new MemoryStream(Files.Read(path))))
            {
                if (Encoding.ASCII.GetString(r.ReadBytes(4)) != "PMX ") throw new InvalidDataException();
                r.ReadSingle();
                byte[] g = r.ReadBytes(r.ReadByte());
                Encoding enc = g[0] == 0 ? Encoding.Unicode : Encoding.UTF8;
                int extraUv = g[1], vs = g[2], ts = g[3], bs = g[5];
                for (int i = 0; i < 4; i++) Text(r, enc);

                int nv = r.ReadInt32();
                var normals = new List<V3>();
                var uv = new List<double[]>();
                for (int i = 0; i < nv; i++)
                {
                    m.Positions.Add(Vec(r));
                    normals.Add(Vec(r));
                    uv.Add(new double[] { r.ReadSingle(), 1 - r.ReadSingle() });
                    r.ReadBytes(16 * extraUv);
                    var w = new List<Influence>();
                    byte kind = r.ReadByte();
                    if (kind == 0) w.Add(new Influence(Idx(r, bs), 1));
                    else if (kind == 1 || kind == 3)
                    {
                        int a = Idx(r, bs), b = Idx(r, bs);
                        double wa = r.ReadSingle();
                        w.Add(new Influence(a, wa)); w.Add(new Influence(b, 1 - wa));
                        if (kind == 3) r.ReadBytes(36);
                    }
                    else if (kind == 2 || kind == 4)
                    {
                        var ids = new int[4];
                        for (int k = 0; k < 4; k++) ids[k] = Idx(r, bs);
                        for (int k = 0; k < 4; k++) w.Add(new Influence(ids[k], r.ReadSingle()));
                    }
                    else throw new InvalidDataException();
                    r.ReadSingle();
                    w.RemoveAll(x => x.Bone < 0 || !(x.Weight > 1e-6));
                    m.Weights.Add(w.ToArray());
                }

                int nf = r.ReadInt32() / 3;
                if (nf < 0 || (long)nf * 3 * vs > r.BaseStream.Length) throw new InvalidDataException();
                var faces = new int[nf * 3];
                for (int i = 0; i < faces.Length; i++) faces[i] = vs == 1 ? r.ReadByte() : vs == 2 ? r.ReadUInt16() : r.ReadInt32();

                var tex = new string[Count(r)];
                for (int i = 0; i < tex.Length; i++) tex[i] = Text(r, enc);

                int nm = Count(r), face = 0;
                for (int i = 0; i < nm; i++)
                {
                    string name = Text(r, enc); Text(r, enc);
                    var mat = new ModelMaterial { Name = name, R = r.ReadSingle(), G = r.ReadSingle(), B = r.ReadSingle() };
                    double alpha = r.ReadSingle();
                    r.ReadBytes(16 + 12);
                    mat.DoubleSided = (r.ReadByte() & 1) != 0;
                    r.ReadBytes(16 + 4);
                    int t = Idx(r, ts); Idx(r, ts); r.ReadByte();
                    if (r.ReadByte() == 0) Idx(r, ts); else r.ReadByte();
                    Text(r, enc);
                    int count = r.ReadInt32() / 3;
                    if (t >= 0 && t < tex.Length)
                    {
                        string file = Files.FindTexture(path, tex[t]);
                        if (file == null) mat.MissingTexture = tex[t]; else { mat.Color = new TextureRef { Path = file }; mat.R = mat.G = mat.B = 1; }
                    }
                    m.Materials.Add(mat);
                    for (int f = 0; f < count; f++, face++)
                    {
                        if (alpha < .01) continue;   // partes que o modelo deixa escondidas
                        var c = new Corner[3];
                        for (int k = 0; k < 3; k++)
                        {
                            int v = faces[face * 3 + k];
                            c[k] = new Corner { V = v, N = normals[v], U = uv[v][0], T = uv[v][1] };
                        }
                        m.AddTriangle(i, c[0], c[1], c[2]);
                    }
                }

                int nb = Count(r);
                for (int i = 0; i < nb; i++)
                {
                    var b = new Bone { Name = Text(r, enc) };
                    Text(r, enc);
                    b.Head = Vec(r);
                    b.Parent = Idx(r, bs);
                    r.ReadInt32();
                    int flags = r.ReadUInt16();
                    if ((flags & 1) != 0) Idx(r, bs); else r.ReadBytes(12);
                    if ((flags & 0x300) != 0) { Idx(r, bs); r.ReadSingle(); }
                    if ((flags & 0x400) != 0) r.ReadBytes(12);
                    if ((flags & 0x800) != 0) r.ReadBytes(24);
                    if ((flags & 0x2000) != 0) r.ReadInt32();
                    if ((flags & 0x20) != 0)
                    {
                        Idx(r, bs); r.ReadBytes(8);
                        int links = Count(r);
                        for (int k = 0; k < links; k++) { Idx(r, bs); if (r.ReadByte() != 0) r.ReadBytes(24); }
                    }
                    m.Bones.Add(b);
                }
                foreach (Bone b in m.Bones) if (b.Parent >= nb) b.Parent = -1;
                foreach (Influence[] w in m.Weights) foreach (Influence x in w) m.Bones[x.Bone].Used = true;
            }
            return m;
        }

        static int Count(BinaryReader r)
        {
            int n = r.ReadInt32();
            if (n < 0 || n > r.BaseStream.Length) throw new InvalidDataException();
            return n;
        }

        static V3 Vec(BinaryReader r) { double x = r.ReadSingle(), y = r.ReadSingle(), z = r.ReadSingle(); return new V3(x, y, -z); }
        static int Idx(BinaryReader r, int size) { return size == 1 ? r.ReadSByte() : size == 2 ? r.ReadInt16() : r.ReadInt32(); }
        static string Text(BinaryReader r, Encoding e)
        {
            int n = Count(r);
            byte[] b = r.ReadBytes(n);
            if (b.Length != n) throw new EndOfStreamException();
            return e.GetString(b);
        }
    }
}
