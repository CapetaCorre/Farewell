using System;
using System.IO;
using System.Collections.Generic;

internal static class TexturePolicy
{
    public static long Bytes(int w,int h,int block)
    {
        long bytes=0;
        for (;;)
        {
            bytes+=block==0 ? (long)w*h*4 : (long)((w+3)/4)*((h+3)/4)*block;
            if (w==1 && h==1) return bytes;
            w=Math.Max(1,w/2); h=Math.Max(1,h/2);
        }
    }

    public static bool Fits(long used,long allocation,long scratch,int budgetMB)
    {
        return allocation>0 && used+allocation+scratch <= budgetMB*1048576L;
    }

    internal sealed class DDS
    {
        public int width,height,block,mips,dxgiFormat;
        public byte[] data;

        public static DDS Read(Stream stream,long limit)
        {
            var reader=new BinaryReader(stream);
            byte[] header=reader.ReadBytes(128);
            if (header.Length!=128 || BitConverter.ToUInt32(header,0)!=0x20534444 ||
                BitConverter.ToInt32(header,4)!=124 || BitConverter.ToInt32(header,76)!=32 ||
                (header[80]&4)==0 || BitConverter.ToInt32(header,112)!=0)
                throw new InvalidDataException("DDS 2D");
            DDS d=new DDS();
            d.width=BitConverter.ToInt32(header,16);
            d.height=BitConverter.ToInt32(header,12);
            int code=BitConverter.ToInt32(header,84);
            long headerSize=128L;
            if (code==0x31545844) { d.block=8; d.dxgiFormat=71; }
            else if (code==0x35545844) { d.block=16; d.dxgiFormat=77; }
            else if (code==0x30315844) // "DX10"
            {
                byte[] dx10=reader.ReadBytes(20);
                if (dx10.Length!=20) throw new InvalidDataException("DDS DX10");
                int fmt=BitConverter.ToInt32(dx10,0);
                int dim=BitConverter.ToInt32(dx10,4);
                int arr=BitConverter.ToInt32(dx10,12);
                if (dim!=3 || arr<1) throw new InvalidDataException("DDS DX10 2D");
                d.dxgiFormat=fmt;
                if (fmt==70 || fmt==71 || fmt==72) d.block=8;
                else if (fmt==76 || fmt==77 || fmt==78 || fmt==97 || fmt==98 || fmt==99) d.block=16;
                headerSize=148L;
            }
            if (d.block==0 || d.width<4 || d.height<4 || d.width>4096 || d.height>4096 ||
                d.width%4!=0 || d.height%4!=0) throw new InvalidDataException("DDS DXT1/5/BC7");
            d.mips=Math.Max(1,BitConverter.ToInt32(header,28));
            int levels=1;
            for(int n=Math.Max(d.width,d.height);n>1;n/=2) levels++;
            if (d.mips!=1 && d.mips!=levels) throw new InvalidDataException("DDS mip chain");
            long bytes=d.mips==1 ? ((long)d.width*d.height/16L)*d.block : Bytes(d.width,d.height,d.block);
            if (bytes!=stream.Length-headerSize || bytes>limit) throw new InvalidDataException("DDS size/budget");
            d.data=reader.ReadBytes((int)bytes);
            if (d.data.Length!=bytes) throw new EndOfStreamException();
            return d;
        }
    }

    // Do not overwrite a new skin installed after our substitution.
    public delegate T Getter<M,T>(M m);
    public delegate void Setter<M,T>(M m,T t);
    public static void Restore<M,T>(Dictionary<M,T> originals, Dictionary<M,T> installed,
        Getter<M,T> get, Setter<M,T> set)
    {
        foreach (var pair in originals)
            if (Object.ReferenceEquals(get(pair.Key),installed[pair.Key])) set(pair.Key,pair.Value);
        originals.Clear(); installed.Clear();
    }
}
