using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;

namespace FarewellImporter
{
    /// Erro com mensagem pronta para o jogador.
    internal sealed class ImportException : Exception
    {
        public ImportException(string message) : base(message) { }
    }

    internal struct V3
    {
        public double X, Y, Z;
        public V3(double x, double y, double z) { X = x; Y = y; Z = z; }
        public static V3 operator +(V3 a, V3 b) { return new V3(a.X + b.X, a.Y + b.Y, a.Z + b.Z); }
        public static V3 operator -(V3 a, V3 b) { return new V3(a.X - b.X, a.Y - b.Y, a.Z - b.Z); }
        public static V3 operator *(V3 a, double s) { return new V3(a.X * s, a.Y * s, a.Z * s); }
        public double Dot(V3 b) { return X * b.X + Y * b.Y + Z * b.Z; }
        public V3 Cross(V3 b) { return new V3(Y * b.Z - Z * b.Y, Z * b.X - X * b.Z, X * b.Y - Y * b.X); }
        public double Length { get { return Math.Sqrt(Dot(this)); } }
        public V3 Normalized { get { double l = Length; return l > 1e-12 ? this * (1 / l) : new V3(0, 0, 0); } }
        public static V3 Lerp(V3 a, V3 b, double t) { return a + (b - a) * t; }
        public bool Finite
        {
            get
            {
                double s = X + Y + Z;
                return !double.IsNaN(s) && !double.IsInfinity(s);
            }
        }
    }

    /// Matriz 4x4 por colunas (coluna c, linha r = M[c * 4 + r]), como no glTF e no FBX.
    internal sealed class Mat
    {
        public readonly double[] M;
        public Mat() { M = new double[16]; M[0] = M[5] = M[10] = M[15] = 1; }
        public Mat(double[] m)
        {
            if (m == null || m.Length != 16) throw new ImportException("O arquivo tem uma matriz inválida.");
            M = m;
        }

        public static Mat operator *(Mat a, Mat b)
        {
            var r = new double[16];
            for (int c = 0; c < 4; c++)
                for (int l = 0; l < 4; l++)
                    r[c * 4 + l] = a.M[l] * b.M[c * 4] + a.M[4 + l] * b.M[c * 4 + 1] + a.M[8 + l] * b.M[c * 4 + 2] + a.M[12 + l] * b.M[c * 4 + 3];
            return new Mat(r);
        }

        public V3 Point(V3 p)
        {
            return new V3(M[0] * p.X + M[4] * p.Y + M[8] * p.Z + M[12],
                          M[1] * p.X + M[5] * p.Y + M[9] * p.Z + M[13],
                          M[2] * p.X + M[6] * p.Y + M[10] * p.Z + M[14]);
        }

        public V3 Dir(V3 p)
        {
            return new V3(M[0] * p.X + M[4] * p.Y + M[8] * p.Z,
                          M[1] * p.X + M[5] * p.Y + M[9] * p.Z,
                          M[2] * p.X + M[6] * p.Y + M[10] * p.Z);
        }

        /// Normal: usa os cofatores, para escala nao uniforme e espelhamento sairem certos.
        public V3 Normal(V3 n)
        {
            var a = new V3(M[0], M[1], M[2]); var b = new V3(M[4], M[5], M[6]); var c = new V3(M[8], M[9], M[10]);
            V3 r = b.Cross(c) * n.X + c.Cross(a) * n.Y + a.Cross(b) * n.Z;
            return (Determinant < 0 ? r * -1 : r).Normalized;
        }

        public double Determinant
        {
            get { return new V3(M[0], M[1], M[2]).Dot(new V3(M[4], M[5], M[6]).Cross(new V3(M[8], M[9], M[10]))); }
        }

        public V3 Origin { get { return new V3(M[12], M[13], M[14]); } }

        public static Mat Translate(V3 t) { var m = new Mat(); m.M[12] = t.X; m.M[13] = t.Y; m.M[14] = t.Z; return m; }
        public static Mat Scale(V3 s) { var m = new Mat(); m.M[0] = s.X; m.M[5] = s.Y; m.M[10] = s.Z; return m; }

        public static Mat Columns(V3 x, V3 y, V3 z)
        {
            return new Mat(new[] { x.X, x.Y, x.Z, 0, y.X, y.Y, y.Z, 0, z.X, z.Y, z.Z, 0, 0, 0, 0, 1 });
        }

        public static Mat Quaternion(double x, double y, double z, double w)
        {
            double n = Math.Sqrt(x * x + y * y + z * z + w * w);
            if (n < 1e-12) return new Mat();
            x /= n; y /= n; z /= n; w /= n;
            return Columns(new V3(1 - 2 * (y * y + z * z), 2 * (x * y + z * w), 2 * (x * z - y * w)),
                           new V3(2 * (x * y - z * w), 1 - 2 * (x * x + z * z), 2 * (y * z + x * w)),
                           new V3(2 * (x * z + y * w), 2 * (y * z - x * w), 1 - 2 * (x * x + y * y)));
        }

        /// Rotacao em graus em torno de um eixo (0 = X, 1 = Y, 2 = Z).
        public static Mat RotateAxis(int axis, double degrees)
        {
            double a = degrees * Math.PI / 360.0, s = Math.Sin(a), c = Math.Cos(a);
            return Quaternion(axis == 0 ? s : 0, axis == 1 ? s : 0, axis == 2 ? s : 0, c);
        }

        public Mat Transposed3()
        {
            return Columns(new V3(M[0], M[4], M[8]), new V3(M[1], M[5], M[9]), new V3(M[2], M[6], M[10]));
        }
    }

    internal sealed class Bone
    {
        public string Name;
        public int Parent = -1;
        public V3 Head;
        public string Slot;      // slot informado pelo proprio arquivo (VRM)
        public bool Used;        // algum vertice usa este osso
    }

    internal sealed class TextureRef
    {
        public byte[] Bytes;    // imagem embutida
        public string Path;     // ou arquivo externo, dentro da pasta do modelo
        public byte[] Read() { return Bytes ?? Files.Read(Path); }
    }

    /// Auto: o formato nao diz, entao a propria textura decide.
    internal enum AlphaKind { Auto = -1, Opaque = 0, Cutout = 1, Blend = 2 }

    internal sealed class ModelMaterial
    {
        public string Name = "Material";
        public TextureRef Color, Normal, Emission;
        public double EmR, EmG, EmB;          // brilho em sRGB; multiplica a textura de brilho
        public AlphaKind Alpha = AlphaKind.Auto;
        public double Cutoff = .5;
        public bool DoubleSided;
        public double R = 1, G = 1, B = 1;   // cor base ja em sRGB
        public string MissingTexture;

        public ModelMaterial Copy(string name) { var c = (ModelMaterial)MemberwiseClone(); c.Name = name; return c; }
    }

    internal struct Influence
    {
        public int Bone;
        public double Weight;
        public Influence(int bone, double weight) { Bone = bone; Weight = weight; }
    }

    internal struct Corner
    {
        public int V;
        public double U, T;      // V da textura no padrao Unity: 0 embaixo
        public V3 N;
    }

    /// Espaco interno: mao direita, Y para cima, frente em +Z, esquerda da personagem em +X.
    internal sealed class Model
    {
        public readonly List<V3> Positions = new List<V3>();
        public readonly List<Influence[]> Weights = new List<Influence[]>();   // vazio = sem ossos
        public readonly List<Corner> Corners = new List<Corner>();             // 3 por triangulo
        public readonly List<int> TriMaterial = new List<int>();               // 1 por triangulo
        public readonly List<ModelMaterial> Materials = new List<ModelMaterial>();
        public readonly List<Bone> Bones = new List<Bone>();
        public readonly List<string> Warnings = new List<string>();
        public string License;

        public const int MaxTriangles = 2000000;

        public void AddTriangle(int material, Corner a, Corner b, Corner c)
        {
            if (TriMaterial.Count >= MaxTriangles)
                throw new ImportException("O modelo tem mais de 2 milhões de triângulos. Reduza a malha antes de importar.");
            Corners.Add(a); Corners.Add(b); Corners.Add(c);
            TriMaterial.Add(material);
        }

        public void Warn(string text) { if (!Warnings.Contains(text)) Warnings.Add(text); }

        public void Transform(Mat m)
        {
            for (int i = 0; i < Positions.Count; i++) Positions[i] = m.Point(Positions[i]);
            for (int i = 0; i < Corners.Count; i++) { Corner c = Corners[i]; c.N = m.Normal(c.N); Corners[i] = c; }
            foreach (Bone b in Bones) b.Head = m.Point(b.Head);
        }

        public bool HasRig
        {
            get
            {
                if (Bones.Count < 2) return false;
                foreach (Influence[] w in Weights) if (w != null && w.Length > 0) return true;
                return false;
            }
        }

        /// Confere indices, remove lixo numerico e preenche normais que faltam.
        public void Finish()
        {
            if (Positions.Count == 0 || TriMaterial.Count == 0) throw new ImportException("Nenhuma malha com faces foi encontrada no arquivo.");
            if (Materials.Count == 0) Materials.Add(new ModelMaterial());
            for (int i = 0; i < Positions.Count; i++)
                if (!Positions[i].Finite) throw new ImportException("O arquivo tem posições de vértice inválidas.");
            RejectStrayVertices();
            while (Weights.Count < Positions.Count) Weights.Add(null);

            // Descarta triangulos com indice fora da malha e soma quanto as faces concordam com as normais
            double agree = 0;
            var smooth = new V3[Positions.Count];
            bool missing = false;
            int o = 0;
            for (int t = 0; t < TriMaterial.Count; t++)
            {
                Corner a = Corners[t * 3], b = Corners[t * 3 + 1], c = Corners[t * 3 + 2];
                if (a.V < 0 || b.V < 0 || c.V < 0 || a.V >= Positions.Count || b.V >= Positions.Count || c.V >= Positions.Count)
                    throw new ImportException("O arquivo tem faces que apontam para vértices que não existem.");
                if (a.V == b.V || b.V == c.V || a.V == c.V) continue;
                V3 n = (Positions[b.V] - Positions[a.V]).Cross(Positions[c.V] - Positions[a.V]);
                agree += n.Dot(a.N + b.N + c.N);
                smooth[a.V] += n; smooth[b.V] += n; smooth[c.V] += n;
                if (a.N.Length < .1 || b.N.Length < .1 || c.N.Length < .1) missing = true;
                Corners[o * 3] = a; Corners[o * 3 + 1] = b; Corners[o * 3 + 2] = c;
                TriMaterial[o] = TriMaterial[t] >= 0 && TriMaterial[t] < Materials.Count ? TriMaterial[t] : 0;
                o++;
            }
            if (o == 0) throw new ImportException("Todas as faces do modelo são inválidas.");
            Corners.RemoveRange(o * 3, Corners.Count - o * 3);
            TriMaterial.RemoveRange(o, TriMaterial.Count - o);
            if (agree < 0)
            {
                for (int t = 0; t < o; t++) { Corner x = Corners[t * 3 + 1]; Corners[t * 3 + 1] = Corners[t * 3 + 2]; Corners[t * 3 + 2] = x; }
                for (int i = 0; i < smooth.Length; i++) smooth[i] = smooth[i] * -1;
            }
            for (int i = 0; missing && i < Corners.Count; i++)
            {
                Corner c = Corners[i];
                if (c.N.Length >= .1) continue;
                c.N = smooth[c.V].Normalized;
                if (c.N.Length < .1) c.N = new V3(0, 1, 0);
                Corners[i] = c;
            }
        }

        /// Um vertice a quilometros do corpo e arquivo corrompido: estragaria a escala e travaria a criacao de ossos.
        void RejectStrayVertices()
        {
            var x = new List<double>(); var y = new List<double>(); var z = new List<double>();
            foreach (V3 p in Positions) { x.Add(p.X); y.Add(p.Y); z.Add(p.Z); }
            x.Sort(); y.Sort(); z.Sort();
            var middle = new V3(x[x.Count / 2], y[y.Count / 2], z[z.Count / 2]);
            var far = new List<double>();
            foreach (V3 p in Positions) far.Add((p - middle).Length);
            far.Sort();
            if (far[far.Count - 1] > 100 * Math.Max(1e-9, far[far.Count * 9 / 10]))
                throw new ImportException("O arquivo tem vértices muito longe do corpo. Ele pode estar corrompido ou ter objetos perdidos na cena.");
        }

        public void Bounds(out V3 min, out V3 max)
        {
            min = new V3(1e30, 1e30, 1e30); max = new V3(-1e30, -1e30, -1e30);
            // So conta vertices usados por alguma face
            foreach (Corner c in Corners)
            {
                V3 p = Positions[c.V];
                min = new V3(Math.Min(min.X, p.X), Math.Min(min.Y, p.Y), Math.Min(min.Z, p.Z));
                max = new V3(Math.Max(max.X, p.X), Math.Max(max.Y, p.Y), Math.Max(max.Z, p.Z));
            }
        }
    }

    internal static class Files
    {
        const long MaxBytes = 512L * 1024 * 1024;

        public static byte[] Read(string path)
        {
            if (new FileInfo(path).Length > MaxBytes) throw new ImportException("Arquivo grande demais (limite de 512 MB): " + Path.GetFileName(path));
            return File.ReadAllBytes(path);
        }

        /// Acha uma textura citada pelo modelo, sem nunca sair da pasta dele.
        public static string FindTexture(string modelPath, string reference)
        {
            if (string.IsNullOrEmpty(reference)) return null;
            string root = Path.GetFullPath(Path.GetDirectoryName(Path.GetFullPath(modelPath)));
            string rel = reference.Replace('\\', '/').Trim();
            string file = rel.Substring(rel.LastIndexOf('/') + 1);
            if (file.Length == 0 || file.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) return null;
            string prefix = root.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            try
            {
                if (rel.IndexOf(':') < 0 && !rel.StartsWith("/"))
                {
                    string direct = Path.GetFullPath(Path.Combine(root, rel.Replace('/', Path.DirectorySeparatorChar)));
                    if (direct.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && File.Exists(direct)) return direct;
                }
                string same = Path.Combine(root, file);
                if (File.Exists(same)) return same;
                foreach (string dir in Directory.GetDirectories(root))
                {
                    string low = Path.GetFileName(dir).ToLowerInvariant();
                    if (!low.StartsWith("tex") && !low.StartsWith("map") && !low.StartsWith("image") && !low.EndsWith(".fbm")) continue;
                    string sub = Path.Combine(dir, file);
                    if (File.Exists(sub)) return sub;
                }
            }
            catch (ArgumentException) { }
            catch (NotSupportedException) { }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            return null;
        }

        public static double Num(string s)
        {
            double d;
            if (!double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out d))
                throw new ImportException("O arquivo tem um número inválido: " + s);
            return d;
        }
    }

    internal static class ModelLoader
    {
        public static Model Load(string path)
        {
            string ext = Path.GetExtension(path).ToLowerInvariant();
            Model m;
            try
            {
                switch (ext)
                {
                    case ".glb": case ".gltf": case ".vrm": m = GltfReader.Load(path); break;
                    case ".fbx": m = FbxReader.Load(path); break;
                    case ".obj": m = ObjReader.Load(path); break;
                    case ".stl": m = StlReader.Load(path); break;
                    case ".pmx": m = PmxReader.Load(path); break;
                    case ".blend":
                        throw new ImportException("Arquivos .blend só abrem no Blender. No Blender, use Arquivo > Exportar > glTF 2.0 (.glb) e importe o .glb.");
                    case ".pmd":
                        throw new ImportException("O formato .pmd antigo não é aceito. Converta para .pmx no PMX Editor.");
                    default:
                        throw new ImportException("Formato não aceito: " + ext + ". Use .glb, .gltf, .vrm, .fbx, .obj, .stl ou .pmx.");
                }
                m.Finish();
            }
            catch (IndexOutOfRangeException) { throw Corrupt(); }
            catch (ArgumentException) { throw Corrupt(); }
            catch (EndOfStreamException) { throw Corrupt(); }
            catch (InvalidDataException) { throw Corrupt(); }
            catch (InvalidCastException) { throw Corrupt(); }
            catch (OverflowException) { throw Corrupt(); }
            catch (KeyNotFoundException) { throw Corrupt(); }
            catch (InvalidOperationException) { throw Corrupt(); }
            catch (System.Text.Json.JsonException) { throw Corrupt(); }
            catch (SharpGLTF.Validation.ModelException) { throw Corrupt(); }
            catch (NotImplementedException) { throw Corrupt(); }
            catch (NotSupportedException) { throw Corrupt(); }
            catch (FormatException) { throw Corrupt(); }
            catch (NullReferenceException) { throw Corrupt(); }
            return m;
        }

        static ImportException Corrupt()
        {
            return new ImportException("O arquivo está incompleto ou corrompido. Baixe ou exporte de novo.");
        }
    }
}
