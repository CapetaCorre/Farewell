using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

// Neve da missao: rastro que afunda onde se pisa e mascara que tira os personagens do acumulo.
// O mapa cobre 40 m em volta da camera e e lido com repeticao (mundo mod 40 m), entao andar nao
// obriga a copiar nada: so as faixas novas sao limpas. O shader usa os mesmos numeros.
internal sealed class SnowTrail
{
    const int Res = 1024;
    const float Size = 40f, Texel = Size / Res;
    const byte Flat = 64; // abaixo = borda levantada, acima = afundado
    const float Step = 1f / 30f;
    const int RowsPerStep = 32;

    sealed class Walker
    {
        public BaseCharacter Who;
        public Renderer[] Parts;
        public int[] Submeshes;
        public Transform[] Feet;
        public Vector3[] Last;
        public bool[] Down;
        public float Scale, NextScan;
    }

    // Boneco do modo foto: entra so na mascara, nao deixa pegada.
    public static GameObject PhotoActor;

    readonly Dictionary<BaseCharacter, Walker> walkers = new Dictionary<BaseCharacter, Walker>();
    readonly List<BaseCharacter> gone = new List<BaseCharacter>();
    readonly byte[] data = new byte[Res * Res];
    GameObject lastPhotoActor;
    Renderer[] photoParts;
    int[] photoSubmeshes;
    Texture2D tex;
    RenderTexture mask;
    CommandBuffer cmd;
    Camera cam;
    Material maskMat;
    bool maskTried, dirty, uploaded;
    float nextUpload;
    int cx, cz, refillRow;
    bool centered;
    float clock;

    public Texture Trail { get { return tex; } }
    public Texture Mask { get { return mask; } }

    public void Update(Camera c, int w, int h, float dt)
    {
        if (!tex)
        {
            tex = new Texture2D(Res, Res, TextureFormat.Alpha8, false, true);
            tex.wrapMode = TextureWrapMode.Repeat;
            tex.filterMode = FilterMode.Point;
            Clear();
        }
        Collect();
        UpdateMask(c, w, h);
        Recenter(c.transform.position);
        clock += dt;
        if (clock >= Step)
        {
            clock = Mathf.Min(clock - Step, Step);
            Refill();
            foreach (Walker wk in walkers.Values) Press(wk, c.transform.position);
        }
        // 1 MB por envio: andando na neve isso ia para a placa em todo quadro, embora o rastro so mude 30x/s.
        if (!dirty || (uploaded && Time.unscaledTime < nextUpload)) return;
        dirty = false;
        uploaded = true;
        nextUpload = Time.unscaledTime + Step;
        tex.LoadRawTextureData(data);
        tex.Apply(false, false);
    }

    void Clear()
    {
        for (int i = 0; i < data.Length; i++) data[i] = Flat;
        dirty = true;
    }

    // ---- Quem anda ----

    void Collect()
    {
        GameManager gm = GameBridge.GameManager;
        if (gm != null && gm.Entities != null)
            for (int i = 0; i < gm.Entities.Count; i++) Track(gm.Entities[i] as BaseCharacter);
        List<PlayerCharacter> players = GameBridge.GetAllPlayers();
        for (int i = 0; i < players.Count; i++) Track(players[i]);

        gone.Clear();
        foreach (KeyValuePair<BaseCharacter, Walker> kv in walkers)
            if (!kv.Key) gone.Add(kv.Key);
        for (int i = 0; i < gone.Count; i++) walkers.Remove(gone[i]);
    }

    void Track(BaseCharacter who)
    {
        if (!who || !who.gameObject.activeInHierarchy) return;
        Walker wk;
        if (!walkers.TryGetValue(who, out wk))
        {
            wk = new Walker { Who = who };
            walkers[who] = wk;
            FindFeet(wk);
        }
        if (Time.time < wk.NextScan) return;
        // Skins e armas podem trocar no meio da partida.
        wk.NextScan = Time.time + 1f;
        CacheRenderers(who.gameObject, true, out wk.Parts, out wk.Submeshes);
    }

    static void CacheRenderers(GameObject root, bool includeInactive, out Renderer[] parts, out int[] submeshes)
    {
        Renderer[] raw = root.GetComponentsInChildren<Renderer>(includeInactive);
        int count = 0;
        for (int i = 0; i < raw.Length; i++)
            if (raw[i] is SkinnedMeshRenderer || raw[i] is MeshRenderer) count++;
        parts = new Renderer[count];
        submeshes = new int[count];
        int idx = 0;
        for (int i = 0; i < raw.Length; i++)
        {
            Renderer r = raw[i];
            if (!(r is SkinnedMeshRenderer) && !(r is MeshRenderer)) continue;
            parts[idx] = r;
            Material[] mats = r.sharedMaterials;
            submeshes[idx] = mats != null ? mats.Length : 0;
            idx++;
        }
    }

    static void FindFeet(Walker wk)
    {
        List<Transform> feet = new List<Transform>();
        bool grimm = wk.Who is GrimmCharacter;
        foreach (Transform t in wk.Who.GetComponentsInChildren<Transform>(true))
        {
            string n = t.name;
            if (n.EndsWith(" L Foot", StringComparison.OrdinalIgnoreCase) || n.EndsWith(" R Foot", StringComparison.OrdinalIgnoreCase)
                || (grimm && (n.EndsWith(" L Hand", StringComparison.OrdinalIgnoreCase) || n.EndsWith(" R Hand", StringComparison.OrdinalIgnoreCase))))
                feet.Add(t);
        }
        if (feet.Count == 0) feet.Add(wk.Who.transform);
        wk.Feet = feet.ToArray();
        wk.Last = new Vector3[feet.Count];
        wk.Down = new bool[feet.Count];
        float height = 1.7f;
        foreach (SkinnedMeshRenderer r in wk.Who.GetComponentsInChildren<SkinnedMeshRenderer>())
            height = Mathf.Max(height, r.bounds.size.y);
        wk.Scale = Mathf.Clamp(height / 1.7f, 1f, 2.2f);
    }

    // ---- Mascara ----

    void UpdateMask(Camera c, int w, int h)
    {
        if (!maskTried)
        {
            maskTried = true;
            Shader sh = Shader.Find("Hidden/Internal-DepthNormalsTexture");
            if (sh && sh.isSupported) maskMat = new Material(sh) { hideFlags = HideFlags.HideAndDontSave };
            else Debug.LogWarning("[Luz] Mascara da neve indisponivel: a neve tambem cobre os personagens.");
        }
        if (!maskMat) return;
        if (!mask || mask.width != w || mask.height != h)
        {
            ReleaseMask();
            mask = new RenderTexture(w, h, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear);
            mask.filterMode = FilterMode.Point;
            mask.Create();
        }
        if (cam != c)
        {
            DetachCamera();
            cam = c;
            cmd = new CommandBuffer { name = "Farewell_SnowMask" };
            cam.AddCommandBuffer(CameraEvent.AfterForwardOpaque, cmd);
        }
    }

    // Chamado antes do culling: a lista de renderers muda a cada quadro.
    public void BuildMask()
    {
        if (cmd == null || !mask) return;
        cmd.Clear();
        cmd.SetRenderTarget(mask);
        cmd.ClearRenderTarget(true, true, Color.white);
        foreach (Walker wk in walkers.Values)
        {
            if (wk.Who && wk.Parts != null) DrawParts(wk.Parts, wk.Submeshes);
        }
        if (PhotoActor != lastPhotoActor)
        {
            lastPhotoActor = PhotoActor;
            if (PhotoActor) CacheRenderers(PhotoActor, false, out photoParts, out photoSubmeshes);
            else { photoParts = null; photoSubmeshes = null; }
        }
        if (PhotoActor && photoParts != null) DrawParts(photoParts, photoSubmeshes);
        cmd.SetRenderTarget(BuiltinRenderTextureType.CameraTarget);
    }

    void DrawParts(Renderer[] parts, int[] submeshes)
    {
        for (int i = 0; i < parts.Length; i++)
        {
            Renderer r = parts[i];
            if (!r || !r.enabled || !r.isVisible || !r.gameObject.activeInHierarchy) continue;
            int n = submeshes[i];
            for (int s = 0; s < n; s++) cmd.DrawRenderer(r, maskMat, s, 0);
        }
    }

    // ---- Mapa ----

    static int Wrap(int v) { return v & (Res - 1); }

    void Recenter(Vector3 p)
    {
        int nx = Mathf.FloorToInt(p.x / Texel), nz = Mathf.FloorToInt(p.z / Texel);
        if (!centered || Mathf.Abs(nx - cx) >= Res || Mathf.Abs(nz - cz) >= Res)
        {
            if (centered) Clear();
            centered = true;
            cx = nx;
            cz = nz;
            return;
        }
        while (cx != nx)
        {
            int d = nx > cx ? 1 : -1;
            cx += d;
            int col = Wrap(cx + (d > 0 ? Res / 2 - 1 : -Res / 2));
            for (int z = 0; z < Res; z++) data[z * Res + col] = Flat;
            dirty = true;
        }
        while (cz != nz)
        {
            int d = nz > cz ? 1 : -1;
            cz += d;
            int row = Wrap(cz + (d > 0 ? Res / 2 - 1 : -Res / 2)) * Res;
            for (int x = 0; x < Res; x++) data[row + x] = Flat;
            dirty = true;
        }
    }

    // A neve que cai tapa o rastro aos poucos: pegada funda some em cerca de 1 min e meio.
    void Refill()
    {
        for (int r = 0; r < RowsPerStep; r++)
        {
            int start = refillRow * Res;
            for (int i = start; i < start + Res; i++)
            {
                byte v = data[i];
                if (v == Flat) continue;
                data[i] = v > Flat ? (byte)Mathf.Max(Flat, v - 3) : (byte)(v + 1);
                dirty = true;
            }
            refillRow = (refillRow + 1) % Res;
        }
    }

    void Press(Walker wk, Vector3 eye)
    {
        if (!wk.Who || wk.Feet == null) return;
        Transform root = wk.Who.transform;
        Vector3 off = root.position - eye;
        bool ok = wk.Who.IsGrounded && off.x * off.x + off.z * off.z < 17f * 17f;
        for (int i = 0; i < wk.Feet.Length; i++)
        {
            Transform f = wk.Feet[i];
            bool down = ok && f && f.position.y - root.position.y < 0.2f * wk.Scale;
            if (down)
            {
                Vector3 p = f.position + root.forward * (0.07f * wk.Scale);
                Vector3 from = wk.Down[i] && (p - wk.Last[i]).sqrMagnitude < 1f ? wk.Last[i] : p;
                float len = Vector3.Distance(from, p);
                int steps = Mathf.Clamp(Mathf.CeilToInt(len / 0.08f), 1, 12);
                for (int s = 1; s <= steps; s++)
                    Stamp(Vector3.Lerp(from, p, s / (float)steps), root.forward, 0.17f * wk.Scale, 0.09f * wk.Scale);
                wk.Last[i] = p;
            }
            wk.Down[i] = down;
        }
    }

    void Stamp(Vector3 p, Vector3 dir, float halfLen, float halfWid)
    {
        dir.y = 0f;
        dir = dir.sqrMagnitude > 0.001f ? dir.normalized : Vector3.forward;
        int px = Mathf.FloorToInt(p.x / Texel), pz = Mathf.FloorToInt(p.z / Texel);
        int reach = Mathf.CeilToInt(halfLen * 1.6f / Texel);
        for (int z = pz - reach; z <= pz + reach; z++)
        {
            int row = Wrap(z) * Res;
            for (int x = px - reach; x <= px + reach; x++)
            {
                float dx = (x + 0.5f) * Texel - p.x, dz = (z + 0.5f) * Texel - p.z;
                float a = (dx * dir.x + dz * dir.z) / halfLen, b = (dx * dir.z - dz * dir.x) / halfWid;
                float dSq = a * a + b * b;
                if (dSq >= 2.4025f) continue;
                float d = Mathf.Sqrt(dSq);
                int i = row + Wrap(x);
                byte old = data[i];
                if (d < 1f)
                {
                    float t = Mathf.Clamp01((1f - d) / 0.45f);
                    byte v = (byte)(Flat + 1 + 190f * t * t * (3f - 2f * t));
                    if (v > old) data[i] = v;
                }
                else if (old <= Flat)
                {
                    // Neve empurrada para a beirada.
                    byte v = (byte)(Flat - 46f * Mathf.Sin((d - 1f) / 0.55f * Mathf.PI));
                    if (v < old) data[i] = v;
                }
            }
        }
        dirty = true;
    }

    // ---- Fim ----

    void DetachCamera()
    {
        if (cmd != null)
        {
            if (cam) cam.RemoveCommandBuffer(CameraEvent.AfterForwardOpaque, cmd);
            cmd.Dispose();
            cmd = null;
        }
        cam = null;
    }

    void ReleaseMask()
    {
        if (!mask) return;
        mask.Release();
        UnityEngine.Object.Destroy(mask);
        mask = null;
    }

    public void Dispose()
    {
        DetachCamera();
        ReleaseMask();
        if (tex) UnityEngine.Object.Destroy(tex);
        if (maskMat) UnityEngine.Object.Destroy(maskMat);
        tex = null;
        maskMat = null;
        lastPhotoActor = null;
        photoParts = null;
        photoSubmeshes = null;
        maskTried = centered = false;
        walkers.Clear();
    }
}
