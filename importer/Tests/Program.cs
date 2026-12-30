// dotnet run --project Tests                  roda os testes
// dotnet run --project Tests pose <skin>...   desenha a skin parada e em movimento, como o mod faria
// dotnet run --project Tests check <skin>...  confere pacotes ja convertidos
// dotnet run --project Tests fuzz <seg> <modelo>...  abre versoes estragadas do arquivo
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using BCnEncoder.Decoder;
using BCnEncoder.Shared;
using FarewellImporter;

static class Tests
{
    static int failed;
    static void Check(bool ok, string what) { Console.WriteLine((ok ? "ok     " : "FALHOU ") + what); if (!ok) failed++; }
    static V3 V(UnityEngine.Vector3 v) { return new V3(v.x, v.y, v.z); }

    static int Main(string[] a)
    {
        if (a.Length > 1 && a[0] == "pose") foreach (string d in a.Skip(1)) Pose(d);
        else if (a.Length > 1 && a[0] == "check") foreach (string d in a.Skip(1)) CheckPackage(d);
        else if (a.Length > 2 && a[0] == "fuzz") foreach (string f in a.Skip(2)) Fuzz(f, double.Parse(a[1]));
        else Suite();
        return failed == 0 ? 0 : 1;
    }

    // ---- Testes com um modelo montado aqui mesmo ----

    static void Suite()
    {
        string dir = Path.Combine(Path.GetTempPath(), "fw_tests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            // Textura com cada quarto de uma cor: vermelho no canto de cima, a esquerda
            var p = new Pixels(64, 64); var flat = new Pixels(64, 64);
            for (int i = 0; i < 64 * 64; i++)
            {
                int x = i % 64, y = i / 64;
                byte[] c = y < 32 ? (x < 32 ? new byte[] { 255, 0, 0 } : new byte[] { 0, 255, 0 }) : (x < 32 ? new byte[] { 0, 0, 255 } : new byte[] { 255, 255, 255 });
                for (int k = 0; k < 3; k++) p.D[i * 4 + k] = c[k];
                p.D[i * 4 + 3] = 255;
                flat.D[i * 4] = 200; flat.D[i * 4 + 1] = 90; flat.D[i * 4 + 2] = 220; flat.D[i * 4 + 3] = 255;
            }
            p.SavePng(Path.Combine(dir, "cor.png")); p.SavePng(Path.Combine(dir, "copia.png")); flat.SavePng(Path.Combine(dir, "nor.png"));
            File.WriteAllText(Path.Combine(dir, "corpo.mtl"), "newmtl pele\nmap_Kd cor.png\nnorm nor.png\nnewmtl roupa\nmap_Kd copia.png\nnewmtl espada\nKd 0.5 0.5 0.5\n");
            File.WriteAllText(Path.Combine(dir, "corpo.obj"), Body());
            var o = new Options { Input = Path.Combine(dir, "corpo.obj"), Name = "Corpo", Character = "Weiss" };
            o.WeaponMaterials.Add("espada");
            Result r = Converter.Run(o, dir);
            CheckPackage(r.Folder);

            SkinPackageFile f = SkinPackageFile.Read(Path.Combine(r.Folder, "model.fwm")), bare = SkinPackageFile.Read(Path.Combine(r.Folder, "model_no_weapon.fwm"));
            Check(f.Textures.Length == 2, "imagens repetidas viram um arquivo so");
            Check(f.Materials.Length == 3 && bare.Materials.Length == 2 && bare.Materials.All(m => m.Name != "espada"), "versao sem arma nao tem a espada");
            Check(f.SyncId == bare.SyncId && f.SyncId.Length == 16, "codigo de sincronia igual nas duas versoes");
            Check(f.Parts.All(q => (q.Tangents != null) == (f.Materials[q.Material].Normal >= 0)), "tangentes so onde ha normal map");

            // Linha 0 do arquivo e a de baixo, como a Unity espera
            byte[] top = Texel(Path.Combine(r.Folder, f.Textures[f.Materials.First(m => m.Name == "pele").Albedo]), 8, 56);
            Check(top[0] > 230 && top[1] < 30 && top[2] < 30, "canto de cima da textura fica em v = 1");
            byte[] n = Texel(Path.Combine(r.Folder, f.Textures[f.Materials.First(m => m.Name == "pele").Normal]), 8, 8);
            Check(Math.Abs(n[3] - 200) < 8 && Math.Abs(n[1] - 90) < 8, "normal map em DXT5nm (X no alfa, Y no verde)");

            byte[] good = File.ReadAllBytes(Path.Combine(r.Folder, "model.fwm"));
            string bad = Path.Combine(dir, "ruim.fwm");
            var rnd = new Random(3); int refused = 0; string other = null;
            for (int i = 0; i < 3000; i++)
            {
                byte[] b = (byte[])good.Clone();
                for (int k = 0; k < 1 + i % 5; k++) b[rnd.Next(i % 2 == 0 ? 1500 : b.Length)] = (byte)rnd.Next(256);
                if (i % 7 == 0) Array.Resize(ref b, rnd.Next(b.Length));
                File.WriteAllBytes(bad, b);
                try { SkinPackageFile.Read(bad); }
                catch (IOException) { refused++; }
                catch (InvalidDataException) { refused++; }
                catch (FormatException) { refused++; }
                catch (Exception e) { other = e.GetType().Name + " " + e.StackTrace.Split('\n')[0]; }
            }
            Check(other == null && refused > 500, "pacote estragado e recusado sem travar (" + refused + " de 3000) " + other);

            o.MaxTriangles = 1000; o.Name = "Leve";
            Result light = Converter.Run(o, dir);
            Check(light.Triangles <= 1100 && light.Triangles > 500, "reducao de malha: " + r.Triangles + " para " + light.Triangles);
            CheckPackage(light.Folder);
            Skeletons();
            ArmsDown(dir);
        }
        finally { Directory.Delete(dir, true); }
        Console.WriteLine(failed == 0 ? "tudo certo" : failed + " falha(s)");
    }

    /// "nome pai x y z", um osso por linha
    static Model Bones(string text)
    {
        var m = new Model();
        foreach (string line in text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            string[] q = line.Split(' ');
            double N(int i) { return double.Parse(q[i], System.Globalization.CultureInfo.InvariantCulture); }
            m.Bones.Add(new Bone { Name = q[0].Replace('~', ' '), Parent = m.Bones.FindIndex(b => b.Name == q[1].Replace('~', ' ')), Head = new V3(N(2), N(3), N(4)), Used = true });
        }
        return m;
    }

    static string Mapped(Model m, params int[] slots)
    {
        Rig r = BoneMapper.Map(m, null, out _);
        return r == null ? "nao reconheceu" : string.Join(",", slots.Select(s => r.Source[s] < 0 ? "-" : m.Bones[r.Source[s]].Name));
    }

    static void Skeletons()
    {
        // 3ds Max (Biped): as claviculas nascem do pescoco
        string biped = "Bip001~Pelvis - 0 1 0\nBip001~Spine_03 Bip001~Pelvis 0 1.1 0\nBip001~Spine1_04 Bip001~Spine_03 0 1.2 0\nBip001~Spine2_05 Bip001~Spine1_04 0 1.3 0\nBip001~Neck_07 Bip001~Spine2_05 0 1.4 0\nBip001~Head_56 Bip001~Neck_07 0 1.5 0\n";
        string lol = "Root - 0 1 0\nSpine1 Root 0 1.1 0\nSpine2 Spine1 0 1.2 0\nSpine3 Spine2 0 1.3 0\nNeck Spine3 0 1.5 0\nHead Neck 0 1.6 0\nPelvis Root 0 .98 0\n";
        foreach (string s in new[] { "L", "R" })
        {
            string x = s == "L" ? "" : "-";
            biped += $"Bip001~{s}~Clavicle_08 Bip001~Neck_07 {x}.03 1.4 0\nBip001~{s}~UpperArm_09 Bip001~{s}~Clavicle_08 {x}.13 1.4 0\nBip001~{s}~Forearm_010 Bip001~{s}~UpperArm_09 {x}.25 1.15 0\nBip001~{s}~Hand_011 Bip001~{s}~Forearm_010 {x}.34 .97 0\n"
                + $"Bip001~{s}~Thigh_00 Bip001~Spine_03 {x}.09 .97 0\nBip001~{s}~Calf_058 Bip001~{s}~Thigh_00 {x}.1 .55 0\nBip001~{s}~Foot_059 Bip001~{s}~Calf_058 {x}.1 .1 0\n";
            // League of Legends: Shoulder e o braco, e a asa passa da mao
            lol += $"{s}_Clavicle Spine3 {x}.03 1.55 0\n{s}_Shoulder {s}_Clavicle {x}.12 1.55 0\n{s}_Wing1 {s}_Shoulder {x}.3 1.45 -.1\n{s}_Wing2 {s}_Wing1 {x}.5 1.45 -.3\n{s}_Wing3 {s}_Wing2 {x}.8 1.5 -.5\n{s}_Elbow {s}_Shoulder {x}.29 1.36 0\n{s}_Hand {s}_Elbow {x}.44 1.17 0\n"
                + $"{s}_Hip Pelvis {x}.09 .98 0\n{s}_KneeUpper {s}_Hip {x}.12 .6 0\n{s}_KneeLower {s}_KneeUpper {x}.12 .59 0\n{s}_Foot {s}_KneeLower {x}.16 .15 0\n";
        }
        string got = Mapped(Bones(biped), Slots.Spine1, Slots.Neck, Slots.ArmL, Slots.ArmL + 1);
        Check(got == "Bip001 Spine2_05,Bip001 Neck_07,Bip001 L Clavicle_08,Bip001 L UpperArm_09", "Biped com claviculas no pescoco: " + got);
        got = Mapped(Bones(lol), Slots.ArmL, Slots.ArmL + 1, Slots.ArmL + 2, Slots.ArmL + 3, Slots.ArmR + 1, Slots.ArmR + 3);
        Check(got == "L_Clavicle,L_Shoulder,L_Elbow,L_Hand,R_Shoulder,R_Hand", "Shoulder vira braco e a asa nao vira mao: " + got);
        Model winged = Bones(lol); BoneMapper.Map(winged, null, out int[] slotOf);
        Check(slotOf[winged.Bones.FindIndex(b => b.Name == "L_Wing3")] == Slots.ArmL, "asa presa ao braco segue o ombro");
        got = Mapped(Bones(lol.Replace("_Elbow", "_Meio").Replace("_Shoulder", "_Ombro")), Slots.ArmL + 2, Slots.ArmL + 3);
        Check(got == "L_Meio,L_Hand", "asa mais longa que o braco, com nomes desconhecidos: " + got);
    }

    /// Bracos colados e um taco na mao direita: o tronco nao pode seguir o braco nem a perna.
    static void ArmsDown(string dir)
    {
        File.WriteAllText(Path.Combine(dir, "colado.obj"), Body(true));
        Model m = ModelLoader.Load(Path.Combine(dir, "colado.obj"));
        Rig r = AutoRig.Fit(m, 1.75);
        double[][] w = AutoRig.Weights(m, r, 1.75);
        double torso = 1, arm = 1, bat = 1;
        for (int i = 0; i < w.Length; i++)
        {
            V3 p = m.Positions[i]; double x = Math.Abs(p.X);
            double T = w[i].Take(Slots.ArmL).Sum(), L = w[i].Skip(Slots.ArmL).Take(4).Sum(), R = w[i].Skip(Slots.ArmR).Take(4).Sum();
            if (p.Y > .91 && p.Y < 1.2 && x < .17) torso = Math.Min(torso, T);
            if (p.Y > .85 && p.Y < 1.1 && x > .19) arm = Math.Min(arm, p.X > 0 ? L : R);
            if (p.Y < .6 && p.X < -.19) bat = Math.Min(bat, w[i][Slots.ArmR + 3]);
        }
        Check(r.Region != null && torso > .95 && arm > .95 && bat > .95, FormattableString.Invariant($"bracos colados: tronco {torso:0.00}, braco {arm:0.00}, taco {bat:0.00}"));

        // Taco soldado na mao: uma malha so, um material so
        string one = System.Text.RegularExpressions.Regex.Replace(Body(true), "usemtl \\w+", "usemtl pele");
        File.WriteAllText(Path.Combine(dir, "taco.obj"), one);
        var o = new Options { Input = Path.Combine(dir, "taco.obj"), Name = "Taco", HeldWeapon = true, WeaponFor = "Weiss", Mirror = true };
        Result res = Converter.Run(o, dir);
        CheckPackage(res.Folder);
        SkinPackageFile all = SkinPackageFile.Read(Path.Combine(res.Folder, "model.fwm")), bare = SkinPackageFile.Read(Path.Combine(res.Folder, "model_no_weapon.fwm"));
        double Low(SkinPackageFile f, int side) => f.Parts.SelectMany(q => q.Vertices).Where(v => v.x * side > .19).Min(v => (double)v.y);
        // Espelhado, o taco sai da direita (x > 0 na Unity) e vai para a esquerda
        Check(Low(all, -1) < .15 && Low(all, 1) > .6, "espelhar leva o taco para a outra mao");
        Check(Low(bare, -1) > .55, FormattableString.Invariant($"versao sem arma perde o taco soldado e fica com a mao ({Low(bare, -1):0.00})"));
        Check(File.ReadAllText(Path.Combine(res.Folder, "skin.ini")).Contains("modWeapon=Weiss"), "skin.ini diz quem usa a arma");
        bool refused = false;
        File.WriteAllText(Path.Combine(dir, "solto.obj"), Body());
        try { Converter.Run(new Options { Input = Path.Combine(dir, "solto.obj"), Name = "Solto", HeldWeapon = true }, dir); } catch (ImportException) { refused = true; }
        Check(refused, "sem bracos para baixo, avisa em vez de cortar errado");
    }

    /// Boneco de tubos em pose T, com UV e tres materiais.
    static string Body(bool armsDown = false)
    {
        var s = new StringBuilder("mtllib corpo.mtl\n");
        int v = 1;
        void Tube(string mat, V3 a, V3 b, double rad)
        {
            const int K = 16, L = 10;
            V3 d = (b - a).Normalized, u = d.Cross(Math.Abs(d.Y) > .9 ? new V3(1, 0, 0) : new V3(0, 1, 0)).Normalized, w = d.Cross(u);
            s.Append("usemtl " + mat + "\n");
            for (int l = 0; l <= L; l++)
                for (int k = 0; k <= K; k++)
                {
                    double t = 2 * Math.PI * k / K, end = l == 0 || l == L ? .01 : 1;
                    V3 n = u * Math.Cos(t) + w * Math.Sin(t), q = V3.Lerp(a, b, (double)l / L) + n * (rad * end);
                    s.Append(FormattableString.Invariant($"v {q.X} {q.Y} {q.Z}\nvt {(double)k / K} {(double)l / L}\nvn {n.X} {n.Y} {n.Z}\n"));
                }
            for (int l = 0; l < L; l++)
                for (int k = 0; k < K; k++)
                {
                    int i = v + l * (K + 1) + k, j = i + K + 1;
                    s.Append($"f {i}/{i}/{i} {i + 1}/{i + 1}/{i + 1} {j + 1}/{j + 1}/{j + 1}\nf {i}/{i}/{i} {j + 1}/{j + 1}/{j + 1} {j}/{j}/{j}\n");
                }
            v += (L + 1) * (K + 1);
        }
        Tube("pele", new V3(0, 1.45, 0), new V3(0, 1.75, 0), .1);
        Tube("roupa", new V3(0, .85, 0), new V3(0, 1.5, 0), .15);
        foreach (int x in new[] { 1, -1 })
        {
            if (armsDown) Tube("pele", new V3(.23 * x, 1.42, 0), new V3(.24 * x, .75, 0), .04);
            else Tube("pele", new V3(.1 * x, 1.4, 0), new V3(.75 * x, 1.4, 0), .045);
            Tube("roupa", new V3(.09 * x, .9, 0), new V3(.09 * x, 0, 0), .07);
        }
        if (armsDown) Tube("espada", new V3(-.24, .8, 0), new V3(-.26, .1, 0), .03);
        else Tube("espada", new V3(.7, 1.4, 0), new V3(.7, 1.4, .8), .02);
        return s.ToString();
    }

    static byte[] Texel(string dds, int x, int y)
    {
        TexturePolicy.DDS d;
        using (FileStream s = File.OpenRead(dds)) d = TexturePolicy.DDS.Read(s, 64L << 20);
        int size = d.width * d.height / 16 * d.block;
        ColorRgba32[] c = new BcDecoder().DecodeRaw(d.data.Take(size).ToArray(), d.width, d.height, d.block == 8 ? CompressionFormat.Bc1 : CompressionFormat.Bc3);
        ColorRgba32 q = c[y * d.width + x];
        return new[] { q.r, q.g, q.b, q.a };
    }

    // ---- Conferencia de um pacote pronto ----

    static void CheckPackage(string dir)
    {
        SkinPackageFile f = SkinPackageFile.Read(Path.Combine(dir, "model.fwm"));
        long same = 0, all = 0, tan = 0, tanAll = 0; double worst = 0;
        foreach (SkinPackageFile.Part p in f.Parts)
        {
            for (int t = 0; t < p.Triangles.Length; t += 3)
            {
                int i = p.Triangles[t], j = p.Triangles[t + 1], k = p.Triangles[t + 2];
                V3 a = V(p.Vertices[i]), e1 = V(p.Vertices[j]) - a, e2 = V(p.Vertices[k]) - a, n = V(p.Normals[i]) + V(p.Normals[j]) + V(p.Normals[k]);
                // Na Unity a frente da face e (b-a) x (c-a)
                all++; if (e1.Cross(e2).Dot(n) >= 0) same++;
                if (p.Tangents == null) continue;
                double u1 = p.UVs[j].x - p.UVs[i].x, v1 = p.UVs[j].y - p.UVs[i].y, u2 = p.UVs[k].x - p.UVs[i].x, v2 = p.UVs[k].y - p.UVs[i].y, det = u1 * v2 - u2 * v1;
                if (Math.Abs(det) < 1e-12) continue;
                V3 du = (e1 * v2 - e2 * v1) * (1 / det), dv = (e2 * u1 - e1 * u2) * (1 / det);
                UnityEngine.Vector4 q = p.Tangents[i];
                var T = new V3(q.x, q.y, q.z);
                tanAll++;
                if (T.Dot(du) > 0 && V(p.Normals[i]).Cross(T).Dot(dv) * q.w > 0) tan++;
            }
            if (p.Weights != null) foreach (UnityEngine.BoneWeight w in p.Weights) worst = Math.Max(worst, Math.Abs(w.weight0 + w.weight1 + w.weight2 + w.weight3 - 1));
        }
        string name = Path.GetFileName(dir);
        Check(same >= all * .97, name + ": faces viradas para fora (" + same + " de " + all + ")");
        if (tanAll > 0) Check(tan >= tanAll * .97, name + ": tangentes no sentido da Unity (" + tan + " de " + tanAll + ")");
        if (f.Skinned) Check(worst < 1e-5, name + ": pesos somam 1");
        foreach (string t in f.Textures) using (FileStream s = File.OpenRead(Path.Combine(dir, t)))
        {
            TexturePolicy.DDS d = TexturePolicy.DDS.Read(s, 32L << 20);
            Check(d.mips > 1 && d.width <= 2048, name + "/" + t + ": o leitor do mod aceita (" + d.width + "x" + d.height + (d.block == 8 ? " DXT1)" : " DXT5)"));
        }
    }

    // ---- Pose de teste, com a mesma conta de UpdateProxyRigTransforms ----

    static Mat From(V3 a, V3 b) { a = a.Normalized; b = b.Normalized; V3 c = a.Cross(b); return Mat.Quaternion(c.X, c.Y, c.Z, 1 + a.Dot(b)); }

    static void Pose(string dir)
    {
        SkinPackageFile f = SkinPackageFile.Read(Path.Combine(dir, "model.fwm"));
        V3 In(UnityEngine.Vector3 v) { return new V3(-v.x, v.y, v.z); }
        var m = new Model(); var W = new List<UnityEngine.BoneWeight>(); var tex = new Pixels[f.Materials.Length];
        for (int i = 0; i < tex.Length; i++)
        {
            SkinPackageFile.MaterialDef d = f.Materials[i];
            m.Materials.Add(new ModelMaterial { Name = d.Name, R = d.Tint.r, G = d.Tint.g, B = d.Tint.b, Alpha = (AlphaKind)d.Mode });
            tex[i] = new Pixels(1, 1, new byte[] { 255, 255, 255, 255 });
            if (d.Albedo < 0) continue;
            TexturePolicy.DDS q;
            using (FileStream s = File.OpenRead(Path.Combine(dir, f.Textures[d.Albedo]))) q = TexturePolicy.DDS.Read(s, 64L << 20);
            ColorRgba32[] c = new BcDecoder().DecodeRaw(q.data.Take(q.width * q.height / 16 * q.block).ToArray(), q.width, q.height, q.block == 8 ? CompressionFormat.Bc1 : CompressionFormat.Bc3);
            tex[i] = new Pixels(q.width, q.height);
            for (int k = 0; k < c.Length; k++)
            {
                int o = ((q.height - 1 - k / q.width) * q.width + k % q.width) * 4;
                tex[i].D[o] = c[k].r; tex[i].D[o + 1] = c[k].g; tex[i].D[o + 2] = c[k].b; tex[i].D[o + 3] = c[k].a;
            }
        }
        foreach (SkinPackageFile.Part p in f.Parts)
        {
            int first = m.Positions.Count;
            for (int i = 0; i < p.Vertices.Length; i++) { m.Positions.Add(In(p.Vertices[i])); if (p.Weights != null) W.Add(p.Weights[i]); }
            Corner C(int i) { return new Corner { V = first + i, N = In(p.Normals[i]), U = p.UVs[i].x, T = p.UVs[i].y }; }
            for (int t = 0; t < p.Triangles.Length; t += 3) m.AddTriangle(p.Material, C(p.Triangles[t]), C(p.Triangles[t + 2]), C(p.Triangles[t + 1]));
        }
        var sheet = new Pixels(1200, 400); Array.Fill(sheet.D, (byte)255);
        void Put(Pixels q, int x)
        {
            for (int i = 0; i < 400 * 400; i++)
                for (int k = 0; k < 3; k++) { int o = (i / 400 * 1200 + i % 400 + x) * 4 + k; double al = q.D[i * 4 + 3] / 255.0; sheet.D[o] = Pixels.Byte(q.D[i * 4 + k] * al + 255 * (1 - al)); }
        }
        Put(Preview.Render(m, tex, 400, 400, 20), 0);
        if (f.Skinned)
        {
            var aim = new Dictionary<int, V3> { { 6, new V3(.3, -1, .1) }, { 7, new V3(.1, -.6, .8) }, { 10, new V3(-.3, -1, .1) }, { 11, new V3(-.1, -1, .2) },
                { 13, new V3(.05, -.8, .6) }, { 14, new V3(0, -1, -.1) }, { 16, new V3(-.05, -1, -.3) }, { 17, new V3(0, -.7, -.7) } };
            V3[] h = f.BoneHeads.Select(In).ToArray(); var rot = new Mat[19]; var pos = new V3[19];
            for (int i = 0; i < 19; i++)
            {
                int p = f.BoneParents[i];
                rot[i] = aim.TryGetValue(i, out V3 d) ? From(h[Array.LastIndexOf(f.BoneParents, i)] - h[i], d) : i == 8 || i == 12 || i == 15 || i == 18 ? rot[p] : new Mat();
                pos[i] = p < 0 ? h[i] : pos[p] + rot[p].Dir(h[i] - h[p]);
            }
            for (int i = 0; i < W.Count; i++)
            {
                V3 v = m.Positions[i], r = new V3(); UnityEngine.BoneWeight w = W[i];
                void Add(int b, double k) { if (k > 0) r += (pos[b] + rot[b].Dir(v - h[b])) * k; }
                Add(w.boneIndex0, w.weight0); Add(w.boneIndex1, w.weight1); Add(w.boneIndex2, w.weight2); Add(w.boneIndex3, w.weight3);
                m.Positions[i] = r;
            }
            Put(Preview.Render(m, tex, 400, 400, 20), 400); Put(Preview.Render(m, tex, 400, 400, -70), 800);
        }
        sheet.SavePng(dir.TrimEnd('/', '\\') + "_pose.png");
    }

    static void Fuzz(string file, double seconds)
    {
        byte[] good = File.ReadAllBytes(file); var rnd = new Random(5); int ok = 0, no = 0; var bad = new HashSet<string>();
        string dir = Path.Combine(Path.GetTempPath(), "fw_fuzz_" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(dir);
        string p = Path.Combine(dir, "x" + Path.GetExtension(file));
        DateTime end = DateTime.Now.AddSeconds(seconds);
        while (DateTime.Now < end)
        {
            byte[] b = (byte[])good.Clone();
            for (int k = 1 + rnd.Next(12); k > 0; k--) b[rnd.Next(rnd.Next(2) == 0 ? Math.Min(6000, b.Length) : b.Length)] = (byte)rnd.Next(256);
            if (rnd.Next(5) == 0) Array.Resize(ref b, rnd.Next(b.Length));
            File.WriteAllBytes(p, b);
            DateTime t = DateTime.Now;
            try { Converter.Run(new Options { Input = p, Name = "x", MaxTexture = 512 }, dir); ok++; }
            catch (ImportException) { no++; }
            catch (Exception e) { bad.Add(e.GetType().Name + " " + string.Join(" ", e.StackTrace.Split('\n').Take(3))); }
            if ((DateTime.Now - t).TotalSeconds > 8) bad.Add("lento: " + (DateTime.Now - t));
        }
        Directory.Delete(dir, true);
        Check(bad.Count == 0, Path.GetFileName(file) + ": " + ok + " convertidos, " + no + " recusados " + string.Join("\n  ", bad));
    }
}
