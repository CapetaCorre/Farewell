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

    // Percorrer os ~10 mil blocos de uma vez travava o quadro por varios ms a cada 2 s. Agora anda um
    // pedaco por chamada (4 por segundo) e usa o maior bloco livre da ultima volta completa.
    const int RegionsPerStep = 1500;
    const ulong FirstAddress = 0x10000UL, LastAddress = 0xFFFF0000UL;
    static readonly IntPtr mbiLength = new IntPtr(Marshal.SizeOf(typeof(MEMORY_BASIC_INFORMATION)));
    ulong walkAddress = FirstAddress, walkLargest;
    float largestFreeMB;

    public VasSnapshot Last { get; private set; }

    // Uso total, sem percorrer a memoria: uma chamada so.
    public static VasSnapshot SampleUsage()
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

        if (snap.Is64Bit) snap.LargestFreeBlockMB = snap.AvailVirtualMB;
        return snap;
    }

    // Leitura completa na hora. Custa varios ms: so fora da partida ou nas pontas do teste F8.
    public static VasSnapshot Sample()
    {
        VasSnapshot snap = SampleUsage();
        if (snap.Is64Bit) return snap;
        try
        {
            ulong address = FirstAddress, largest = 0UL;
            Walk(ref address, ref largest, 32768);
            snap.LargestFreeBlockMB = largest * InvMB;
        }
        catch
        {
            snap.LargestFreeBlockMB = snap.AvailVirtualMB;
        }
        return snap;
    }

    // Verdadeiro quando chegou ao fim da memoria.
    static bool Walk(ref ulong address, ref ulong largest, int regions)
    {
        for (int i = 0; i < regions; i++)
        {
            if (address >= LastAddress) return true;
            MEMORY_BASIC_INFORMATION mbi;
            if (VirtualQuery(new IntPtr(unchecked((int)address)), out mbi, mbiLength) == IntPtr.Zero) return true;
            ulong size = (ulong)(uint)mbi.RegionSize.ToInt32();
            if (size == 0UL) return true;
            if (mbi.State == MEM_FREE && size > largest) largest = size;
            address += size;
        }
        return address >= LastAddress;
    }

    void StepWalk()
    {
        try
        {
            if (!Walk(ref walkAddress, ref walkLargest, RegionsPerStep)) return;
            if (walkLargest > 0UL) largestFreeMB = walkLargest * InvMB;
        }
        catch { largestFreeMB = 0f; }
        walkAddress = FirstAddress;
        walkLargest = 0UL;
    }

    public delegate void TrimAction();

    public void Tick(float now, TrimAction trimWarn, TrimAction trimCritical)
    {
        if (IntPtr.Size == 4) StepWalk();
        if (now < nextSampleTime) return;
        nextSampleTime = now + 2.0f;

        VasSnapshot snap = SampleUsage();
        if (!snap.Is64Bit) snap.LargestFreeBlockMB = largestFreeMB; // 0 = primeira volta ainda em andamento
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
