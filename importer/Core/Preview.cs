using System;

namespace FarewellImporter
{
    /// Desenha o modelo sem placa de video, para a miniatura e a janela.
    internal static class Preview
    {
        public static Pixels Render(Model m, Pixels[] tex, int width, int height, double yaw)
        {
            const int ss = 3;
            int W = width * ss, H = height * ss;
            var depth = new double[W * H]; var acc = new double[W * H * 4];
            for (int i = 0; i < depth.Length; i++) depth[i] = -1e30;
            Mat r = Mat.RotateAxis(1, yaw);
            var pts = new V3[m.Positions.Count];
            for (int i = 0; i < pts.Length; i++) pts[i] = r.Point(m.Positions[i]);
            double x0 = 1e30, x1 = -1e30, y0 = 1e30, y1 = -1e30;
            foreach (Corner c in m.Corners) { V3 p = pts[c.V]; x0 = Math.Min(x0, p.X); x1 = Math.Max(x1, p.X); y0 = Math.Min(y0, p.Y); y1 = Math.Max(y1, p.Y); }
            double k = .94 * Math.Min(W / Math.Max(1e-9, x1 - x0), H / Math.Max(1e-9, y1 - y0));
            double ox = W / 2.0 - (x0 + x1) / 2 * k, oy = H / 2.0 + (y0 + y1) / 2 * k;
            V3 light = new V3(.35, .55, .75).Normalized;
            for (int t = 0; t < m.TriMaterial.Count; t++)
            {
                Corner a = m.Corners[t * 3], b = m.Corners[t * 3 + 1], c = m.Corners[t * 3 + 2];
                V3 A = pts[a.V], B = pts[b.V], C = pts[c.V];
                double ax = A.X * k + ox, ay = oy - A.Y * k, bx = B.X * k + ox, by = oy - B.Y * k, cx = C.X * k + ox, cy = oy - C.Y * k;
                double area = (bx - ax) * (cy - ay) - (by - ay) * (cx - ax);
                if (Math.Abs(area) < 1e-9) continue;
                int mat = m.TriMaterial[t];
                if (area > 0 && !m.Materials[mat].DoubleSided) continue;   // verso, que o jogo tambem esconde
                V3 na = r.Dir(a.N), nb = r.Dir(b.N), nc = r.Dir(c.N);
                int X0 = Math.Max(0, (int)Math.Floor(Math.Min(ax, Math.Min(bx, cx)))), X1 = Math.Min(W - 1, (int)Math.Ceiling(Math.Max(ax, Math.Max(bx, cx))));
                int Y0 = Math.Max(0, (int)Math.Floor(Math.Min(ay, Math.Min(by, cy)))), Y1 = Math.Min(H - 1, (int)Math.Ceiling(Math.Max(ay, Math.Max(by, cy))));
                for (int y = Y0; y <= Y1; y++)
                    for (int x = X0; x <= X1; x++)
                    {
                        double px = x + .5, py = y + .5;
                        double u = ((bx - px) * (cy - py) - (by - py) * (cx - px)) / area, v = ((cx - px) * (ay - py) - (cy - py) * (ax - px)) / area, w = 1 - u - v;
                        if (u < 0 || v < 0 || w < 0) continue;
                        double z = A.Z * u + B.Z * v + C.Z * w;
                        int at = y * W + x;
                        if (z <= depth[at]) continue;
                        double tu = a.U * u + b.U * v + c.U * w, tv = a.T * u + b.T * v + c.T * w;
                        int ix = (int)((tu - Math.Floor(tu)) * tex[mat].W), iy = (int)((1 - (tv - Math.Floor(tv))) * tex[mat].H);
                        int q = (Math.Min(iy, tex[mat].H - 1) * tex[mat].W + Math.Min(ix, tex[mat].W - 1)) * 4;
                        if (m.Materials[mat].Alpha != AlphaKind.Opaque && tex[mat].D[q + 3] < 100) continue;
                        double lit = .45 + .6 * Math.Max(0, (na * u + nb * v + nc * w).Normalized.Dot(light));
                        depth[at] = z;
                        for (int ch = 0; ch < 3; ch++) acc[at * 4 + ch] = Math.Min(255, tex[mat].D[q + ch] * lit * (ch == 0 ? m.Materials[mat].R : ch == 1 ? m.Materials[mat].G : m.Materials[mat].B));
                        acc[at * 4 + 3] = 255;
                    }
            }
            var o = new byte[width * height * 4];
            for (int y = 0; y < height; y++)
                for (int x = 0; x < width; x++)
                {
                    double alpha = 0; var s = new double[3];
                    for (int j = 0; j < ss * ss; j++)
                    {
                        int at = ((y * ss + j / ss) * W + x * ss + j % ss) * 4;
                        alpha += acc[at + 3];
                        for (int ch = 0; ch < 3; ch++) s[ch] += acc[at + ch] * acc[at + 3];
                    }
                    for (int ch = 0; ch < 3; ch++) o[(y * width + x) * 4 + ch] = (byte)(alpha > 0 ? s[ch] / alpha : 0);
                    o[(y * width + x) * 4 + 3] = (byte)(alpha / (ss * ss));
                }
            return new Pixels(width, height, o);
        }
    }
}
