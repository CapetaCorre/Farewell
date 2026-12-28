using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;
using UnityEngine.UI;

internal sealed class Icons
{
    readonly Dictionary<InputBinding, Sprite[]> originalBindings = new Dictionary<InputBinding, Sprite[]>();
    readonly Dictionary<string, Sprite> ps5Cache = new Dictionary<string, Sprite>();
    readonly List<Texture2D> createdTextures = new List<Texture2D>();
    readonly List<Sprite> createdSprites = new List<Sprite>();
    static readonly MethodInfo updateImageMethod = typeof(DynamicInputIcon).GetMethod("UpdateImage", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
    bool applied;

    public void Scan()
    {
        InputBinding[] bindings = Resources.FindObjectsOfTypeAll<InputBinding>();
        bool changed = false;
        foreach (InputBinding binding in bindings)
        {
            if (!binding) continue;
            if (!originalBindings.ContainsKey(binding))
            {
                originalBindings.Add(binding, new Sprite[]
                {
                    binding.Gamepad_XBox360,
                    binding.Gamepad_XBoxOne,
                    binding.Gamepad_Generic,
                    binding.Gamepad_Playstation3,
                    binding.Gamepad_Playstation4
                });
            }

            Sprite target = ResolvePS5Sprite(binding);
            if (!target) continue;

            if (binding.Gamepad_XBox360 != target ||
                binding.Gamepad_XBoxOne != target ||
                binding.Gamepad_Generic != target ||
                binding.Gamepad_Playstation3 != target ||
                binding.Gamepad_Playstation4 != target)
            {
                binding.Gamepad_XBox360 = target;
                binding.Gamepad_XBoxOne = target;
                binding.Gamepad_Generic = target;
                binding.Gamepad_Playstation3 = target;
                binding.Gamepad_Playstation4 = target;
                changed = true;
            }
        }

        if (changed || !applied)
        {
            applied = true;
            RefreshDynamicIcons();
        }
    }

    public void Refresh()
    {
        // Como os InputBindings são sobrescritos diretamente, não há flicker por frame.
        // Apenas garante atualização caso novos DynamicInputIcons apareçam na UI.
    }

    void RefreshDynamicIcons()
    {
        if (updateImageMethod == null) return;
        DynamicInputIcon[] dynamicIcons = UnityEngine.Object.FindObjectsOfType<DynamicInputIcon>();
        foreach (DynamicInputIcon icon in dynamicIcons)
        {
            if (!icon || !icon.gameObject.activeInHierarchy) continue;
            try { updateImageMethod.Invoke(icon, null); } catch { }
        }
    }

    Sprite ResolvePS5Sprite(InputBinding binding)
    {
        Sprite[] orig;
        if (!originalBindings.TryGetValue(binding, out orig)) return null;

        string key = IdentifyKey(orig);
        if (string.IsNullOrEmpty(key)) return orig[4];

        Sprite cached;
        if (ps5Cache.TryGetValue(key, out cached)) return cached;

        Sprite created = BuildPS5Sprite(key);
        if (created)
        {
            ps5Cache[key] = created;
            return created;
        }
        return orig[4];
    }

    static string IdentifyKey(Sprite[] orig)
    {
        string raw = null;
        if (orig[4]) raw = orig[4].name;
        else if (orig[0]) raw = orig[0].name;
        else if (orig[1]) raw = orig[1].name;
        else if (orig[2]) raw = orig[2].name;
        if (string.IsNullOrEmpty(raw)) return null;

        string n = raw.ToLowerInvariant();
        if (n.Contains("cross") || n.EndsWith("_a")) return "cross";
        if (n.Contains("circle") || n.EndsWith("_b")) return "circle";
        if (n.Contains("square") || n.EndsWith("_x")) return "square";
        if (n.Contains("triangle") || n.EndsWith("_y")) return "triangle";
        if (n.Contains("l1") || n.EndsWith("_lb")) return "l1";
        if (n.Contains("r1") || n.EndsWith("_rb")) return "r1";
        if (n.Contains("l2") || n.EndsWith("_lt")) return "l2";
        if (n.Contains("r2") || n.EndsWith("_rt")) return "r2";
        if (n.Contains("l3") || n.Contains("left_stick_click") || n.Contains("ls_click")) return "l3";
        if (n.Contains("r3") || n.Contains("right_stick_click") || n.Contains("rs_click")) return "r3";
        if (n.Contains("left_stick") || n.Contains("leftstick")) return "lstick";
        if (n.Contains("right_stick") || n.Contains("rightstick")) return "rstick";
        if (n.Contains("dpad_up")) return "dpad_up";
        if (n.Contains("dpad_down")) return "dpad_down";
        if (n.Contains("dpad_left")) return "dpad_left";
        if (n.Contains("dpad_right")) return "dpad_right";
        if (n.Contains("dpad")) return "dpad";
        if (n.Contains("options") || n.Contains("start") || n.Contains("menu")) return "options";
        if (n.Contains("share") || n.Contains("create") || n.Contains("back") || n.Contains("select") || n.Contains("view")) return "create";
        if (n.Contains("touch")) return "touchpad";
        return null;
    }

    Sprite BuildPS5Sprite(string key)
    {
        const int size = 128;
        var tex = new Texture2D(size, size, TextureFormat.ARGB32, false);
        tex.filterMode = FilterMode.Bilinear;
        tex.wrapMode = TextureWrapMode.Clamp;
        Color32[] px = new Color32[size * size];

        // Estilo DualSense PS5: fundo escuro grafite translúcido, borda branca sutil, símbolo branco puro
        Color bg = new Color(0.09f, 0.10f, 0.12f, 0.92f);
        Color border = new Color(0.88f, 0.90f, 0.94f, 0.85f);
        Color fg = new Color(0.97f, 0.98f, 1.0f, 1.0f);

        bool isCapsule = key == "l1" || key == "r1" || key == "l2" || key == "r2" || key == "options" || key == "create" || key == "touchpad";

        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                float u = (x + 0.5f) / size * 2f - 1f;
                float v = (y + 0.5f) / size * 2f - 1f;

                float distShape;
                if (isCapsule)
                    distShape = SdRoundedBox(u, v, 0.82f, 0.54f, 0.22f);
                else
                    distShape = Mathf.Sqrt(u * u + v * v) - 0.84f;

                float alphaBg = SmoothStep(0.03f, -0.03f, distShape);
                float alphaBorder = SmoothStep(0.055f, 0.0f, Mathf.Abs(distShape)) * 0.9f;

                float sym = SymbolCoverage(key, u, v);

                Color c = Color.clear;
                if (alphaBg > 0f)
                    c = new Color(bg.r, bg.g, bg.b, bg.a * alphaBg);
                if (alphaBorder > 0f)
                    c = Blend(c, new Color(border.r, border.g, border.b, border.a * alphaBorder));
                if (sym > 0f)
                    c = Blend(c, new Color(fg.r, fg.g, fg.b, fg.a * sym));

                px[y * size + x] = c;
            }
        }

        tex.SetPixels32(px);
        tex.Apply(false, false);

        Sprite sp = Sprite.Create(tex, new Rect(0, 0, size, size), new Vector2(0.5f, 0.5f), 100f);
        sp.name = "PS5_" + key;
        createdTextures.Add(tex);
        createdSprites.Add(sp);
        return sp;
    }

    static float SymbolCoverage(string key, float u, float v)
    {
        switch (key)
        {
            case "cross":
            {
                float d1 = SdSegment(u, v, -0.34f, -0.34f, 0.34f, 0.34f) - 0.075f;
                float d2 = SdSegment(u, v, -0.34f, 0.34f, 0.34f, -0.34f) - 0.075f;
                return SmoothStep(0.03f, -0.03f, Mathf.Min(d1, d2));
            }
            case "circle":
            {
                float d = Mathf.Abs(Mathf.Sqrt(u * u + v * v) - 0.38f) - 0.075f;
                return SmoothStep(0.03f, -0.03f, d);
            }
            case "square":
            {
                float d = Mathf.Abs(SdRoundedBox(u, v, 0.34f, 0.34f, 0.03f)) - 0.072f;
                return SmoothStep(0.03f, -0.03f, d);
            }
            case "triangle":
            {
                float d = Mathf.Abs(SdTriangle(u, v - 0.04f, 0.42f)) - 0.070f;
                return SmoothStep(0.03f, -0.03f, d);
            }
            case "l1": return DrawText2(u, v, 'L', '1');
            case "r1": return DrawText2(u, v, 'R', '1');
            case "l2": return DrawText2(u, v, 'L', '2');
            case "r2": return DrawText2(u, v, 'R', '2');
            case "l3": return DrawText2(u, v, 'L', '3');
            case "r3": return DrawText2(u, v, 'R', '3');
            case "lstick": return DrawStick(u, v, 'L');
            case "rstick": return DrawStick(u, v, 'R');
            case "dpad_up": return DrawDpad(u, v, 0);
            case "dpad_right": return DrawDpad(u, v, 1);
            case "dpad_down": return DrawDpad(u, v, 2);
            case "dpad_left": return DrawDpad(u, v, 3);
            case "dpad": return DrawDpad(u, v, -1);
            case "options":
            {
                float d1 = SdSegment(u, v, -0.34f, 0.18f, 0.34f, 0.18f) - 0.055f;
                float d2 = SdSegment(u, v, -0.34f, 0.0f, 0.34f, 0.0f) - 0.055f;
                float d3 = SdSegment(u, v, -0.34f, -0.18f, 0.34f, -0.18f) - 0.055f;
                return SmoothStep(0.03f, -0.03f, Mathf.Min(d1, Mathf.Min(d2, d3)));
            }
            case "create":
            {
                float d1 = SdSegment(u, v, -0.26f, -0.12f, -0.34f, 0.18f) - 0.045f;
                float d2 = SdSegment(u, v, 0.0f, -0.12f, 0.0f, 0.24f) - 0.045f;
                float d3 = SdSegment(u, v, 0.26f, -0.12f, 0.34f, 0.18f) - 0.045f;
                return SmoothStep(0.03f, -0.03f, Mathf.Min(d1, Mathf.Min(d2, d3)));
            }
            case "touchpad":
            {
                float d = Mathf.Abs(SdRoundedBox(u, v, 0.50f, 0.28f, 0.06f)) - 0.045f;
                return SmoothStep(0.03f, -0.03f, d);
            }
        }
        return 0f;
    }

    static float DrawStick(float u, float v, char ch)
    {
        float ring = Mathf.Abs(Mathf.Sqrt(u * u + v * v) - 0.52f) - 0.05f;
        float c1 = SmoothStep(0.03f, -0.03f, ring);
        float c2 = DrawChar(ch, u * 1.45f, v * 1.45f);
        return Mathf.Max(c1, c2);
    }

    static float DrawDpad(float u, float v, int dir)
    {
        float up = SdRoundedBox(u, v - 0.28f, 0.14f, 0.18f, 0.03f);
        float down = SdRoundedBox(u, v + 0.28f, 0.14f, 0.18f, 0.03f);
        float left = SdRoundedBox(u + 0.28f, v, 0.18f, 0.14f, 0.03f);
        float right = SdRoundedBox(u - 0.28f, v, 0.18f, 0.14f, 0.03f);

        float baseCross = Mathf.Min(Mathf.Min(up, down), Mathf.Min(left, right));
        float baseCov = SmoothStep(0.03f, -0.03f, baseCross) * 0.35f;

        float hi = 10f;
        if (dir == 0) hi = up;
        else if (dir == 1) hi = right;
        else if (dir == 2) hi = down;
        else if (dir == 3) hi = left;
        else hi = baseCross;

        float hiCov = SmoothStep(0.03f, -0.03f, hi);
        return Mathf.Max(baseCov, hiCov);
    }

    static float DrawText2(float u, float v, char a, char b)
    {
        float c1 = DrawChar(a, (u + 0.21f) * 1.4f, v * 1.35f);
        float c2 = DrawChar(b, (u - 0.21f) * 1.4f, v * 1.35f);
        return Mathf.Max(c1, c2);
    }

    static float DrawChar(char ch, float u, float v)
    {
        float d = 10f;
        switch (ch)
        {
            case 'L':
                d = Mathf.Min(SdSegment(u, v, -0.15f, 0.28f, -0.15f, -0.28f),
                              SdSegment(u, v, -0.15f, -0.28f, 0.18f, -0.28f)) - 0.07f;
                break;
            case 'R':
                d = Mathf.Min(SdSegment(u, v, -0.16f, -0.28f, -0.16f, 0.28f),
                    Mathf.Min(SdSegment(u, v, -0.16f, 0.28f, 0.08f, 0.28f),
                    Mathf.Min(SdSegment(u, v, 0.08f, 0.28f, 0.16f, 0.14f),
                    Mathf.Min(SdSegment(u, v, 0.16f, 0.14f, 0.08f, 0.0f),
                    Mathf.Min(SdSegment(u, v, 0.08f, 0.0f, -0.16f, 0.0f),
                              SdSegment(u, v, -0.02f, 0.0f, 0.18f, -0.28f)))))) - 0.065f;
                break;
            case '1':
                d = Mathf.Min(SdSegment(u, v, 0.04f, -0.28f, 0.04f, 0.28f),
                              SdSegment(u, v, 0.04f, 0.28f, -0.12f, 0.14f)) - 0.065f;
                break;
            case '2':
                d = Mathf.Min(SdSegment(u, v, -0.15f, 0.18f, 0.0f, 0.28f),
                    Mathf.Min(SdSegment(u, v, 0.0f, 0.28f, 0.15f, 0.18f),
                    Mathf.Min(SdSegment(u, v, 0.15f, 0.18f, -0.15f, -0.28f),
                              SdSegment(u, v, -0.15f, -0.28f, 0.16f, -0.28f)))) - 0.065f;
                break;
            case '3':
                d = Mathf.Min(SdSegment(u, v, -0.14f, 0.26f, 0.14f, 0.26f),
                    Mathf.Min(SdSegment(u, v, 0.14f, 0.26f, 0.02f, 0.02f),
                    Mathf.Min(SdSegment(u, v, 0.02f, 0.02f, 0.16f, -0.14f),
                    Mathf.Min(SdSegment(u, v, 0.16f, -0.14f, 0.08f, -0.28f),
                              SdSegment(u, v, 0.08f, -0.28f, -0.15f, -0.24f))))) - 0.065f;
                break;
        }
        return SmoothStep(0.03f, -0.03f, d);
    }

    static float SdRoundedBox(float x, float y, float bx, float by, float r)
    {
        float qx = Mathf.Abs(x) - bx + r;
        float qy = Mathf.Abs(y) - by + r;
        float ox = Mathf.Max(qx, 0f);
        float oy = Mathf.Max(qy, 0f);
        return Mathf.Sqrt(ox * ox + oy * oy) + Mathf.Min(Mathf.Max(qx, qy), 0f) - r;
    }

    static float SdSegment(float px, float py, float ax, float ay, float bx, float by)
    {
        float pax = px - ax, pay = py - ay;
        float bax = bx - ax, bay = by - ay;
        float h = Mathf.Clamp01((pax * bax + pay * bay) / (bax * bax + bay * bay));
        float dx = pax - bax * h, dy = pay - bay * h;
        return Mathf.Sqrt(dx * dx + dy * dy);
    }

    static float SdTriangle(float px, float py, float r)
    {
        const float k = 1.7320508f;
        px = Mathf.Abs(px) - r;
        py = py + r / k;
        if (px + k * py > 0f)
        {
            float nx = (px - k * py) * 0.5f;
            float ny = (-k * px - py) * 0.5f;
            px = nx; py = ny;
        }
        px -= Mathf.Clamp(px, -2f * r, 0f);
        return -Mathf.Sqrt(px * px + py * py) * Mathf.Sign(py);
    }

    static float SmoothStep(float a, float b, float x)
    {
        float t = Mathf.Clamp01((x - a) / (b - a));
        return t * t * (3f - 2f * t);
    }

    static Color Blend(Color dst, Color src)
    {
        float a = src.a + dst.a * (1f - src.a);
        if (a <= 0.0001f) return Color.clear;
        return new Color(
            (src.r * src.a + dst.r * dst.a * (1f - src.a)) / a,
            (src.g * src.a + dst.g * dst.a * (1f - src.a)) / a,
            (src.b * src.a + dst.b * dst.a * (1f - src.a)) / a,
            a);
    }

    public int Export(string folder)
    {
        System.IO.Directory.CreateDirectory(folder);
        int count = 0;
        foreach (var pair in ps5Cache)
        {
            if (!pair.Value || !pair.Value.texture) continue;
            string output = System.IO.Path.Combine(folder, "PS5_" + pair.Key + ".png");
            System.IO.File.WriteAllBytes(output, pair.Value.texture.EncodeToPNG());
            count++;
        }
        Debug.Log("[Luz] exportadas PS5: " + count);
        return count;
    }

    public void Restore()
    {
        foreach (var entry in originalBindings)
        {
            if (!entry.Key) continue;
            Sprite[] orig = entry.Value;
            entry.Key.Gamepad_XBox360 = orig[0];
            entry.Key.Gamepad_XBoxOne = orig[1];
            entry.Key.Gamepad_Generic = orig[2];
            entry.Key.Gamepad_Playstation3 = orig[3];
            entry.Key.Gamepad_Playstation4 = orig[4];
        }
        originalBindings.Clear();
        ps5Cache.Clear();
        RefreshDynamicIcons();

        foreach (Sprite s in createdSprites) if (s) UnityEngine.Object.Destroy(s);
        foreach (Texture2D t in createdTextures) if (t) UnityEngine.Object.Destroy(t);
        createdSprites.Clear();
        createdTextures.Clear();
        applied = false;
    }
}
