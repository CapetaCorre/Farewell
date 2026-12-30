using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;

namespace FarewellImporter
{
    /// .glb, .gltf e .vrm (que e um .glb com o mapa de ossos dentro).
    internal sealed class GltfReader
    {
        static readonly Dictionary<string, string> VrmSlots = new Dictionary<string, string>
        {
            {"hips","pelvis"},{"spine","spine"},{"chest","spine1"},{"neck","neck"},{"head","head"},
            {"leftShoulder","l clavicle"},{"leftUpperArm","l upperarm"},{"leftLowerArm","l forearm"},{"leftHand","l hand"},
            {"rightShoulder","r clavicle"},{"rightUpperArm","r upperarm"},{"rightLowerArm","r forearm"},{"rightHand","r hand"},
            {"leftUpperLeg","l thigh"},{"leftLowerLeg","l calf"},{"leftFoot","l foot"},
            {"rightUpperLeg","r thigh"},{"rightLowerLeg","r calf"},{"rightFoot","r foot"}
        };

        readonly string path;
        readonly Model model = new Model();
        Dictionary<string, object> root;
        byte[][] buffers;
        Mat[] globals;
        int[] parents, boneOfNode;

        GltfReader(string path) { this.path = path; }

        public static Model Load(string path) { return new GltfReader(path).Run(); }

        static Dictionary<string, object> Obj(object o, string key)
        {
            var d = o as Dictionary<string, object>;
            object v;
            return d != null && d.TryGetValue(key, out v) ? v as Dictionary<string, object> : null;
        }
        static ArrayList List(object o, string key)
        {
            var d = o as Dictionary<string, object>;
            object v;
            return d != null && d.TryGetValue(key, out v) && v is ArrayList ? (ArrayList)v : new ArrayList();
        }
        static double Num(object o, string key, double def)
        {
            var d = o as Dictionary<string, object>;
            object v;
            return d != null && d.TryGetValue(key, out v) && v != null ? Convert.ToDouble(v) : def;
        }
        static int Int(object o, string key, int def) { return checked((int)Num(o, key, def)); }
        static string Str(object o, string key)
        {
            var d = o as Dictionary<string, object>;
            object v;
            return d != null && d.TryGetValue(key, out v) ? v as string : null;
        }
        static double[] Doubles(object o, string key)
        {
            ArrayList l = List(o, key);
            var r = new double[l.Count];
            for (int i = 0; i < r.Length; i++) r[i] = Convert.ToDouble(l[i]);
            return r;
        }

        Model Run()
        {
            byte[] data = Files.Read(path);
            byte[] bin = null;
            string json;
            if (data.Length >= 12 && data[0] == 'g' && data[1] == 'l' && data[2] == 'T' && data[3] == 'F')
            {
                if (BitConverter.ToUInt32(data, 4) != 2) throw new ImportException("Este .glb usa a versão 1 do glTF. Exporte de novo em glTF 2.0.");
                json = null;
                int p = 12;
                while (p + 8 <= data.Length)
                {
                    int len = BitConverter.ToInt32(data, p);
                    uint kind = BitConverter.ToUInt32(data, p + 4);
                    if (len < 0 || len > data.Length - p - 8) throw new InvalidDataException();
                    if (kind == 0x4E4F534A && json == null) json = Encoding.UTF8.GetString(data, p + 8, len);
                    else if (kind == 0x004E4942 && bin == null) { bin = new byte[len]; Buffer.BlockCopy(data, p + 8, bin, 0, len); }
                    p += 8 + len;
                }
                if (json == null) throw new InvalidDataException();
            }
            else json = new UTF8Encoding(false).GetString(data).TrimStart('\uFEFF');

            root = new JavaScriptSerializer { MaxJsonLength = int.MaxValue, RecursionLimit = 200 }.DeserializeObject(json) as Dictionary<string, object>;
            if (root == null) throw new InvalidDataException();
            root = (Dictionary<string, object>)Listify(root);

            foreach (object e in List(root, "extensionsRequired"))
            {
                string name = e as string;
                if (name == "KHR_draco_mesh_compression" || name == "EXT_meshopt_compression" || name == "KHR_meshopt_compression")
                    throw new ImportException("O modelo usa malha comprimida (" + name + "). Exporte de novo sem compressão.");
                if (name == "KHR_texture_basisu" || name == "EXT_texture_webp" || name == "EXT_texture_avif")
                    model.Warn("As texturas usam um formato que o importador não lê (" + name + "). Exporte com PNG ou JPEG.");
            }

            LoadBuffers(bin);
            LoadNodes();
            LoadMaterials();
            LoadVrm();

            ArrayList nodes = List(root, "nodes");
            HashSet<int> visible = VisibleNodes(nodes.Count);
            for (int i = 0; i < nodes.Count; i++)
            {
                int mesh = Int(nodes[i], "mesh", -1);
                if (mesh >= 0 && visible.Contains(i)) LoadMesh(List(root, "meshes")[mesh], i, Int(nodes[i], "skin", -1));
            }
            return model;
        }

        /// O serializador devolve object[]; aqui tudo vira ArrayList para uma leitura so.
        static object Listify(object o)
        {
            var d = o as Dictionary<string, object>;
            if (d != null)
            {
                foreach (string k in new List<string>(d.Keys)) d[k] = Listify(d[k]);
                return d;
            }
            var a = o as object[];
            if (a != null)
            {
                var l = new ArrayList(a.Length);
                foreach (object x in a) l.Add(Listify(x));
                return l;
            }
            return o;
        }

        void LoadBuffers(byte[] bin)
        {
            ArrayList list = List(root, "buffers");
            buffers = new byte[list.Count][];
            for (int i = 0; i < list.Count; i++)
            {
                string uri = Str(list[i], "uri");
                if (uri == null) { buffers[i] = i == 0 ? bin : null; continue; }
                buffers[i] = DataUri(uri);
                if (buffers[i] != null) continue;
                string file = Files.FindTexture(path, Uri.UnescapeDataString(uri));
                if (file == null) throw new ImportException("Falta o arquivo '" + uri + "', que faz parte deste .gltf. Deixe os dois na mesma pasta.");
                buffers[i] = Files.Read(file);
            }
        }

        static byte[] DataUri(string uri)
        {
            if (!uri.StartsWith("data:", StringComparison.OrdinalIgnoreCase)) return null;
            int c = uri.IndexOf(',');
            if (c < 0 || uri.IndexOf(";base64", 0, c, StringComparison.OrdinalIgnoreCase) < 0) throw new InvalidDataException();
            return Convert.FromBase64String(uri.Substring(c + 1));
        }

        byte[] ViewBytes(int view)
        {
            object v = List(root, "bufferViews")[view];
            byte[] b = buffers[Int(v, "buffer", 0)];
            var r = new byte[Int(v, "byteLength", 0)];
            Buffer.BlockCopy(b, Int(v, "byteOffset", 0), r, 0, r.Length);
            return r;
        }

        static int Components(string type)
        {
            switch (type)
            {
                case "SCALAR": return 1; case "VEC2": return 2; case "VEC3": return 3;
                case "VEC4": return 4; case "MAT4": return 16;
            }
            throw new InvalidDataException();
        }

        static int Size(int type) { return type == 5120 || type == 5121 ? 1 : type == 5122 || type == 5123 ? 2 : 4; }

        static double ReadOne(byte[] b, int p, int type, bool norm)
        {
            switch (type)
            {
                case 5120: return norm ? Math.Max((sbyte)b[p] / 127.0, -1) : (sbyte)b[p];
                case 5121: return norm ? b[p] / 255.0 : b[p];
                case 5122: return norm ? Math.Max(BitConverter.ToInt16(b, p) / 32767.0, -1) : BitConverter.ToInt16(b, p);
                case 5123: return norm ? BitConverter.ToUInt16(b, p) / 65535.0 : BitConverter.ToUInt16(b, p);
                case 5125: return BitConverter.ToUInt32(b, p);
                case 5126: return BitConverter.ToSingle(b, p);
            }
            throw new InvalidDataException();
        }

        double[] Accessor(int index, out int comps)
        {
            object a = List(root, "accessors")[index];
            comps = Components(Str(a, "type"));
            int count = Int(a, "count", 0), type = Int(a, "componentType", 0), size = Size(type);
            object flag;
            bool norm = ((Dictionary<string, object>)a).TryGetValue("normalized", out flag) && flag is bool && (bool)flag;
            if (count < 0 || count > 20000000) throw new InvalidDataException();
            var r = new double[checked(count * comps)];
            int view = Int(a, "bufferView", -1);
            if (view >= 0)
            {
                object v = List(root, "bufferViews")[view];
                byte[] b = buffers[Int(v, "buffer", 0)];
                int start = Int(v, "byteOffset", 0) + Int(a, "byteOffset", 0), stride = Int(v, "byteStride", 0);
                if (stride == 0) stride = comps * size;
                for (int i = 0; i < count; i++)
                    for (int c = 0; c < comps; c++)
                        r[i * comps + c] = ReadOne(b, checked(start + i * stride + c * size), type, norm);
            }
            Dictionary<string, object> sparse = Obj(a, "sparse");
            if (sparse != null)
            {
                object si = Obj(sparse, "indices"), sv = Obj(sparse, "values");
                byte[] ib = ViewBytes(Int(si, "bufferView", 0)), vb = ViewBytes(Int(sv, "bufferView", 0));
                int it = Int(si, "componentType", 0), io = Int(si, "byteOffset", 0), vo = Int(sv, "byteOffset", 0);
                for (int i = 0; i < Int(sparse, "count", 0); i++)
                {
                    int at = (int)ReadOne(ib, io + i * Size(it), it, false);
                    for (int c = 0; c < comps; c++) r[at * comps + c] = ReadOne(vb, vo + (i * comps + c) * size, type, norm);
                }
            }
            return r;
        }

        void LoadNodes()
        {
            ArrayList nodes = List(root, "nodes");
            int n = nodes.Count;
            parents = new int[n]; boneOfNode = new int[n];
            globals = new Mat[n];
            for (int i = 0; i < n; i++) { parents[i] = -1; boneOfNode[i] = -1; }
            for (int i = 0; i < n; i++)
                foreach (object c in List(nodes[i], "children")) parents[Convert.ToInt32(c)] = i;
            for (int i = 0; i < n; i++) Global(nodes, i, 0);

            // Todo no abaixo do ancestral comum dos ossos entra como osso, na ordem pai -> filho
            var joint = new bool[n];
            foreach (object s in List(root, "skins"))
                foreach (object j in List(s, "joints"))
                    for (int k = Convert.ToInt32(j); k >= 0 && !joint[k]; k = parents[k]) joint[k] = true;
            for (int i = 0; i < n; i++) if (joint[i]) AddBone(nodes, joint, i);
        }

        Mat Global(ArrayList nodes, int i, int depth)
        {
            if (globals[i] != null) return globals[i];
            if (depth > nodes.Count) throw new InvalidDataException();
            Mat local;
            double[] m = Doubles(nodes[i], "matrix");
            if (m.Length == 16) local = new Mat(m);
            else
            {
                double[] t = Doubles(nodes[i], "translation"), r = Doubles(nodes[i], "rotation"), s = Doubles(nodes[i], "scale");
                local = new Mat();
                if (t.Length == 3) local = Mat.Translate(new V3(t[0], t[1], t[2]));
                if (r.Length == 4) local = local * Mat.Quaternion(r[0], r[1], r[2], r[3]);
                if (s.Length == 3) local = local * Mat.Scale(new V3(s[0], s[1], s[2]));
            }
            return globals[i] = parents[i] < 0 ? local : Global(nodes, parents[i], depth + 1) * local;
        }

        int AddBone(ArrayList nodes, bool[] joint, int i)
        {
            if (boneOfNode[i] >= 0) return boneOfNode[i];
            int p = parents[i] >= 0 && joint[parents[i]] ? AddBone(nodes, joint, parents[i]) : -1;
            boneOfNode[i] = model.Bones.Count;
            model.Bones.Add(new Bone { Name = Str(nodes[i], "name") ?? "node" + i, Parent = p, Head = globals[i].Origin });
            return boneOfNode[i];
        }

        HashSet<int> VisibleNodes(int count)
        {
            var seen = new HashSet<int>();
            ArrayList scenes = List(root, "scenes");
            if (scenes.Count == 0) { for (int i = 0; i < count; i++) seen.Add(i); return seen; }
            var stack = new Stack<int>();
            foreach (object r in List(scenes[Int(root, "scene", 0)], "nodes")) stack.Push(Convert.ToInt32(r));
            while (stack.Count > 0)
            {
                int i = stack.Pop();
                if (!seen.Add(i)) continue;
                foreach (object c in List(List(root, "nodes")[i], "children")) stack.Push(Convert.ToInt32(c));
            }
            return seen;
        }

        static double ToSrgb(double c)
        {
            c = Math.Max(0, Math.Min(1, c));
            return c <= 0.0031308 ? 12.92 * c : 1.055 * Math.Pow(c, 1 / 2.4) - 0.055;
        }

        void LoadMaterials()
        {
            foreach (object m in List(root, "materials"))
            {
                var r = new ModelMaterial { Name = Str(m, "name") ?? "Material" + model.Materials.Count };
                object pbr = Obj(m, "pbrMetallicRoughness");
                object tex = Obj(pbr, "baseColorTexture");
                double[] f = Doubles(pbr, "baseColorFactor");
                object sg = Obj(Obj(m, "extensions"), "KHR_materials_pbrSpecularGlossiness");
                if (sg != null && tex == null) { tex = Obj(sg, "diffuseTexture"); if (f.Length == 0) f = Doubles(sg, "diffuseFactor"); }
                if (f.Length >= 3) { r.R = ToSrgb(f[0]); r.G = ToSrgb(f[1]); r.B = ToSrgb(f[2]); }
                Image(tex, out r.ImageBytes, out r.ImagePath, r);
                Image(Obj(m, "emissiveTexture"), out r.EmissionBytes, out r.EmissionPath, null);
                model.Materials.Add(r);
            }
            // Material extra para malhas sem material
            model.Materials.Add(new ModelMaterial { Name = "Padrao" });
        }

        void Image(object texRef, out byte[] bytes, out string file, ModelMaterial owner)
        {
            bytes = null; file = null;
            int t = Int(texRef, "index", -1);
            if (t < 0) return;
            int src = Int(List(root, "textures")[t], "source", -1);
            if (src < 0) { if (owner != null) owner.MissingTexture = "formato não suportado"; return; }
            object img = List(root, "images")[src];
            int view = Int(img, "bufferView", -1);
            if (view >= 0) { bytes = ViewBytes(view); return; }
            string uri = Str(img, "uri");
            if (uri == null) return;
            bytes = DataUri(uri);
            if (bytes == null) file = Files.FindTexture(path, Uri.UnescapeDataString(uri));
            if (bytes == null && file == null && owner != null) owner.MissingTexture = uri;
        }

        void LoadVrm()
        {
            object ext = Obj(root, "extensions");
            Dictionary<string, object> v1 = Obj(ext, "VRMC_vrm"), v0 = Obj(ext, "VRM");
            if (v1 != null)
            {
                Dictionary<string, object> hb = Obj(Obj(v1, "humanoid"), "humanBones");
                if (hb != null) foreach (string k in hb.Keys) SetSlot(k, Int(hb[k], "node", -1));
                object meta = Obj(v1, "meta");
                model.License = Str(meta, "licenseUrl");
            }
            else if (v0 != null)
            {
                foreach (object b in List(Obj(v0, "humanoid"), "humanBones")) SetSlot(Str(b, "bone") ?? "", Int(b, "node", -1));
                model.License = Str(Obj(v0, "meta"), "licenseName");
            }
        }

        void SetSlot(string vrm, int node)
        {
            string slot;
            if (!VrmSlots.TryGetValue(vrm, out slot) || node < 0 || boneOfNode[node] < 0) return;
            model.Bones[boneOfNode[node]].Slot = slot;
        }

        void LoadMesh(object mesh, int node, int skin)
        {
            Mat[] palette = null;
            int[] joints = null;
            if (skin >= 0)
            {
                object s = List(root, "skins")[skin];
                ArrayList js = List(s, "joints");
                int c, ibm = Int(s, "inverseBindMatrices", -1);
                double[] inv = ibm >= 0 ? Accessor(ibm, out c) : null;
                palette = new Mat[js.Count]; joints = new int[js.Count];
                for (int j = 0; j < js.Count; j++)
                {
                    int jn = Convert.ToInt32(js[j]);
                    joints[j] = boneOfNode[jn];
                    palette[j] = globals[jn];
                    if (inv != null) { var m = new double[16]; Array.Copy(inv, j * 16, m, 0, 16); palette[j] = palette[j] * new Mat(m); }
                }
            }

            foreach (object prim in List(mesh, "primitives"))
            {
                int mode = Int(prim, "mode", 4);
                if (mode < 4) continue;
                if (Obj(Obj(prim, "extensions"), "KHR_draco_mesh_compression") != null && Int(Obj(prim, "attributes"), "POSITION", -1) < 0)
                    throw new ImportException("O modelo usa malha comprimida (Draco). Exporte de novo sem compressão.");
                object at = Obj(prim, "attributes");
                int comps;
                double[] pos = Accessor(Int(at, "POSITION", -1), out comps);
                int n = pos.Length / 3, first = model.Positions.Count, mat = Int(prim, "material", model.Materials.Count - 1);
                int texCoord = 0;
                ArrayList mats = List(root, "materials");
                if (mat < mats.Count) texCoord = Int(Obj(Obj(mats[mat], "pbrMetallicRoughness"), "baseColorTexture"), "texCoord", 0);
                double[] nor = Optional(at, "NORMAL"), uv = Optional(at, "TEXCOORD_" + texCoord);
                var sets = new List<double[][]>();
                for (int k = 0; palette != null && k < 4; k++)
                {
                    double[] jn = Optional(at, "JOINTS_" + k), w = Optional(at, "WEIGHTS_" + k);
                    if (jn != null && w != null) sets.Add(new[] { jn, w });
                }

                var normals = new V3[n];
                for (int i = 0; i < n; i++)
                {
                    var p = new V3(pos[i * 3], pos[i * 3 + 1], pos[i * 3 + 2]);
                    var q = nor != null ? new V3(nor[i * 3], nor[i * 3 + 1], nor[i * 3 + 2]) : new V3();
                    var inf = new List<Influence>();
                    V3 sp = new V3(), sn = new V3();
                    double sum = 0;
                    foreach (double[][] set in sets)
                        for (int k = 0; k < 4; k++)
                        {
                            double w = set[1][i * 4 + k];
                            if (!(w > 1e-6)) continue;
                            int j = (int)set[0][i * 4 + k];
                            sp += palette[j].Point(p) * w; sn += palette[j].Normal(q) * w; sum += w;
                            inf.Add(new Influence(joints[j], w));
                            model.Bones[joints[j]].Used = true;
                        }
                    if (sum > 1e-6) { p = sp * (1 / sum); q = sn; }
                    else { p = globals[node].Point(p); q = globals[node].Normal(q); }
                    if (inf.Count == 0) RigidToParent(node, inf);
                    model.Positions.Add(p);
                    model.Weights.Add(inf.ToArray());
                    normals[i] = nor != null ? q.Normalized : new V3();
                }

                int idx = Int(prim, "indices", -1);
                int[] ids;
                if (idx >= 0) { double[] d = Accessor(idx, out comps); ids = new int[d.Length]; for (int i = 0; i < ids.Length; i++) ids[i] = (int)d[i]; }
                else { ids = new int[n]; for (int i = 0; i < n; i++) ids[i] = i; }

                int tris = mode == 4 ? ids.Length / 3 : ids.Length - 2;
                bool flip = palette == null && globals[node].Determinant < 0;
                for (int t = 0; t < tris; t++)
                {
                    int a, b, c;
                    if (mode == 4) { a = ids[t * 3]; b = ids[t * 3 + 1]; c = ids[t * 3 + 2]; }
                    else if (mode == 5) { a = ids[t]; b = ids[t + 1 + t % 2]; c = ids[t + 2 - t % 2]; }
                    else { a = ids[0]; b = ids[t + 1]; c = ids[t + 2]; }
                    if (flip) { int x = b; b = c; c = x; }
                    model.AddTriangle(mat, Make(first, a, uv, normals), Make(first, b, uv, normals), Make(first, c, uv, normals));
                }
            }
        }

        /// Malha solta presa a um osso (chapeu, espada): acompanha o osso pai.
        void RigidToParent(int node, List<Influence> inf)
        {
            for (int p = node; p >= 0; p = parents[p])
                if (boneOfNode[p] >= 0) { inf.Add(new Influence(boneOfNode[p], 1)); model.Bones[boneOfNode[p]].Used = true; return; }
        }

        double[] Optional(object at, string key)
        {
            int i = Int(at, key, -1), c;
            return i >= 0 ? Accessor(i, out c) : null;
        }

        static Corner Make(int first, int i, double[] uv, V3[] normals)
        {
            return new Corner { V = first + i, N = normals[i], U = uv != null ? uv[i * 2] : 0, T = uv != null ? 1 - uv[i * 2 + 1] : 0 };
        }
    }
}
