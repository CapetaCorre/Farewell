using System;
using System.IO;

/// <summary>
/// Bytecode dos shaders guardado em disco. Compilar o Farewell.hlsl leva segundos e acontecia de novo
/// a cada abertura do jogo, travando a primeira entrada no mapa. A chave muda junto com o arquivo .hlsl.
/// </summary>
internal static class ShaderCache
{
    const uint Magic = 0x31435746; // "FWC1"
    const int HeaderSize = 16;

    // .../rwby-ge_Data/Plugins/Farewell.hlsl -> .../rwby-ge_Data/Farewell/ShaderCache
    public static string FolderFor(string hlslPath)
    {
        try
        {
            string plugins = Path.GetDirectoryName(hlslPath);
            string data = string.IsNullOrEmpty(plugins) ? null : Path.GetDirectoryName(plugins);
            return string.IsNullOrEmpty(data) ? null : Path.Combine(Path.Combine(data, "Farewell"), "ShaderCache");
        }
        catch { return null; }
    }

    static ulong Hash(byte[] data, int start, int count)
    {
        ulong h = 14695981039346656037UL;
        for (int i = start; i < start + count; i++) h = (h ^ data[i]) * 1099511628211UL;
        return h;
    }

    public static string KeyOf(byte[] source, uint flags)
    {
        return Hash(source, 0, source.Length).ToString("x16") + "-" + source.Length.ToString("x") + "-" + flags.ToString("x");
    }

    static string FileFor(string folder, string key, string entry)
    {
        return Path.Combine(folder, key + "-" + entry + ".cso");
    }

    // Nulo quando nao existe ou o arquivo esta cortado/estragado.
    public static byte[] Load(string folder, string key, string entry)
    {
        if (string.IsNullOrEmpty(folder) || string.IsNullOrEmpty(key)) return null;
        try
        {
            string path = FileFor(folder, key, entry);
            if (!File.Exists(path)) return null;
            byte[] raw = File.ReadAllBytes(path);
            if (raw.Length <= HeaderSize || BitConverter.ToUInt32(raw, 0) != Magic) return null;
            int size = BitConverter.ToInt32(raw, 4);
            if (size != raw.Length - HeaderSize || BitConverter.ToUInt64(raw, 8) != Hash(raw, HeaderSize, size)) return null;
            byte[] code = new byte[size];
            Buffer.BlockCopy(raw, HeaderSize, code, 0, size);
            return code;
        }
        catch { return null; }
    }

    public static void Save(string folder, string key, string entry, byte[] code)
    {
        if (string.IsNullOrEmpty(folder) || string.IsNullOrEmpty(key) || code == null || code.Length == 0) return;
        string tmp = null;
        try
        {
            Directory.CreateDirectory(folder);
            byte[] raw = new byte[HeaderSize + code.Length];
            Buffer.BlockCopy(BitConverter.GetBytes(Magic), 0, raw, 0, 4);
            Buffer.BlockCopy(BitConverter.GetBytes(code.Length), 0, raw, 4, 4);
            Buffer.BlockCopy(BitConverter.GetBytes(Hash(code, 0, code.Length)), 0, raw, 8, 8);
            Buffer.BlockCopy(code, 0, raw, HeaderSize, code.Length);
            string path = FileFor(folder, key, entry);
            tmp = path + ".tmp";
            File.WriteAllBytes(tmp, raw);
            if (File.Exists(path)) File.Delete(path);
            File.Move(tmp, path);
        }
        catch
        {
            try { if (tmp != null && File.Exists(tmp)) File.Delete(tmp); } catch { }
        }
    }

    // Apaga o que sobrou de outras versoes do .hlsl. Com chave nula apaga tudo.
    public static void Purge(string folder, string keepKey)
    {
        if (string.IsNullOrEmpty(folder)) return;
        try
        {
            if (!Directory.Exists(folder)) return;
            foreach (string f in Directory.GetFiles(folder, "*.cso"))
            {
                if (!string.IsNullOrEmpty(keepKey) && Path.GetFileName(f).StartsWith(keepKey + "-", StringComparison.Ordinal)) continue;
                try { File.Delete(f); } catch { }
            }
        }
        catch { }
    }
}
