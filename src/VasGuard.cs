using System;
using System.Runtime.InteropServices;
using UnityEngine;

// Monitor de espaco de enderecamento virtual (VAS) 32-bit com VirtualQuery.
// No DXVK 32-bit + ReBAR, o processo falha se o maior bloco livre contiguo cair abaixo de 32 MiB,
// mesmo com centenas de MiB livres no total.
internal sealed class VasGuard
{
    public struct VasSnapshot
    {
        public float TotalVirtualMB;
        public float AvailVirtualMB;
        public float UsedVirtualMB;
        public float LargestFreeBlockMB;
        public bool Is64Bit;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct MEMORYSTATUSEX
    {
        public uint dwLength;
        public uint dwMemoryLoad;
        public ulong ullTotalPhys;
        public ulong ullAvailPhys;
        public ulong ullTotalPageFile;
        public ulong ullAvailPageFile;
        public ulong ullTotalVirtual;
        public ulong ullAvailVirtual;
        public ulong ullAvailExtendedVirtual;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct MEMORY_BASIC_INFORMATION
    {
        public IntPtr BaseAddress;
        public IntPtr AllocationBase;
        public uint AllocationProtect;
        public IntPtr RegionSize;
        public uint State;
        public uint Protect;
        public uint Type;
    }

    const uint MEM_FREE = 0x10000;
    const float InvMB = 1.0f / (1024.0f * 1024.0f);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX lpBuffer);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern IntPtr VirtualQuery(IntPtr lpAddress, out MEMORY_BASIC_INFORMATION lpBuffer, IntPtr dwLength);

    float nextSampleTime;
    float nextWarnTime;
    float nextCriticalTime;

    public VasSnapshot Last { get; private set; }

    public static VasSnapshot Sample()
    {
        VasSnapshot snap = new VasSnapshot();
        snap.Is64Bit = (IntPtr.Size == 8);

        try
        {
            MEMORYSTATUSEX ms = new MEMORYSTATUSEX();
            ms.dwLength = (uint)Marshal.SizeOf(typeof(MEMORYSTATUSEX));
            if (GlobalMemoryStatusEx(ref ms))
            {
                snap.TotalVirtualMB = ms.ullTotalVirtual * InvMB;
                snap.AvailVirtualMB = ms.ullAvailVirtual * InvMB;
                snap.UsedVirtualMB = (ms.ullTotalVirtual > ms.ullAvailVirtual ? (ms.ullTotalVirtual - ms.ullAvailVirtual) : 0UL) * InvMB;
            }
        }
        catch { }

        if (snap.Is64Bit)
        {
            snap.LargestFreeBlockMB = snap.AvailVirtualMB;
            return snap;
        }

        try
        {
            ulong addr = 0x10000UL;
            ulong maxAddr = 0xFFFF0000UL;
            ulong largestFree = 0UL;
            int mbiSize = Marshal.SizeOf(typeof(MEMORY_BASIC_INFORMATION));
            IntPtr mbiLen = new IntPtr(mbiSize);
            int iter = 0;

            while (addr < maxAddr && iter < 32768)
            {
                iter++;
                MEMORY_BASIC_INFORMATION mbi;
                IntPtr ret = VirtualQuery(new IntPtr(unchecked((int)addr)), out mbi, mbiLen);
                if (ret == IntPtr.Zero) break;

                ulong regionSize = (ulong)(uint)mbi.RegionSize.ToInt32();
                if (regionSize == 0UL) break;

                if (mbi.State == MEM_FREE && regionSize > largestFree)
                    largestFree = regionSize;

                ulong nextAddr = addr + regionSize;
                if (nextAddr <= addr) break;
                addr = nextAddr;
            }

            snap.LargestFreeBlockMB = largestFree * InvMB;
        }
        catch
        {
            snap.LargestFreeBlockMB = snap.AvailVirtualMB;
        }

        return snap;
    }

    public delegate void TrimAction();

    public void Tick(float now, TrimAction trimWarn, TrimAction trimCritical)
    {
        if (now < nextSampleTime) return;
        nextSampleTime = now + 2.0f;

        VasSnapshot snap = Sample();
        Last = snap;

        if (snap.Is64Bit) return;

        if (snap.UsedVirtualMB >= 3350f || (snap.LargestFreeBlockMB > 0f && snap.LargestFreeBlockMB < 64f))
        {
            if (now >= nextCriticalTime)
            {
                nextCriticalTime = now + 10.0f;
                nextWarnTime = now + 15.0f;
                Debug.LogWarning(string.Format(System.Globalization.CultureInfo.InvariantCulture,
                    "[VasGuard] CRITICO VAS 32-bit: uso={0:F0}/{1:F0} MiB | maiorBlocoLivre={2:F1} MiB — limpando caches.",
                    snap.UsedVirtualMB, snap.TotalVirtualMB, snap.LargestFreeBlockMB));
                if (trimCritical != null) trimCritical();
            }
        }
        else if (snap.UsedVirtualMB >= 3000f || (snap.LargestFreeBlockMB > 0f && snap.LargestFreeBlockMB < 128f))
        {
            if (now >= nextWarnTime)
            {
                nextWarnTime = now + 15.0f;
                Debug.LogWarning(string.Format(System.Globalization.CultureInfo.InvariantCulture,
                    "[VasGuard] Pressao VAS 32-bit: uso={0:F0}/{1:F0} MiB | maiorBlocoLivre={2:F1} MiB — reduzindo cache.",
                    snap.UsedVirtualMB, snap.TotalVirtualMB, snap.LargestFreeBlockMB));
                if (trimWarn != null) trimWarn();
            }
        }
    }
}
