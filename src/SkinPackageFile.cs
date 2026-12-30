using System;
using System.IO;
using System.Text;
using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Pacote binario de skin (model.fwm) gravado pelo Farewell Importer. Tudo ja vem pronto para a Unity:
/// eixos, ordem das faces, vertices unicos, ate 64.998 por parte e tangentes. Formato em importer/FORMATO-FWM.md.
/// </summary>
internal sealed class SkinPackageFile
{
    public const int Magic = 0x314D5746; // "FWM1"
    public const int Version = 1;
    const int MaxVertices = 64998;
    const long MaxBytes = 256L * 1024L * 1024L;

    internal sealed class MaterialDef
    {
        public string Name;
        public int Albedo, Normal, Emission; // indice em Textures, ou -1
        public Color Tint, Glow;
        public int Mode;                     // 0 opaco, 1 recorte, 2 translucido
        public float Cutoff;
        public bool DoubleSided;
    }

    internal sealed class Part
    {
        public int Material;
        public Vector3[] Vertices, Normals;
        public Vector4[] Tangents;           // null quando o material nao tem normal map
        public Vector2[] UVs;
        public BoneWeight[] Weights;         // null em modelo estatico
        public int[] Triangles;
    }

    public bool Skinned;
    public string SyncId, Generator;
    public string[] BoneNames;
    public byte[] BoneKinds;                 // 0 corpo, 1 dedo, 2 mola
    public int[] BoneParents;
    public Vector3[] BoneHeads, BoneTails;
    public string[] Textures;
    public MaterialDef[] Materials;
    public Part[] Parts;

    /// <summary>So cabecalho e ossos: usado pelo catalogo e pela checagem de compatibilidade.</summary>
    public static SkinPackageFile ReadHeader(string path)
    {
        using (FileStream s = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
        using (BinaryReader r = new BinaryReader(s, Encoding.UTF8))
            return Head(r);
    }

    public static SkinPackageFile Read(string path)
    {
        using (FileStream f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            if (f.Length > MaxBytes) throw new InvalidDataException("arquivo grande demais");
            byte[] all = new byte[(int)f.Length];
            int at = 0, got;
            while (at < all.Length && (got = f.Read(all, at, all.Length - at)) > 0) at += got;
            using (BinaryReader r = new BinaryReader(new MemoryStream(all, 0, at, false), Encoding.UTF8))
            {
                SkinPackageFile p = Head(r);
                p.Body(r, all);
                return p;
            }
        }
    }

    static SkinPackageFile Head(BinaryReader r)
    {
        SkinPackageFile p = new SkinPackageFile();
        if (r.ReadInt32() != Magic) throw new InvalidDataException("nao e um pacote .fwm");
        int version = r.ReadInt32();
        if (version != Version) throw new InvalidDataException("versao " + version + " do .fwm nao suportada; atualize o Farewell");
        p.Skinned = (r.ReadInt32() & 1) != 0;
        p.SyncId = r.ReadString();
        p.Generator = r.ReadString();
        int n = Count(r, 28, 255);
        if (p.Skinned && n < 2) throw new InvalidDataException("menos de 2 ossos");
        p.BoneNames = new string[n]; p.BoneKinds = new byte[n]; p.BoneParents = new int[n];
        p.BoneHeads = new Vector3[n]; p.BoneTails = new Vector3[n];
        for (int i = 0; i < n; i++)
        {
            p.BoneNames[i] = r.ReadString();
            p.BoneKinds[i] = r.ReadByte();
            p.BoneParents[i] = r.ReadInt16();
            // Pai sempre antes do filho: sem ciclo possivel
            if (p.BoneParents[i] < -1 || p.BoneParents[i] >= i) throw new InvalidDataException("hierarquia de ossos");
            p.BoneHeads[i] = Vec3(r);
            p.BoneTails[i] = Vec3(r);
        }
        return p;
    }

    void Body(BinaryReader r, byte[] all)
    {
        Textures = new string[Count(r, 2, 1024)];
        for (int i = 0; i < Textures.Length; i++)
        {
            Textures[i] = r.ReadString();
            r.ReadByte();
            if (Textures[i].Length == 0 || Textures[i].IndexOfAny(new char[] { '/', '\\', ':' }) >= 0 || Path.GetFileName(Textures[i]) != Textures[i])
                throw new InvalidDataException("nome de textura");
        }

        Materials = new MaterialDef[Count(r, 45, 1024)];
        for (int i = 0; i < Materials.Length; i++)
        {
            MaterialDef m = new MaterialDef();
            m.Name = r.ReadString();
            m.Albedo = Texture(r); m.Normal = Texture(r); m.Emission = Texture(r);
            m.Tint = new Color(Num(r), Num(r), Num(r), Num(r));
            m.Glow = new Color(Num(r), Num(r), Num(r), 1f);
            m.Mode = r.ReadByte();
            m.Cutoff = Num(r);
            m.DoubleSided = r.ReadByte() != 0;
            Materials[i] = m;
        }

        Parts = new Part[Count(r, 12, 4096)];
        if (Parts.Length == 0) throw new InvalidDataException("sem malha");
        for (int k = 0; k < Parts.Length; k++)
        {
            Part p = new Part();
            p.Material = r.ReadInt16();
            if (p.Material < 0 || p.Material >= Materials.Length) throw new InvalidDataException("material da parte");
            bool tangents = (r.ReadByte() & 1) != 0;
            int nv = r.ReadInt32(), ni = r.ReadInt32();
            int stride = 32 + (tangents ? 16 : 0) + (Skinned ? 20 : 0);
            if (nv < 3 || nv > MaxVertices || ni < 3 || ni % 3 != 0 || (long)nv * stride + (long)ni * 2 > r.BaseStream.Length - r.BaseStream.Position)
                throw new InvalidDataException("tamanho da malha");
            p.Vertices = new Vector3[nv]; p.Normals = new Vector3[nv]; p.UVs = new Vector2[nv];
            if (tangents) p.Tangents = new Vector4[nv];
            if (Skinned) p.Weights = new BoneWeight[nv];
            int at = (int)r.BaseStream.Position;
            for (int i = 0; i < nv; i++)
            {
                p.Vertices[i] = new Vector3(F(all, at), F(all, at + 4), F(all, at + 8));
                p.Normals[i] = new Vector3(F(all, at + 12), F(all, at + 16), F(all, at + 20));
                p.UVs[i] = new Vector2(F(all, at + 24), F(all, at + 28));
                at += 32;
                if (tangents) { p.Tangents[i] = new Vector4(F(all, at), F(all, at + 4), F(all, at + 8), F(all, at + 12)); at += 16; }
                if (Skinned)
                {
                    BoneWeight w = new BoneWeight();
                    w.boneIndex0 = Bone(all[at]); w.boneIndex1 = Bone(all[at + 1]); w.boneIndex2 = Bone(all[at + 2]); w.boneIndex3 = Bone(all[at + 3]);
                    w.weight0 = F(all, at + 4); w.weight1 = F(all, at + 8); w.weight2 = F(all, at + 12); w.weight3 = F(all, at + 16);
                    p.Weights[i] = w;
                    at += 20;
                }
            }
            p.Triangles = new int[ni];
            for (int i = 0; i < ni; i++, at += 2)
            {
                int v = all[at] | all[at + 1] << 8;
                if (v >= nv) throw new InvalidDataException("indice de face");
                p.Triangles[i] = v;
            }
            r.BaseStream.Position = at;
            Parts[k] = p;
        }
    }

    int Bone(byte b)
    {
        if (b >= BoneNames.Length) throw new InvalidDataException("indice de osso");
        return b;
    }

    int Texture(BinaryReader r)
    {
        int i = r.ReadInt16();
        if (i < -1 || i >= Textures.Length) throw new InvalidDataException("indice de textura");
        return i;
    }

    /// <summary>Contagem que precisa caber no resto do arquivo, para um pacote estragado nao pedir memoria demais.</summary>
    static int Count(BinaryReader r, int each, int max)
    {
        int n = r.ReadInt32();
        if (n < 0 || n > max || (long)n * each > r.BaseStream.Length - r.BaseStream.Position) throw new InvalidDataException("contagem");
        return n;
    }

    static float F(byte[] b, int at)
    {
        float f = BitConverter.ToSingle(b, at);
        if (float.IsNaN(f) || float.IsInfinity(f)) throw new InvalidDataException("numero invalido");
        return f;
    }
    static float Num(BinaryReader r)
    {
        float f = r.ReadSingle();
        if (float.IsNaN(f) || float.IsInfinity(f)) throw new InvalidDataException("numero invalido");
        return f;
    }
    static Vector3 Vec3(BinaryReader r) { float x = Num(r), y = Num(r), z = Num(r); return new Vector3(x, y, z); }
}
