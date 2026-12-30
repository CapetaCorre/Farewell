using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;

namespace FarewellImporter
{
    internal sealed class FbxNode
    {
        public string Name;
        public readonly List<object> Props = new List<object>();
        public readonly List<FbxNode> Children = new List<FbxNode>();

        public FbxNode this[string name]
        {
            get { foreach (FbxNode c in Children) if (c.Name == name) return c; return null; }
        }
        public IEnumerable<FbxNode> All(string name) { foreach (FbxNode c in Children) if (c.Name == name) yield return c; }
        public string Text(int i) { return i < Props.Count ? Props[i] as string ?? "" : ""; }
        public long Long(int i) { return Convert.ToInt64(Props[i], CultureInfo.InvariantCulture); }

        /// Valores numericos: um array binario, um array ASCII (no filho "a") ou as propriedades soltas.
        public double[] Numbers()
        {
            if (Props.Count == 1)
            {
                var d = Props[0] as double[]; if (d != null) return d;
            }
            FbxNode a = this["a"];
            if (a != null) return a.Numbers();
            var r = new double[Props.Count];
            for (int i = 0; i < r.Length; i++) r[i] = Convert.ToDouble(Props[i], CultureInfo.InvariantCulture);
            return r;
        }
    }

    internal static class FbxParser
    {
        const int MaxArray = 60000000;

        public static FbxNode Parse(byte[] b, out int version)
        {
            const string magic = "Kaydara FBX Binary  ";
            if (b.Length > 27 && Encoding.ASCII.GetString(b, 0, magic.Length) == magic)
            {
                version = BitConverter.ToInt32(b, 23);
                Check(version);
                var root = new FbxNode { Name = "" };
                int p = 27;
                while (p < b.Length)
                {
                    FbxNode n = Binary(b, ref p, version >= 7500, 0);
                    if (n == null) break;
                    root.Children.Add(n);
                }
                return root;
            }
            FbxNode ascii = new Ascii(Encoding.UTF8.GetString(b)).Run();
            FbxNode v = ascii["FBXHeaderExtension"] != null ? ascii["FBXHeaderExtension"]["FBXVersion"] : null;
            if (v == null) throw new InvalidDataException();
            version = (int)v.Long(0);
            Check(version);
            return ascii;
        }

        static void Check(int version)
        {
            if (version < 7000) throw new ImportException("Este .fbx é de uma versão antiga (" + version + "). Exporte de novo em FBX 2011 ou mais novo, ou em .glb.");
        }

        static FbxNode Binary(byte[] b, ref int p, bool wide, int depth)
        {
            if (depth > 64) throw new InvalidDataException();
            long end, count;
            if (wide) { end = BitConverter.ToInt64(b, p); count = BitConverter.ToInt64(b, p + 8); p += 24; }
            else { end = BitConverter.ToUInt32(b, p); count = BitConverter.ToUInt32(b, p + 4); p += 12; }
            int nameLen = b[p++];
            if (end == 0) return null;
            if (end > b.Length || end < p) throw new InvalidDataException();
            var n = new FbxNode { Name = Encoding.ASCII.GetString(b, p, nameLen) };
            p += nameLen;
            for (long i = 0; i < count; i++) n.Props.Add(Property(b, ref p));
            while (p < end)
            {
                FbxNode c = Binary(b, ref p, wide, depth + 1);
                if (c == null) break;
                n.Children.Add(c);
            }
            p = (int)end;
            return n;
        }

        static object Property(byte[] b, ref int p)
        {
            char t = (char)b[p++];
            object r;
            switch (t)
            {
                case 'Y': r = (long)BitConverter.ToInt16(b, p); p += 2; return r;
                case 'C': case 'B': r = (long)b[p]; p++; return r;
                case 'I': r = (long)BitConverter.ToInt32(b, p); p += 4; return r;
                case 'F': r = (double)BitConverter.ToSingle(b, p); p += 4; return r;
                case 'D': r = BitConverter.ToDouble(b, p); p += 8; return r;
                case 'L': r = BitConverter.ToInt64(b, p); p += 8; return r;
                case 'S': case 'R':
                    int len = BitConverter.ToInt32(b, p); p += 4;
                    if (len < 0 || len > b.Length - p) throw new InvalidDataException();
                    if (t == 'S') r = Encoding.UTF8.GetString(b, p, len);
                    else { var raw = new byte[len]; Buffer.BlockCopy(b, p, raw, 0, len); r = raw; }
                    p += len;
                    return r;
                case 'f': case 'd': case 'l': case 'i': case 'b':
                    int count = BitConverter.ToInt32(b, p), enc = BitConverter.ToInt32(b, p + 4), size = BitConverter.ToInt32(b, p + 8);
                    p += 12;
                    int each = t == 'd' || t == 'l' ? 8 : t == 'b' ? 1 : 4;
                    if (count < 0 || count > MaxArray || size < 0 || size > b.Length - p) throw new InvalidDataException();
                    byte[] data = new byte[count * each];
                    if (enc == 0) Buffer.BlockCopy(b, p, data, 0, data.Length);
                    else
                        using (var z = new DeflateStream(new MemoryStream(b, p + 2, size - 2), CompressionMode.Decompress))
                        {
                            int at = 0, got;
                            try { while (at < data.Length && (got = z.Read(data, at, data.Length - at)) > 0) at += got; }
                            catch (IOException) { throw new InvalidDataException(); }
                            if (at < data.Length) throw new EndOfStreamException();
                        }
                    p += size;
                    var d = new double[count];
                    for (int i = 0; i < count; i++)
                        d[i] = t == 'd' ? BitConverter.ToDouble(data, i * 8) : t == 'f' ? BitConverter.ToSingle(data, i * 4)
                             : t == 'l' ? BitConverter.ToInt64(data, i * 8) : t == 'i' ? BitConverter.ToInt32(data, i * 4) : data[i];
                    return d;
            }
            throw new InvalidDataException();
        }

        sealed class Ascii
        {
            readonly string s;
            int p;
            public Ascii(string text) { s = text; }

            public FbxNode Run()
            {
                var root = new FbxNode { Name = "" };
                Body(root, 0);
                return root;
            }

            void Skip(bool lines)
            {
                while (p < s.Length)
                {
                    char c = s[p];
                    if (c == ';') while (p < s.Length && s[p] != '\n') p++;
                    else if (c == ' ' || c == '\t' || c == '\r' || c == '\uFEFF' || (lines && c == '\n')) p++;
                    else break;
                }
            }

            void Body(FbxNode parent, int depth)
            {
                if (depth > 64) throw new InvalidDataException();
                while (true)
                {
                    Skip(true);
                    if (p >= s.Length) return;
                    if (s[p] == '}') { p++; return; }
                    int start = p;
                    while (p < s.Length && s[p] != ':' && s[p] != '\n') p++;
                    if (p >= s.Length || s[p] != ':') throw new InvalidDataException();
                    var n = new FbxNode { Name = s.Substring(start, p - start).Trim() };
                    p++;
                    parent.Children.Add(n);
                    Values(n, depth);
                }
            }

            void Values(FbxNode n, int depth)
            {
                List<double> numbers = n.Name == "a" ? new List<double>() : null;
                bool more = false;
                while (true)
                {
                    Skip(more);
                    more = false;
                    if (p >= s.Length || s[p] == '\n' || s[p] == '}') break;
                    if (s[p] == ',') { p++; more = true; continue; }
                    if (s[p] == '{') { p++; Body(n, depth + 1); break; }
                    if (s[p] == '"')
                    {
                        int e = s.IndexOf('"', p + 1);
                        if (e < 0) throw new InvalidDataException();
                        n.Props.Add(s.Substring(p + 1, e - p - 1));
                        p = e + 1;
                        continue;
                    }
                    int q = p;
                    while (p < s.Length && ",{}\n\r \t".IndexOf(s[p]) < 0) p++;
                    string tok = s.Substring(q, p - q);
                    if (tok.StartsWith("*")) continue;       // tamanho do array
                    double d; long l;
                    if (numbers != null) numbers.Add(Files.Num(tok));
                    else if (long.TryParse(tok, NumberStyles.Integer, CultureInfo.InvariantCulture, out l)) n.Props.Add(l);
                    else if (double.TryParse(tok, NumberStyles.Float, CultureInfo.InvariantCulture, out d)) n.Props.Add(d);
                    else n.Props.Add(tok);
                }
                if (numbers != null) { n.Props.Clear(); n.Props.Add(numbers.ToArray()); }
            }
        }
    }

    internal sealed class FbxReader
    {
        sealed class Link { public long Id; public string Prop; }

        readonly string path;
        readonly Model model = new Model();
        readonly Dictionary<long, FbxNode> objects = new Dictionary<long, FbxNode>();
        readonly Dictionary<long, List<Link>> children = new Dictionary<long, List<Link>>();
        readonly Dictionary<long, long> modelParent = new Dictionary<long, long>();
        readonly Dictionary<long, Mat> globals = new Dictionary<long, Mat>();
        readonly Dictionary<long, int> bones = new Dictionary<long, int>();
        readonly Dictionary<long, int> materials = new Dictionary<long, int>();

        FbxReader(string path) { this.path = path; }
        public static Model Load(string path) { return new FbxReader(path).Run(); }

        Model Run()
        {
            int version;
            FbxNode root = FbxParser.Parse(Files.Read(path), out version);
            FbxNode objs = root["Objects"], cons = root["Connections"];
            if (objs == null || cons == null) throw new InvalidDataException();
            foreach (FbxNode o in objs.Children)
                if (o.Props.Count > 0 && o.Props[0] is long) objects[o.Long(0)] = o;
            foreach (FbxNode c in cons.Children)
            {
                if (c.Name != "C" || c.Props.Count < 3) continue;
                long child = c.Long(1), parent = c.Long(2);
                List<Link> l;
                if (!children.TryGetValue(parent, out l)) children[parent] = l = new List<Link>();
                l.Add(new Link { Id = child, Prop = c.Text(3) });
                if (Kind(child) == "Model" && (parent == 0 || Kind(parent) == "Model")) modelParent[child] = parent;
            }

            foreach (KeyValuePair<long, FbxNode> o in objects)
                if (o.Value.Name == "Model" && (o.Value.Text(2) == "LimbNode" || o.Value.Text(2) == "Limb")) AddBone(o.Key, 0);
            // Alguns programas usam nos comuns como osso: vale o que os clusters apontam
            foreach (KeyValuePair<long, FbxNode> o in objects)
                if (o.Value.Name == "Deformer" && o.Value.Text(2) == "Cluster")
                    foreach (Link l in Kids(o.Key)) if (Kind(l.Id) == "Model") AddBone(l.Id, 0);

            foreach (KeyValuePair<long, FbxNode> o in objects)
            {
                if (o.Value.Name != "Model") continue;
                foreach (Link l in Kids(o.Key))
                    if (Kind(l.Id) == "Geometry" && objects[l.Id]["Vertices"] != null && objects[l.Id]["PolygonVertexIndex"] != null) LoadMesh(o.Key, l.Id);
            }
            model.Transform(Axes(root["GlobalSettings"]));
            return model;
        }

        string Kind(long id) { FbxNode n; return objects.TryGetValue(id, out n) ? n.Name : ""; }
        List<Link> Kids(long id) { List<Link> l; return children.TryGetValue(id, out l) ? l : new List<Link>(); }

        static string CleanName(string s)
        {
            int z = s.IndexOf('\0');
            if (z >= 0) return s.Substring(0, z);
            int c = s.IndexOf("::", StringComparison.Ordinal);
            return c >= 0 ? s.Substring(c + 2) : s;
        }

        static FbxNode Prop(FbxNode o, string name)
        {
            FbxNode p70 = o == null ? null : o["Properties70"];
            if (p70 != null) foreach (FbxNode p in p70.Children) if (p.Text(0) == name) return p;
            return null;
        }
        static double Value(FbxNode o, string name, double def)
        {
            FbxNode p = Prop(o, name);
            return p != null && p.Props.Count > 4 ? Convert.ToDouble(p.Props[4], CultureInfo.InvariantCulture) : def;
        }
        static V3 Vec(FbxNode o, string name, V3 def)
        {
            FbxNode p = Prop(o, name);
            return p != null && p.Props.Count > 6
                ? new V3(Convert.ToDouble(p.Props[4], CultureInfo.InvariantCulture), Convert.ToDouble(p.Props[5], CultureInfo.InvariantCulture), Convert.ToDouble(p.Props[6], CultureInfo.InvariantCulture))
                : def;
        }

        static Mat Axes(FbxNode settings)
        {
            var axis = new[] { new V3(1, 0, 0), new V3(0, 1, 0), new V3(0, 0, 1) };
            V3 x = axis[(int)Value(settings, "CoordAxis", 0)] * Value(settings, "CoordAxisSign", 1);
            V3 y = axis[(int)Value(settings, "UpAxis", 1)] * Value(settings, "UpAxisSign", 1);
            V3 z = axis[(int)Value(settings, "FrontAxis", 2)] * Value(settings, "FrontAxisSign", 1);
            Mat m = Mat.Columns(x, y, z).Transposed3();
            if (Math.Abs(Math.Abs(m.Determinant) - 1) > .01) m = new Mat();
            double s = Value(settings, "UnitScaleFactor", 1) / 100;
            return s > 0 ? Mat.Scale(new V3(s, s, s)) * m : m;
        }

        static readonly int[][] Orders = { new[] { 0, 1, 2 }, new[] { 0, 2, 1 }, new[] { 1, 2, 0 }, new[] { 1, 0, 2 }, new[] { 2, 0, 1 }, new[] { 2, 1, 0 } };

        static Mat Euler(V3 r, int order)
        {
            double[] a = { r.X, r.Y, r.Z };
            int[] o = Orders[order >= 0 && order < 6 ? order : 0];
            return Mat.RotateAxis(o[2], a[o[2]]) * Mat.RotateAxis(o[1], a[o[1]]) * Mat.RotateAxis(o[0], a[o[0]]);
        }

        Mat Global(long id, int depth)
        {
            Mat m;
            if (globals.TryGetValue(id, out m)) return m;
            if (depth > 2000) throw new InvalidDataException();
            FbxNode n = objects[id];
            V3 zero = new V3(), one = new V3(1, 1, 1);
            V3 rp = Vec(n, "RotationPivot", zero), sp = Vec(n, "ScalingPivot", zero);
            m = Mat.Translate(Vec(n, "Lcl Translation", zero)) * Mat.Translate(Vec(n, "RotationOffset", zero)) * Mat.Translate(rp)
              * Euler(Vec(n, "PreRotation", zero), 0) * Euler(Vec(n, "Lcl Rotation", zero), (int)Value(n, "RotationOrder", 0))
              * Euler(Vec(n, "PostRotation", zero), 0).Transposed3() * Mat.Translate(rp * -1)
              * Mat.Translate(Vec(n, "ScalingOffset", zero)) * Mat.Translate(sp) * Mat.Scale(Vec(n, "Lcl Scaling", one)) * Mat.Translate(sp * -1);
            long p;
            if (modelParent.TryGetValue(id, out p) && p != 0) m = Global(p, depth + 1) * m;
            return globals[id] = m;
        }

        int AddBone(long id, int depth)
        {
            int i;
            if (bones.TryGetValue(id, out i)) return i;
            if (depth > 2000) throw new InvalidDataException();
            long p;
            int parent = modelParent.TryGetValue(id, out p) && Kind(p) == "Model" ? AddBone(p, depth + 1) : -1;
            bones[id] = model.Bones.Count;
            model.Bones.Add(new Bone { Name = CleanName(objects[id].Text(1)), Parent = parent, Head = Global(id, 0).Origin });
            return bones[id];
        }

        int AddMaterial(long id)
        {
            int i;
            if (materials.TryGetValue(id, out i)) return i;
            FbxNode n = objects[id];
            var m = new ModelMaterial { Name = CleanName(n.Text(1)) };
            V3 c = Vec(n, "DiffuseColor", new V3(1, 1, 1));
            m.R = c.X; m.G = c.Y; m.B = c.Z;
            foreach (Link l in Kids(id))
            {
                if (Kind(l.Id) != "Texture") continue;
                string prop = l.Prop.ToLowerInvariant();
                bool color = prop.Contains("diffuse") || prop.Contains("basecolor") || prop.Contains("base_color") || prop.EndsWith("tex_color_map");
                bool emit = prop.Contains("emissi");
                if (!color && !emit) continue;
                byte[] bytes = null; string file = null, name = null;
                FbxNode t = objects[l.Id];
                foreach (string key in new[] { "RelativeFilename", "FileName" })
                {
                    if (t[key] == null) continue;
                    name = name ?? t[key].Text(0);
                    file = file ?? Files.FindTexture(path, t[key].Text(0));
                }
                foreach (Link v in Kids(l.Id))
                {
                    if (Kind(v.Id) != "Video") continue;
                    FbxNode content = objects[v.Id]["Content"];
                    if (content == null || content.Props.Count == 0) continue;
                    var raw = content.Props[0] as byte[];
                    if (raw == null && content.Text(0).Length > 0)
                    {
                        var all = new StringBuilder();
                        foreach (object part in content.Props) all.Append(part as string);
                        try { raw = Convert.FromBase64String(all.ToString()); } catch (FormatException) { }
                    }
                    if (raw != null && raw.Length > 0) bytes = raw;
                }
                if (emit) { m.EmissionBytes = bytes; m.EmissionPath = file; }
                else if (bytes != null || file != null) { m.ImageBytes = bytes; m.ImagePath = file; m.R = m.G = m.B = 1; }
                else m.MissingTexture = name ?? "sem nome";
            }
            materials[id] = model.Materials.Count;
            model.Materials.Add(m);
            return materials[id];
        }

        /// Camada de normais ou UV: resolve os modos por vertice e por canto, direto ou por indice.
        sealed class Layer
        {
            readonly double[] data, index;
            readonly string map;
            readonly int size;
            public Layer(FbxNode n, string values, string indices, int size)
            {
                this.size = size;
                map = n["MappingInformationType"] != null ? n["MappingInformationType"].Text(0) : "";
                data = n[values].Numbers();
                bool direct = n["ReferenceInformationType"] == null || n["ReferenceInformationType"].Text(0) == "Direct";
                index = direct || n[indices] == null ? null : n[indices].Numbers();
            }
            public bool Get(int corner, int vertex, int poly, double[] into)
            {
                int i = map == "ByPolygonVertex" ? corner : map.StartsWith("ByVert") ? vertex : map == "ByPolygon" ? poly : 0;
                if (index != null) { if (i >= index.Length) return false; i = (int)index[i]; }
                if (i < 0 || (i + 1) * size > data.Length) return false;
                for (int k = 0; k < size; k++) into[k] = data[i * size + k];
                return true;
            }
        }

        void LoadMesh(long node, long geo)
        {
            FbxNode g = objects[geo], n = objects[node];
            double[] pos = g["Vertices"].Numbers(), poly = g["PolygonVertexIndex"].Numbers();
            int count = pos.Length / 3, first = model.Positions.Count;
            V3 zero = new V3();
            Mat offset = Mat.Translate(Vec(n, "GeometricTranslation", zero)) * Euler(Vec(n, "GeometricRotation", zero), 0) * Mat.Scale(Vec(n, "GeometricScaling", new V3(1, 1, 1)));
            Mat place = Global(node, 0) * offset;

            var inf = new List<Influence>[count];
            var mats = new List<Mat>[count];
            foreach (Link skin in Kids(geo))
            {
                if (Kind(skin.Id) != "Deformer" || objects[skin.Id].Text(2) != "Skin") continue;
                foreach (Link cl in Kids(skin.Id))
                {
                    FbxNode c = objects[cl.Id];
                    if (c.Name != "Deformer" || c["Indexes"] == null || c["Weights"] == null || c["Transform"] == null) continue;
                    long bone = 0;
                    foreach (Link b in Kids(cl.Id)) if (Kind(b.Id) == "Model") bone = b.Id;
                    if (bone == 0) continue;
                    int bi = AddBone(bone, 0);
                    Mat bind = Global(bone, 0) * new Mat(c["Transform"].Numbers());
                    double[] ids = c["Indexes"].Numbers(), w = c["Weights"].Numbers();
                    for (int i = 0; i < ids.Length && i < w.Length; i++)
                    {
                        int v = (int)ids[i];
                        if (!(w[i] > 1e-6)) continue;
                        if (inf[v] == null) { inf[v] = new List<Influence>(4); mats[v] = new List<Mat>(4); }
                        inf[v].Add(new Influence(bi, w[i])); mats[v].Add(bind);
                        model.Bones[bi].Used = true;
                    }
                }
            }

            int parentBone = -1;
            for (long p = node; p != 0 && parentBone < 0; )
            {
                int b;
                if (bones.TryGetValue(p, out b)) parentBone = b;
                if (!modelParent.TryGetValue(p, out p)) break;
            }
            for (int i = 0; i < count; i++)
            {
                var v = new V3(pos[i * 3], pos[i * 3 + 1], pos[i * 3 + 2]);
                V3 q = new V3();
                double sum = 0;
                for (int k = 0; inf[i] != null && k < inf[i].Count; k++) { q += mats[i][k].Point(v) * inf[i][k].Weight; sum += inf[i][k].Weight; }
                model.Positions.Add(sum > 1e-6 ? q * (1 / sum) : place.Point(v));
                if (inf[i] != null) model.Weights.Add(inf[i].ToArray());
                else if (parentBone >= 0) { model.Weights.Add(new[] { new Influence(parentBone, 1) }); model.Bones[parentBone].Used = true; }
                else model.Weights.Add(null);
            }

            Layer nor = g["LayerElementNormal"] != null && g["LayerElementNormal"]["Normals"] != null ? new Layer(g["LayerElementNormal"], "Normals", "NormalsIndex", 3) : null;
            Layer uv = g["LayerElementUV"] != null && g["LayerElementUV"]["UV"] != null ? new Layer(g["LayerElementUV"], "UV", "UVIndex", 2) : null;
            FbxNode lm = g["LayerElementMaterial"];
            double[] matIds = lm != null && lm["Materials"] != null ? lm["Materials"].Numbers() : new double[0];
            bool perPoly = lm != null && lm["MappingInformationType"] != null && lm["MappingInformationType"].Text(0) == "ByPolygon";
            var slots = new List<int>();
            foreach (Link l in Kids(node)) if (Kind(l.Id) == "Material") slots.Add(AddMaterial(l.Id));
            if (slots.Count == 0) { slots.Add(model.Materials.Count); model.Materials.Add(new ModelMaterial { Name = "Material" + model.Materials.Count }); }

            var corners = new List<Corner>();
            var tmp = new double[3];
            int polyIndex = 0;
            bool flip = place.Determinant < 0;
            for (int i = 0; i < poly.Length; i++)
            {
                int raw = (int)poly[i], v = raw < 0 ? ~raw : raw;
                var c = new Corner { V = first + v };
                if (nor != null && nor.Get(i, v, polyIndex, tmp))
                {
                    var q = new V3(tmp[0], tmp[1], tmp[2]);
                    V3 s = new V3();
                    for (int k = 0; inf[v] != null && k < inf[v].Count; k++) s += mats[v][k].Normal(q) * inf[v][k].Weight;
                    c.N = inf[v] != null ? s.Normalized : place.Normal(q);
                }
                if (uv != null && uv.Get(i, v, polyIndex, tmp)) { c.U = tmp[0]; c.T = tmp[1]; }
                corners.Add(c);
                if (raw >= 0) continue;
                int mi = matIds.Length == 0 ? 0 : (int)matIds[perPoly && polyIndex < matIds.Length ? polyIndex : 0];
                if (flip) corners.Reverse();
                Polygon.Add(model, slots[mi >= 0 && mi < slots.Count ? mi : 0], corners.ToArray());
                corners.Clear();
                polyIndex++;
            }
        }
    }
}
