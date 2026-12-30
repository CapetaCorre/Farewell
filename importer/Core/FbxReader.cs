using System;
using System.Runtime.InteropServices;
using System.Text;

namespace FarewellImporter
{
    /// .fbx pela ufbx: eixos, unidades, pivos e pele ja chegam resolvidos.
    internal static unsafe class FbxReader
    {
        public static Model Load(string path)
        {
            byte[] data = Files.Read(path);
            Native.FbxView v;
            IntPtr h;
            var error = new byte[256];
            fixed (byte* d = data) fixed (byte* e = error) h = Native.fw_fbx_open(d, data.Length, &v, e, error.Length);
            if (h == IntPtr.Zero)
            {
                string why = Encoding.UTF8.GetString(error).TrimEnd('\0');
                if (why == "memory") throw new OutOfMemoryException();
                if (why.StartsWith("Unsupported version")) throw new ImportException("Este .fbx é de uma versão antiga demais. Exporte de novo em FBX 2011 ou mais novo.");
                throw new System.IO.InvalidDataException(why);
            }
            try { return Build(path, ref v); }
            finally { Native.fw_fbx_close(h); }
        }

        static Model Build(string path, ref Native.FbxView v)
        {
            var m = new Model();
            for (int i = 0; i < v.Bones; i++)
                m.Bones.Add(new Bone { Name = Text(ref v, v.BoneName[i]), Parent = v.BoneParent[i], Used = v.BoneUsed[i] != 0, Head = Vec(v.BoneHead, i) });

            for (int i = 0; i < v.Materials; i++)
            {
                V3 c = Vec(v.MatColor, i), e = Vec(v.MatEmission, i);
                var mat = new ModelMaterial { Name = Text(ref v, v.MatName[i]), R = c.X, G = c.Y, B = c.Z };
                string missing;
                mat.Color = Texture(path, ref v, v.MatTexture[i * 3], out missing);
                mat.MissingTexture = missing;
                // No FBX a textura substitui a cor, nao multiplica
                if (mat.Color != null) mat.R = mat.G = mat.B = 1;
                mat.Normal = Texture(path, ref v, v.MatTexture[i * 3 + 1], out missing);
                mat.Emission = Texture(path, ref v, v.MatTexture[i * 3 + 2], out missing);
                if (mat.Emission != null) mat.EmR = mat.EmG = mat.EmB = 1;
                else { mat.EmR = e.X; mat.EmG = e.Y; mat.EmB = e.Z; }
                m.Materials.Add(mat);
            }
            int none = m.Materials.Count;
            m.Materials.Add(new ModelMaterial { Name = "Padrao" });

            for (int i = 0; i < v.Vertices; i++)
            {
                m.Positions.Add(Vec(v.Position, i));
                int a = v.WeightStart[i], n = v.WeightStart[i + 1] - a;
                var w = new Influence[n];
                for (int k = 0; k < n; k++) w[k] = new Influence(v.WeightBone[a + k], v.WeightValue[a + k]);
                m.Weights.Add(w);
            }
            for (int t = 0; t < v.Triangles; t++)
                m.AddTriangle(v.TriMaterial[t] >= 0 ? v.TriMaterial[t] : none, Corner(ref v, t * 3), Corner(ref v, t * 3 + 1), Corner(ref v, t * 3 + 2));
            return m;
        }

        static Corner Corner(ref Native.FbxView v, int i)
        {
            return new Corner { V = v.CornerVertex[i], N = Vec(v.CornerNormal, i).Normalized, U = v.CornerUv[i * 2], T = v.CornerUv[i * 2 + 1] };
        }

        static V3 Vec(double* p, int i) { return new V3(p[i * 3], p[i * 3 + 1], p[i * 3 + 2]); }
        static string Text(ref Native.FbxView v, int at) { return Marshal.PtrToStringUTF8((IntPtr)(v.Strings + at)); }

        static TextureRef Texture(string path, ref Native.FbxView v, int id, out string missing)
        {
            missing = null;
            if (id < 0) return null;
            Native.Blob b = v.TexData[id];
            string rel = Text(ref v, v.TexName[id * 2]), abs = Text(ref v, v.TexName[id * 2 + 1]);
            if (b.Size > 0 && b.Data != null) return new TextureRef { Bytes = new ReadOnlySpan<byte>(b.Data, checked((int)b.Size)).ToArray() };
            string file = Files.FindTexture(path, rel) ?? Files.FindTexture(path, abs);
            if (file != null) return new TextureRef { Path = file };
            missing = rel.Length > 0 ? rel : abs.Length > 0 ? abs : "sem nome";
            return null;
        }
    }
}
