using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace FarewellImporter
{
    internal static class Game
    {
        public static bool Valid(string dir)
        {
            return !string.IsNullOrEmpty(dir) && Directory.Exists(Path.Combine(dir, "rwby-ge_Data"));
        }

        public static string SkinsDir(string game) { return Path.Combine(Path.Combine(Path.Combine(game, "rwby-ge_Data"), "Farewell"), "Skins"); }

        /// Procura o jogo nas bibliotecas da Steam.
        public static string Find()
        {
            var roots = new List<string>();
            if (!OperatingSystem.IsWindows()) return null;
            try
            {
                foreach (string key in new[] { @"HKEY_CURRENT_USER\Software\Valve\Steam", @"HKEY_LOCAL_MACHINE\SOFTWARE\WOW6432Node\Valve\Steam" })
                    foreach (string val in new[] { "SteamPath", "InstallPath" })
                    {
                        string s = Registry.GetValue(key, val, null) as string;
                        if (!string.IsNullOrEmpty(s)) roots.Add(s.Replace('/', Path.DirectorySeparatorChar));
                    }
                foreach (string r in roots.ToArray())
                {
                    string vdf = Path.Combine(Path.Combine(r, "steamapps"), "libraryfolders.vdf");
                    if (!File.Exists(vdf)) continue;
                    foreach (Match m in Regex.Matches(File.ReadAllText(vdf), "\"(?:path|\\d+)\"\\s+\"([^\"]+)\"")) roots.Add(m.Groups[1].Value.Replace(@"\\", @"\"));
                }
                foreach (string r in roots)
                {
                    string g = Path.Combine(Path.Combine(Path.Combine(r, "steamapps"), "common"), "RWBY_GE");
                    if (Valid(g)) return g;
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            catch (System.Security.SecurityException) { }
            catch (ArgumentException) { }
            return null;
        }

        /// Converte numa pasta provisoria e so troca quando tudo deu certo. A skin antiga vai para _antigas.
        public static Result Install(Options o, string game, bool replace)
        {
            if (!Valid(game)) throw new ImportException("Esta não é a pasta do RWBY: Grimm Eclipse: " + game);
            string skins = SkinsDir(game);
            string id = Converter.SkinId(string.IsNullOrWhiteSpace(o.Name) ? Path.GetFileNameWithoutExtension(o.Input) : o.Name.Trim());
            string target = Path.Combine(skins, id);
            if (Directory.Exists(target) && !replace) throw new ImportException("Já existe uma skin chamada '" + id + "'. Escolha outro nome ou confirme a troca.");
            // O jogo ignora pastas que comecam com _
            string temp = Path.Combine(skins, "_importando_" + Guid.NewGuid().ToString("N").Substring(0, 8));
            Directory.CreateDirectory(temp);
            try
            {
                Result r = Converter.Run(o, temp);
                if (Directory.Exists(target))
                {
                    string anims = Path.Combine(target, "anims.ini");
                    if (File.Exists(anims)) File.Copy(anims, Path.Combine(r.Folder, "anims.ini"));
                    string old = Path.Combine(skins, "_antigas");
                    Directory.CreateDirectory(old);
                    string backup = Path.Combine(old, id + "_" + DateTime.Now.ToString("yyyyMMdd_HHmmss"));
                    Directory.Move(target, backup);
                    try { Directory.Move(r.Folder, target); }
                    catch { Directory.Move(backup, target); throw; }
                }
                else Directory.Move(r.Folder, target);
                r.Folder = target;
                return r;
            }
            finally { try { Directory.Delete(temp, true); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
        }
    }

    internal static class Cli
    {
        public const string Version = "0.3.0";

        public const string Usage =
            "Farewell Importer " + Version + "\n\n" +
            "FarewellImporter.exe                       abre a janela\n" +
            "FarewellImporter.exe <modelo>              abre a janela com o modelo\n" +
            "FarewellImporter.exe <modelo> --out <pasta>    converte para uma pasta\n" +
            "FarewellImporter.exe <modelo> --install [--game <pasta do jogo>] [--replace]\n\n" +
            "  --name <nome>            nome da skin\n" +
            "  --character <nome>       Any, Ruby, Weiss, Blake, Yang, Jaune, Nora, Pyrrha ou Ren\n" +
            "  --mode <modo>            auto, rigged, unrigged ou static\n" +
            "  --height <metros>        altura final (padrão: a da personagem)\n" +
            "  --yaw <graus>            gira o modelo, por exemplo 180\n" +
            "  --bone-map <json>        {\"head\": \"NomeDoOsso\", ...}\n" +
            "  --hide-weapon            esconde a arma original\n" +
            "  --max-texture <n>        lado máximo das texturas: 512, 1024 ou 2048 (padrão)\n" +
            "  --max-triangles <n>      reduz a malha até perto deste número\n" +
            "  --remove-materials <a,b> tira estas partes da skin\n" +
            "  --weapon-materials <a,b> partes da arma do modelo; cria também a versão sem arma\n" +
            "  --held-weapon            separa a arma soldada na mão e cria a versão sem arma\n" +
            "  --weapon-for <nome>      só esta personagem usa a arma do modelo\n" +
            "  --mirror                 troca os lados, para a arma cair na outra mão\n" +
            "  --list-bones             só lista os ossos do modelo\n" +
            "  --list-materials         só lista os materiais do modelo";

        public static int Run(string[] args)
        {
            try { return Command(args); }
            catch (ImportException e) { Console.Error.WriteLine("ERRO: " + e.Message); return 1; }
            catch (IOException e) { Console.Error.WriteLine("ERRO: " + e.Message); return 1; }
            catch (UnauthorizedAccessException e) { Console.Error.WriteLine("ERRO: " + e.Message); return 1; }
            catch (OutOfMemoryException) { Console.Error.WriteLine("ERRO: Faltou memória para este modelo. Reduza a malha ou as texturas."); return 1; }
        }

        static int Command(string[] args)
        {
            var o = new Options();
            string outDir = null, game = null;
            bool install = false, replace = false, list = false, listMaterials = false;
            for (int i = 0; i < args.Length; i++)
            {
                string a = args[i];
                Func<string> next = () => { if (++i >= args.Length) throw new ImportException("Falta o valor de " + a); return args[i]; };
                switch (a)
                {
                    case "--out": outDir = next(); break;
                    case "--install": install = true; break;
                    case "--game": game = next(); break;
                    case "--replace": replace = true; break;
                    case "--name": o.Name = next(); break;
                    case "--character": o.Character = next(); break;
                    case "--mode": o.Mode = next(); if (Array.IndexOf(new[] { "auto", "rigged", "unrigged", "static" }, o.Mode) < 0) throw new ImportException("Modo desconhecido: " + o.Mode); break;
                    case "--height": o.Height = Files.Num(next()); if (!(o.Height > 0 && o.Height <= 20)) throw new ImportException("A altura precisa ficar entre 0 e 20 metros."); break;
                    case "--yaw": o.Yaw = Files.Num(next()); break;
                    case "--hide-weapon": o.HideWeapon = true; break;
                    case "--held-weapon": o.HeldWeapon = true; break;
                    case "--mirror": o.Mirror = true; break;
                    case "--weapon-for":
                        string who = next(); o.WeaponFor = Array.Find(Converter.Characters, c => c.Equals(who, StringComparison.OrdinalIgnoreCase)) ?? throw new ImportException("Personagem desconhecida: " + who); break;
                    case "--list-bones": list = true; break;
                    case "--list-materials": listMaterials = true; break;
                    case "--max-texture": o.MaxTexture = (int)Files.Num(next()); if (o.MaxTexture != 512 && o.MaxTexture != 1024 && o.MaxTexture != 2048) throw new ImportException("Use 512, 1024 ou 2048 em --max-texture."); break;
                    case "--max-triangles": o.MaxTriangles = (int)Files.Num(next()); if (o.MaxTriangles < 500) throw new ImportException("Use pelo menos 500 em --max-triangles."); break;
                    case "--remove-materials": o.RemoveMaterials.AddRange(next().Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)); break;
                    case "--weapon-materials": o.WeaponMaterials.AddRange(next().Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)); break;
                    case "--bone-map":
                        try { o.BoneMap = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(next())); }
                        catch (JsonException) { throw new ImportException("O mapa de ossos não é um JSON válido."); }
                        break;
                    case "--help": case "-h": case "/?": Console.WriteLine(Usage); return 0;
                    default:
                        if (a.StartsWith("--") || o.Input != null) throw new ImportException("Opção desconhecida: " + a + "\n\n" + Usage);
                        o.Input = a; break;
                }
            }
            if (o.Input == null) throw new ImportException("Falta o arquivo do modelo.\n\n" + Usage);
            if (list)
            {
                foreach (Bone b in ModelLoader.Load(o.Input).Bones) Console.WriteLine(b.Name);
                return 0;
            }
            if (listMaterials)
            {
                Model m = ModelLoader.Load(o.Input);
                for (int i = 0; i < m.Materials.Count; i++)
                {
                    int n = 0;
                    foreach (int t in m.TriMaterial) if (t == i) n++;
                    if (n > 0) Console.WriteLine(m.Materials[i].Name + " (" + n + " triângulos)");
                }
                return 0;
            }
            Result r;
            if (install) r = Game.Install(o, game ?? Game.Find() ?? "(não encontrada, use --game)", replace);
            else
            {
                if (outDir == null) throw new ImportException("Use --out <pasta> ou --install.");
                if (Directory.Exists(Path.Combine(outDir, Converter.SkinId(string.IsNullOrWhiteSpace(o.Name) ? Path.GetFileNameWithoutExtension(o.Input) : o.Name.Trim()))) && !replace)
                    throw new ImportException("A pasta de saída já tem esta skin. Use --replace para regravar.");
                r = Converter.Run(o, outDir);
            }
            Console.WriteLine(Summary(r));
            return 0;
        }

        public static string Summary(Result r)
        {
            var sb = new StringBuilder();
            int found = 0;
            foreach (string b in r.Bones) if (b != null) found++;
            sb.AppendLine("Skin: " + r.SkinId + " (" + r.Vertices + " vértices, " + r.Triangles + " triângulos, " + r.Textures + " texturas)");
            if (r.Mode == "static") sb.AppendLine("Ossos: nenhum. O modelo fica parado, sem animação.");
            else if (found > 0) sb.AppendLine("Ossos: " + found + " de " + Slots.Count + " encontrados por " + r.Method);
            else sb.AppendLine("Ossos: " + Slots.Count + " " + r.Method);
            for (int i = 0; i < Slots.Count && found > 0; i++) sb.AppendLine("  " + Slots.Friendly[i] + ": " + (r.Bones[i] ?? "(estimado)"));
            foreach (string w in r.Warnings) sb.AppendLine("AVISO: " + w);
            sb.Append("Pasta: " + r.Folder);
            return sb.ToString();
        }
    }
}
