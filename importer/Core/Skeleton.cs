using System;
using System.Collections.Generic;
using System.Text;

namespace FarewellImporter
{
    /// Os 19 ossos que o Farewell anima, na ordem dos arquivos de skin.
    internal static class Slots
    {
        public const int Pelvis = 0, Spine = 1, Spine1 = 2, Neck = 3, Head = 4, ArmL = 5, ArmR = 9, LegL = 13, LegR = 16, Count = 19;
        public static readonly string[] Names = {
            "pelvis", "spine", "spine1", "neck", "head",
            "l clavicle", "l upperarm", "l forearm", "l hand", "r clavicle", "r upperarm", "r forearm", "r hand",
            "l thigh", "l calf", "l foot", "r thigh", "r calf", "r foot" };
        public static readonly string[] GameNames = {
            "Pelvis", "Spine", "Spine1", "Neck", "Head",
            "L Clavicle", "L UpperArm", "L Forearm", "L Hand", "R Clavicle", "R UpperArm", "R Forearm", "R Hand",
            "L Thigh", "L Calf", "L Foot", "R Thigh", "R Calf", "R Foot" };
        public static readonly string[] Friendly = {
            "quadril", "coluna", "peito", "pescoço", "cabeça",
            "clavícula esquerda", "braço esquerdo", "antebraço esquerdo", "mão esquerda",
            "clavícula direita", "braço direito", "antebraço direito", "mão direita",
            "coxa esquerda", "canela esquerda", "pé esquerdo", "coxa direita", "canela direita", "pé direito" };
        public static readonly int[] Parent = { -1, 0, 1, 2, 3, 2, 5, 6, 7, 2, 9, 10, 11, 0, 13, 14, 0, 16, 17 };
        public static int IndexOf(string slot) { return Array.IndexOf(Names, slot); }
    }

    internal sealed class Rig
    {
        public readonly V3[] Heads = new V3[Slots.Count];
        public readonly V3[] Tails = new V3[Slots.Count];
        public readonly int[] Source = new int[Slots.Count];   // osso do arquivo, ou -1
        public readonly List<int> Estimated = new List<int>();
        public string Method = "";
        public byte[] Region;   // parte do corpo de cada vertice, so quando os bracos estao colados

        public void ComputeTails()
        {
            double h = Math.Max(.1, (Heads[Slots.Head] - Heads[Slots.LegL + 2]).Length);
            for (int i = 0; i < Slots.Count; i++)
            {
                int child = i == Slots.Pelvis ? Slots.Spine : i == Slots.Spine1 ? Slots.Neck : Array.IndexOf(Slots.Parent, i);
                if (child > 0) { Tails[i] = Heads[child]; continue; }
                if (i == Slots.Head) Tails[i] = Heads[i] + new V3(0, h * .16, 0);
                else if (i == Slots.LegL + 2 || i == Slots.LegR + 2) Tails[i] = Heads[i] + new V3(0, -h * .04, h * .1);
                else Tails[i] = Heads[i] + (Heads[i] - Heads[Slots.Parent[i]]).Normalized * (h * .08);
            }
        }
    }

    internal static class BoneMapper
    {
        // Nome sem lado, sem prefixo e sem numero -> slot sem lado
        static readonly Dictionary<string, string> Central = new Dictionary<string, string> {
            {"pelvis","pelvis"},{"hips","pelvis"},{"hip","pelvis"},{"cog","pelvis"},{"下半身","pelvis"},
            {"spine","spine"},{"abdomen","spine"},{"waist","spine"},{"torso","spine"},{"上半身","spine"},
            {"chest","spine1"},{"upperchest","spine1"},{"thorax","spine1"},{"ribcage","spine1"},{"上半身2","spine1"},{"上半身２","spine1"},
            {"neck","neck"},{"necklower","neck"},{"首","neck"},{"head","head"},{"頭","head"} };
        static readonly Dictionary<string, string> Sided = new Dictionary<string, string> {
            {"clavicle","clavicle"},{"shoulder","clavicle"},{"collar","clavicle"},{"collarbone","clavicle"},{"肩","clavicle"},
            {"upperarm","upperarm"},{"uparm","upperarm"},{"arm","upperarm"},{"shldr","upperarm"},{"shldrbend","upperarm"},{"bicep","upperarm"},{"腕","upperarm"},
            {"forearm","forearm"},{"lowerarm","forearm"},{"lowarm","forearm"},{"forearmbend","forearm"},{"elbow","forearm"},{"ひじ","forearm"},{"ヒジ","forearm"},{"肘","forearm"},
            {"hand","hand"},{"wrist","hand"},{"手首","hand"},
            {"thigh","thigh"},{"upleg","thigh"},{"upperleg","thigh"},{"thighbend","thigh"},{"hip","thigh"},{"足","thigh"},
            {"calf","calf"},{"shin","calf"},{"lowerleg","calf"},{"lowleg","calf"},{"knee","calf"},{"leg","calf"},{"ひざ","calf"},{"ヒザ","calf"},{"膝","calf"},
            {"foot","foot"},{"ankle","foot"},{"足首","foot"} };
        // Ossos D do MMD: carregam os pesos das pernas, mas ficam fora da hierarquia delas
        static readonly Dictionary<string, string> WeightOnly = new Dictionary<string, string> {
            {"足D","thigh"},{"ひざD","calf"},{"足首D","foot"},{"足先EX","foot"} };
        static readonly HashSet<string> SkipTokens = new HashSet<string> { "ik", "pole", "target", "nub", "roll", "pad", "ctrl", "control", "mch", "org", "end", "helper", "weapon", "tweak", "fk" };
        static readonly string[] SkipParts = { "twist", "skirt", "hair", "ribbon", "sash", "cape", "buffbone", "捩", "ＩＫ", "IK", "breast", "tail", "sleeve" };

        /// Slot sugerido pelo nome. exact = o nome inteiro bateu, sem sobrar palavra desconhecida.
        public static int SlotFromName(string raw, out bool exact, out bool weightOnly)
        {
            exact = weightOnly = false;
            string s = raw ?? "";
            int colon = s.LastIndexOf(':');
            if (colon >= 0) s = s.Substring(colon + 1);
            string side = null;
            if (s.StartsWith("左")) { side = "l"; s = s.Substring(1); }
            else if (s.StartsWith("右")) { side = "r"; s = s.Substring(1); }
            string slot;
            if (side != null && WeightOnly.TryGetValue(s, out slot)) { weightOnly = true; return Slots.IndexOf(side + " " + slot); }
            foreach (string part in SkipParts)
                if (s.IndexOf(part, part == "IK" ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase) >= 0 && !(part == "IK" && s != s.ToUpperInvariant() && !s.EndsWith("IK"))) return -1;

            List<string> tokens = Tokens(s);
            for (int i = tokens.Count - 1; i >= 0; i--)
            {
                string t = tokens[i];
                if (SkipTokens.Contains(t)) return -1;
                string sd = t == "l" || t == "left" ? "l" : t == "r" || t == "right" ? "r" : null;
                if (sd != null) { if (side == null) side = sd; tokens.RemoveAt(i); }
            }
            while (tokens.Count > 1 && IsNumber(tokens[tokens.Count - 1])) tokens.RemoveAt(tokens.Count - 1);
            if (tokens.Count == 0) return -1;

            for (int start = 0; start < tokens.Count; start++)
            {
                string core = string.Concat(tokens.GetRange(start, tokens.Count - start).ToArray());
                string found = null;
                if (side != null && Sided.TryGetValue(core, out slot)) found = side + " " + slot;
                else if (side == null && Central.TryGetValue(core, out slot)) found = slot;
                if (found == null) continue;
                exact = start == 0 || Prefixes(tokens, start);
                return Slots.IndexOf(found);
            }
            return -1;
        }

        static readonly HashSet<string> KnownPrefix = new HashSet<string> { "def", "mixamorig", "j", "bip", "bip001", "bip01", "b", "c", "cc", "base", "valvebiped", "valve", "biped", "armature", "bone", "jnt", "joint" };
        static bool Prefixes(List<string> t, int n)
        {
            for (int i = 0; i < n; i++) if (!KnownPrefix.Contains(t[i]) && !IsNumber(t[i])) return false;
            return true;
        }
        static bool IsNumber(string s) { foreach (char c in s) if (!char.IsDigit(c)) return false; return s.Length > 0; }

        /// "LeftUpLeg" e "upper_leg.L" viram listas de palavras; numero no fim vira palavra propria.
        static List<string> Tokens(string s)
        {
            var r = new List<string>();
            var cur = new StringBuilder();
            char prev = ' ';
            foreach (char c in s)
            {
                bool sep = c == ' ' || c == '_' || c == '.' || c == '-' || c == '\u3000' || c == '|';
                bool cut = cur.Length > 0 && ((char.IsUpper(c) && char.IsLower(prev)) || (IsAsciiDigit(c) && char.IsLetter(prev) && prev < 128) || (char.IsLetter(c) && c < 128 && IsAsciiDigit(prev)));
                if ((sep || cut) && cur.Length > 0) { r.Add(cur.ToString().ToLowerInvariant()); cur.Length = 0; }
                if (!sep) cur.Append(c);
                prev = c;
            }
            if (cur.Length > 0) r.Add(cur.ToString().ToLowerInvariant());
            return r;
        }
        static bool IsAsciiDigit(char c) { return c >= '0' && c <= '9'; }

        /// Liga os ossos do arquivo aos 19 do jogo. Devolve null se nao houver um humanoide reconhecivel.
        public static Rig Map(Model m, IDictionary<string, string> manual, out int[] boneToSlot)
        {
            int n = m.Bones.Count;
            boneToSlot = null;
            int[] byName = Fill();
            var weightOnly = new Dictionary<int, int>();
            var exactOf = new bool[Slots.Count];
            int[] depth = Depths(m);
            for (int i = 0; i < n; i++)
            {
                bool exact, wo;
                int s = SlotFromName(m.Bones[i].Name, out exact, out wo);
                if (s < 0) continue;
                if (wo) { weightOnly[i] = s; continue; }
                int old = byName[s];
                if (old >= 0 && (exactOf[s] && !exact || exactOf[s] == exact && depth[old] <= depth[i])) continue;
                byName[s] = i; exactOf[s] = exact;
            }
            foreach (int arm in new[] { Slots.ArmL, Slots.ArmR }) ShoulderAsArm(m, byName, arm);
            var fixedSlots = new HashSet<int>();
            for (int i = 0; i < n; i++)
                if (m.Bones[i].Slot != null) { int s = Slots.IndexOf(m.Bones[i].Slot); byName[s] = i; fixedSlots.Add(s); }
            if (manual != null)
                foreach (KeyValuePair<string, string> kv in manual)
                {
                    int s = Slots.IndexOf(kv.Key.Trim().ToLowerInvariant());
                    if (s < 0) throw new ImportException("Osso desconhecido no mapa: " + kv.Key);
                    int b = m.Bones.FindIndex(x => x.Name == kv.Value);
                    if (b < 0) throw new ImportException("O modelo não tem o osso '" + kv.Value + "', citado no mapa.");
                    byName[s] = b; fixedSlots.Add(s);
                }

            int[] shape = ByShape(m, depth, byName[Slots.ArmL + 3], byName[Slots.ArmR + 3]);
            var map = (int[])byName.Clone();
            bool usedShape = false;
            usedShape |= Group(m, map, shape, fixedSlots, new[] { Slots.LegL, Slots.LegL + 1, Slots.LegL + 2 }, 0);
            usedShape |= Group(m, map, shape, fixedSlots, new[] { Slots.LegR, Slots.LegR + 1, Slots.LegR + 2 }, 0);
            usedShape |= Group(m, map, shape, fixedSlots, new[] { Slots.ArmL, Slots.ArmL + 1, Slots.ArmL + 2, Slots.ArmL + 3 }, 1);
            usedShape |= Group(m, map, shape, fixedSlots, new[] { Slots.ArmR, Slots.ArmR + 1, Slots.ArmR + 2, Slots.ArmR + 3 }, 1);
            usedShape |= Torso(m, map, shape, fixedSlots);

            foreach (int s in new[] { Slots.Pelvis, Slots.Head, Slots.ArmL + 1, Slots.ArmL + 2, Slots.ArmR + 1, Slots.ArmR + 2, Slots.LegL, Slots.LegL + 1, Slots.LegR, Slots.LegR + 1 })
                if (map[s] < 0) return null;
            var seen = new HashSet<int>();
            foreach (int b in map) if (b >= 0 && !seen.Add(b)) return null;

            var rig = new Rig { Method = fixedSlots.Count >= 15 ? "mapa do arquivo" : usedShape ? "nome e formato do esqueleto" : "nome dos ossos" };
            for (int s = 0; s < Slots.Count; s++) { rig.Source[s] = map[s]; if (map[s] >= 0) rig.Heads[s] = m.Bones[map[s]].Head; }
            Estimate(rig);

            // Cada osso sem slot entrega o peso ao ancestral mais proximo que tem um
            boneToSlot = new int[n];
            var slotOf = new Dictionary<int, int>(weightOnly);
            for (int s = 0; s < Slots.Count; s++) if (map[s] >= 0) slotOf[map[s]] = s;
            for (int i = 0; i < n; i++)
            {
                int s = Slots.Pelvis, hops = 0;
                bool wing = false;
                for (int b = i; b >= 0 && hops++ <= n; b = m.Bones[b].Parent)
                    if (slotOf.TryGetValue(b, out s)) break;
                    else { s = Slots.Pelvis; wing |= m.Bones[b].Name != null && Tokens(m.Bones[b].Name).Contains("wing"); }
                // Asa presa ao braco segue o ombro: comprida, ela varreria o ar a cada balanco
                if (wing && (s == Slots.ArmL + 1 || s == Slots.ArmR + 1)) s = map[s - 1] >= 0 ? s - 1 : Slots.Spine1;
                boneToSlot[i] = s;
            }
            return rig;
        }

        static int[] Fill() { var r = new int[Slots.Count]; for (int i = 0; i < r.Length; i++) r[i] = -1; return r; }

        static int[] Depths(Model m)
        {
            var d = new int[m.Bones.Count];
            for (int i = 0; i < d.Length; i++)
                for (int b = m.Bones[i].Parent; b >= 0; b = m.Bones[b].Parent)
                    if (++d[i] > d.Length) throw new ImportException("O esqueleto do arquivo tem um ciclo.");
            return d;
        }

        static bool Above(Model m, int up, int down)
        {
            for (int b = m.Bones[down].Parent; b >= 0; b = m.Bones[b].Parent) if (b == up) return true;
            return false;
        }

        /// "Clavicle, Shoulder, Elbow, Hand" (League of Legends e outros): ali o Shoulder e o braco, nao a clavicula.
        static void ShoulderAsArm(Model m, int[] map, int arm)
        {
            if (map[arm] < 0 || map[arm + 1] >= 0 || map[arm + 2] < 0) return;
            for (int b = m.Bones[map[arm + 2]].Parent; b >= 0 && b != map[arm]; b = m.Bones[b].Parent)
            {
                bool exact, wo;
                if (SlotFromName(m.Bones[b].Name, out exact, out wo) != arm || !Above(m, map[arm], b)) continue;
                map[arm + 1] = b;
                return;
            }
        }

        /// Usa o formato do esqueleto quando os nomes de um membro faltam ou estao fora de ordem.
        static bool Group(Model m, int[] map, int[] shape, HashSet<int> locked, int[] g, int optional)
        {
            foreach (int s in g) if (locked.Contains(s)) return false;
            bool ok = true;
            for (int i = optional; i < g.Length; i++) if (map[g[i]] < 0) ok = false;
            for (int i = 0; ok && i + 1 < g.Length; i++)
                if (map[g[i]] >= 0 && !Above(m, map[g[i]], map[g[i + 1]])) { if (i < optional) map[g[i]] = -1; else ok = false; }
            if (ok) return false;
            for (int i = optional; i < g.Length - 1; i++) if (shape[g[i]] < 0) return false;
            foreach (int s in g) map[s] = shape[s];
            return true;
        }

        static bool Torso(Model m, int[] map, int[] shape, HashSet<int> locked)
        {
            bool used = false;
            foreach (int s in new[] { Slots.Pelvis, Slots.Neck, Slots.Head })
            {
                if (locked.Contains(s) || shape[s] < 0) continue;
                bool bad = map[s] < 0;
                if (s == Slots.Pelvis && !bad && map[Slots.LegL] >= 0 && map[Slots.ArmL + 1] >= 0)
                    bad = !Above(m, map[s], map[Slots.LegL]) && !Above(m, map[s], map[Slots.ArmL + 1]);
                if (!bad) continue;
                for (int k = Slots.Spine; k <= Slots.Spine1; k++) if (map[k] == shape[s] && !locked.Contains(k)) map[k] = -1;
                map[s] = shape[s];
                used = true;
            }
            if (map[Slots.Neck] >= 0 && map[Slots.Neck] == map[Slots.Head]) map[Slots.Neck] = -1;

            // Coluna: o que ha entre o quadril e os bracos. O primeiro e a coluna; o ultimo, o peito
            if (locked.Contains(Slots.Spine) || locked.Contains(Slots.Spine1) || map[Slots.ArmL + 1] < 0) return used;
            int top = map[Slots.ArmL] >= 0 ? map[Slots.ArmL] : map[Slots.ArmL + 1];
            var chain = new List<int>();
            for (int b = m.Bones[top].Parent; b >= 0 && b != map[Slots.Pelvis]; b = m.Bones[b].Parent)
                // No 3ds Max (Biped) as claviculas nascem do pescoco, que nao pode virar tambem o peito
                if (b == map[Slots.Neck] || b == map[Slots.Head]) continue;
                else if (Above(m, b, map[Slots.ArmR + 1] >= 0 ? map[Slots.ArmR + 1] : top) && !Above(m, b, map[Slots.LegL] >= 0 ? map[Slots.LegL] : top)) chain.Add(b);
                else if (chain.Count > 0) break;
            if (chain.Count == 0) return used;
            map[Slots.Spine1] = chain[0];
            map[Slots.Spine] = chain.Count > 1 ? chain[chain.Count - 1] : -1;
            return used;
        }

        /// Reconhece o humanoide so pela posicao e pela hierarquia: dois pes, duas maos e uma cabeca.
        static int[] ByShape(Model m, int[] depth, int namedHandL, int namedHandR)
        {
            int[] r = Fill();
            int n = m.Bones.Count;
            if (n < 12) return r;
            // Fica so com os ossos que mexem a malha e os que estao acima deles
            var live = new bool[n];
            for (int i = 0; i < n; i++) if (m.Bones[i].Used) for (int b = i; b >= 0 && !live[b]; b = m.Bones[b].Parent) live[b] = true;
            double lo = 1e30, hi = -1e30, xl = 1e30, xh = -1e30;
            for (int i = 0; i < n; i++)
            {
                if (!m.Bones[i].Used) continue;
                V3 p = m.Bones[i].Head;
                lo = Math.Min(lo, p.Y); hi = Math.Max(hi, p.Y); xl = Math.Min(xl, p.X); xh = Math.Max(xh, p.X);
            }
            double h = hi - lo;
            if (!(h > 1e-9)) return r;
            // O centro vem de pares espelhados: usa a mediana dos ossos
            var xs = new List<double>();
            for (int i = 0; i < n; i++) if (m.Bones[i].Used) xs.Add(m.Bones[i].Head.X);
            xs.Sort();
            double cx = xs[xs.Count / 2];
            if (Math.Abs((xl + xh) / 2 - cx) < .1 * h) cx = (xl + xh) / 2;

            var leaf = new bool[n];
            for (int i = 0; i < n; i++) leaf[i] = live[i];
            for (int i = 0; i < n; i++) if (live[i] && m.Bones[i].Parent >= 0) leaf[m.Bones[i].Parent] = false;

            int footL = Pick(m, leaf, p => p.X - cx > .015 * h && p.Y < lo + .25 * h, p => -p.Y);
            int footR = Pick(m, leaf, p => p.X - cx < -.015 * h && p.Y < lo + .25 * h, p => -p.Y);
            if (footL < 0 || footR < 0) return r;
            int pelvis = Common(m, depth, footL, footR);
            if (pelvis < 0) return r;
            // A mao com nome conhecido vale mais que a ponta mais distante, que pode ser de uma asa ou de uma arma
            int handL = namedHandL >= 0 && live[namedHandL] && m.Bones[namedHandL].Head.X > cx ? namedHandL : Pick(m, leaf, p => p.X > cx && p.Y > lo + .3 * h, p => p.X);
            int handR = namedHandR >= 0 && live[namedHandR] && m.Bones[namedHandR].Head.X < cx ? namedHandR : Pick(m, leaf, p => p.X < cx && p.Y > lo + .3 * h, p => -p.X);
            if (handL < 0 || handR < 0) return r;
            int chest = Common(m, depth, handL, handR);
            if (chest < 0) return r;
            if (!Leg(m, r, Slots.LegL, Path(m, pelvis, footL), lo, h) || !Leg(m, r, Slots.LegR, Path(m, pelvis, footR), lo, h)) return Fill();
            r[Slots.Pelvis] = pelvis;
            Arm(m, r, Slots.ArmL, Path(m, chest, handL), live);
            Arm(m, r, Slots.ArmR, Path(m, chest, handR), live);

            // Pescoco: filho do peito que sobe pelo centro, fora dos bracos
            int skipL = Path(m, chest, handL)[0], skipR = Path(m, chest, handR)[0], neck = -1;
            for (int i = 0; i < n; i++)
                if (live[i] && m.Bones[i].Parent == chest && i != skipL && i != skipR && Math.Abs(m.Bones[i].Head.X - cx) < .06 * h
                    && m.Bones[i].Head.Y > m.Bones[chest].Head.Y && (neck < 0 || Descendants(m, i) > Descendants(m, neck))) neck = i;
            if (neck < 0) return r;
            int head = neck;
            while (true)
            {
                int next = -1;
                for (int i = 0; i < n; i++)
                    if (live[i] && m.Bones[i].Parent == head && Math.Abs(m.Bones[i].Head.X - cx) < .03 * h && m.Bones[i].Head.Y > m.Bones[head].Head.Y
                        && (next < 0 || Descendants(m, i) > Descendants(m, next))) next = i;
                // Para quando a cabeca ja abre em varios ramos (olhos, cabelo, queixo)
                if (next < 0 || (head != neck && Children(m, live, head) != 1)) break;
                head = next;
                if (Children(m, live, head) != 1) break;
            }
            r[Slots.Head] = head;
            if (head != neck) r[Slots.Neck] = neck;
            return r;
        }

        static int Pick(Model m, bool[] leaf, Predicate<V3> ok, Func<V3, double> score)
        {
            int best = -1;
            for (int i = 0; i < leaf.Length; i++)
                if (leaf[i] && ok(m.Bones[i].Head) && (best < 0 || score(m.Bones[i].Head) > score(m.Bones[best].Head))) best = i;
            return best;
        }

        static int Common(Model m, int[] depth, int a, int b)
        {
            while (a != b)
            {
                if (a < 0 || b < 0) return -1;
                if (depth[a] >= depth[b]) a = m.Bones[a].Parent; else b = m.Bones[b].Parent;
            }
            return a;
        }

        static List<int> Path(Model m, int top, int down)
        {
            var r = new List<int>();
            for (int b = down; b >= 0 && b != top; b = m.Bones[b].Parent) r.Insert(0, b);
            return r;
        }
        static int Children(Model m, bool[] live, int b) { int c = 0; for (int i = 0; i < live.Length; i++) if (live[i] && m.Bones[i].Parent == b) c++; return c; }
        static int Descendants(Model m, int b) { int c = 0; for (int i = 0; i < m.Bones.Count; i++) if (Above(m, b, i)) c++; return c; }

        static bool Leg(Model m, int[] r, int slot, List<int> path, double lo, double h)
        {
            if (path.Count < 3) return false;
            int foot = -1;
            for (int i = 2; i < path.Count && foot < 0; i++) if (m.Bones[path[i]].Head.Y < lo + .16 * h) foot = i;
            if (foot < 0) foot = path.Count - 1;
            // Coxa: o primeiro osso que ja desce em direcao ao pe
            int thigh = 0;
            while (thigh + 2 < foot && (m.Bones[path[thigh + 1]].Head - m.Bones[path[thigh]].Head).Length < .06 * h) thigh++;
            double mid = (m.Bones[path[thigh]].Head.Y + m.Bones[path[foot]].Head.Y) / 2;
            int knee = thigh + 1;
            for (int i = thigh + 1; i < foot; i++) if (Math.Abs(m.Bones[path[i]].Head.Y - mid) < Math.Abs(m.Bones[path[knee]].Head.Y - mid)) knee = i;
            r[slot] = path[thigh]; r[slot + 1] = path[knee]; r[slot + 2] = path[foot];
            return true;
        }

        static void Arm(Model m, int[] r, int slot, List<int> path, bool[] live)
        {
            int n = path.Count;
            if (n < 3) return;
            // Mao: primeiro osso com varios filhos (dedos). Sem dedos, sai pelo tamanho dos ossos
            int hand = -1;
            for (int i = 2; i < n && hand < 0; i++) if (Children(m, live, path[i]) >= 3) hand = i;
            if (hand < 0)
            {
                double total = 0;
                for (int i = 1; i < n; i++) total += (m.Bones[path[i]].Head - m.Bones[path[i - 1]].Head).Length;
                hand = n - 1;
                while (hand > 2 && (m.Bones[path[hand]].Head - m.Bones[path[hand - 1]].Head).Length < .17 * total) hand--;
            }
            V3 wrist = m.Bones[path[hand]].Head;
            // Ombro: comeco do trecho com dois segmentos longos ate o punho
            int shoulder = 0;
            double best = 1e30;
            for (int s = 0; s <= hand - 2; s++)
                for (int e = s + 1; e < hand; e++)
                {
                    double a = (m.Bones[path[e]].Head - m.Bones[path[s]].Head).Length, b = (wrist - m.Bones[path[e]].Head).Length;
                    double score = Math.Abs(a - b) / Math.Max(1e-9, a + b) + .15 * s;
                    if (score < best) { best = score; shoulder = s; r[slot + 1] = path[s]; r[slot + 2] = path[e]; }
                }
            r[slot + 3] = path[hand];
            r[slot] = shoulder > 0 ? path[shoulder - 1] : -1;
        }

        /// Posicao para os ossos que o modelo nao tem, a partir dos vizinhos.
        static void Estimate(Rig r)
        {
            V3[] h = r.Heads;
            Func<int, bool> no = s => r.Source[s] < 0;
            for (int s = 0; s < Slots.Count; s++) if (no(s)) r.Estimated.Add(s);
            V3 shoulders = V3.Lerp(h[Slots.ArmL + 1], h[Slots.ArmR + 1], .5);
            if (no(Slots.Neck)) h[Slots.Neck] = V3.Lerp(shoulders, h[Slots.Head], .4);
            if (no(Slots.Spine1)) h[Slots.Spine1] = V3.Lerp(no(Slots.Spine) ? h[Slots.Pelvis] : h[Slots.Spine], h[Slots.Neck], .55);
            if (no(Slots.Spine)) h[Slots.Spine] = V3.Lerp(h[Slots.Pelvis], h[Slots.Spine1], .4);
            foreach (int a in new[] { Slots.ArmL, Slots.ArmR })
            {
                if (no(a)) h[a] = V3.Lerp(shoulders, h[a + 1], .25);
                if (no(a + 3)) h[a + 3] = h[a + 2] + (h[a + 2] - h[a + 1]) * .9;
            }
            foreach (int l in new[] { Slots.LegL, Slots.LegR })
                if (no(l + 2)) h[l + 2] = h[l + 1] + (h[l + 1] - h[l]) * .95;
        }
    }
}
