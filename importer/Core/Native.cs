using System;
using System.Runtime.InteropServices;

namespace FarewellImporter
{
    /// farewell_native.dll: ufbx, MikkTSpace e meshoptimizer (fonte em importer/native).
    internal static unsafe partial class Native
    {
        const string Dll = "farewell_native";

        [StructLayout(LayoutKind.Sequential)]
        public struct Blob { public byte* Data; public long Size; }

        [StructLayout(LayoutKind.Sequential)]
        public struct FbxView
        {
            public int Bones, Materials, Textures, Vertices, Influences, Triangles;
            public byte* Strings;
            public int* BoneName, BoneParent, BoneUsed;
            public double* BoneHead;
            public int* MatName, MatTexture;
            public double* MatColor, MatEmission;
            public int* TexName;
            public Blob* TexData;
            public double* Position;
            public int* WeightStart, WeightBone;
            public double* WeightValue;
            public int* CornerVertex, TriMaterial;
            public double* CornerNormal, CornerUv;
        }

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern IntPtr fw_fbx_open(byte* data, long size, FbxView* view, byte* error, int errorSize);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern void fw_fbx_close(IntPtr f);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern int fw_tangents(float[] p, float[] n, float[] uv, int triangles, [Out] float[] result);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern long fw_simplify([Out] uint[] result, uint[] index, long indexCount, float[] position, long vertexCount, float[] attr, float[] attrWeight, int attrCount, long target, float error);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern int fw_optimize([In, Out] uint[] index, long indexCount, [Out] uint[] remap, long vertexCount);
    }
}
