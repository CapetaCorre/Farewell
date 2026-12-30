using System;
using System.IO;
using System.Collections.Generic;
using UnityEngine;
using Object = UnityEngine.Object;

internal sealed class TextureUpscaler
{
    sealed class Entry
    {
        public Texture2D source;
        public Texture output;
        public readonly List<Material> materials = new List<Material>();
        public string shaderName;
        public int aniso;
        public float rank;
        public bool hero, attempted;
    }

    readonly Dictionary<int,Entry> cache=new Dictionary<int,Entry>();
    readonly Dictionary<Material,Texture> originals=new Dictionary<Material,Texture>();
    readonly Dictionary<Material,Texture> installed=new Dictionary<Material,Texture>();
    readonly Dictionary<string,string> ddsIndex=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
    readonly HashSet<string> dumpedFiles=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    readonly List<Entry> queue=new List<Entry>();
    readonly Queue<Entry> dump=new Queue<Entry>();
    Renderer[] renderers;
    int scan, mode=-1, budget, scene, generation, lastFrame=-1;
    float refresh;
    bool export, ddsIndexed;
    long used;
    Entry pending;
    RenderTexture staging, target;
    ShaderBridge owner;
    string root;
    bool halted;
    int haltedMode, haltedBudget, haltedScene;

    static void Free(Texture t)
    {
        if (!t) return;
        RenderTexture rt=t as RenderTexture;
        if (rt) rt.Release();
        Object.Destroy(t);
    }

    public void Clear()
    {
        if (owner!=null) owner.CancelTexture();
        Free(staging); Free(target);
        staging=target=null; pending=null;
        TexturePolicy.Restore(originals,installed,
            delegate(Material m){ return m ? m.mainTexture : null; },
            delegate(Material m,Texture t){ if(m) m.mainTexture=t; });
        foreach (Entry e in cache.Values)
        {
            if (e.source && e.source.anisoLevel==16) e.source.anisoLevel=e.aniso;
            Free(e.output);
        }
        cache.Clear(); queue.Clear(); dump.Clear();
        ddsIndex.Clear(); dumpedFiles.Clear(); ddsIndexed=false;
        used=0; scan=0; mode=-1; renderers=null; refresh=0; export=false;
    }

    public void TrimForMemoryPressure()
    {
        if (mode <= 0 || (used <= 0 && pending == null)) return;
        // Fica parado ate trocar de mapa ou de opcao. Recomecar na hora enchia a memoria de novo e o
        // ciclo limpar/refazer se repetia a cada 10 s.
        haltedMode = mode; haltedBudget = budget; haltedScene = scene;
        halted = true;
        Clear();
        Debug.LogWarning("[Luz] Pouca memoria: texturas em alta desligadas ate o proximo mapa.");
    }

    void EnsureDdsIndex()
    {
        if (ddsIndexed) return;
        ddsIndexed = true;
        ddsIndex.Clear();
        if (string.IsNullOrEmpty(root)) return;
        string dir = Path.Combine(root, "Textures");
        if (!Directory.Exists(dir)) return;
        try
        {
            string[] files = Directory.GetFiles(dir, "*.dds");
            for (int i = 0; i < files.Length; i++)
            {
                string key = Path.GetFileNameWithoutExtension(files[i]);
                if (!string.IsNullOrEmpty(key) && !ddsIndex.ContainsKey(key))
                    ddsIndex[key] = files[i];
            }
        }
        catch { }
    }

    static string SafeName(Texture t)
    {
        string name=t.name;
        if (String.IsNullOrEmpty(name) || name.Length>160 || name.IndexOfAny(Path.GetInvalidFileNameChars())>=0 ||
            name=="." || name==".." || name.Contains("\t")) return null;
        return name;
    }

    void Bind(Entry e,Material m)
    {
        if (!m || !e.output || m.mainTexture!=e.source) return;
        originals[m]=e.source; installed[m]=e.output;
        m.mainTexture=e.output;
    }

    void Apply(Entry e, Texture output,long bytes)
    {
        output.anisoLevel=16;
        output.filterMode=FilterMode.Trilinear;
        output.wrapMode=e.source.wrapMode;
        output.mipMapBias=-0.35f;
        e.output=output; used+=bytes;
        foreach(Material m in e.materials) Bind(e,m);
    }

    void Inspect(Renderer r,Camera cam)
    {
        if (!r || !(r is MeshRenderer || r is SkinnedMeshRenderer) ||
            r.GetComponentInParent<Canvas>()) return;
        bool hero=r.GetComponentInParent<PlayerCharacter>()!=null;
        float distance=(r.bounds.center-cam.transform.position).sqrMagnitude;
        foreach (Material m in r.sharedMaterials)
        {
            if (!m || !m.shader || !m.HasProperty("_MainTex")) continue;
            string shader=m.shader.name.ToLowerInvariant();
            if (shader.StartsWith("ui/") || shader.Contains("particle") || shader.Contains("skybox") ||
                shader.Contains("lightmap") || shader.Contains("sprite")) continue;
            Texture2D t=m.mainTexture as Texture2D;
            if (!t || t.width<64 || t.height<64 || t.width>1024 || t.height>1024) continue;
            Texture current;
            if(installed.TryGetValue(m,out current) && current==t) continue;
            if (string.IsNullOrEmpty(t.name)) continue;
            string n=t.name.ToLowerInvariant();
            if (n.StartsWith("fw_skin_") || n.StartsWith("fw_acc_") ||
                n.Contains("normal") || n.Contains("lightmap") || n.Contains("bump") ||
                n.EndsWith("_n") || n.EndsWith("_nrm") || n.Contains("cubemap")) continue;
            Entry e;
            int id=t.GetInstanceID();
            if (!cache.TryGetValue(id,out e))
            {
                e=new Entry {source=t, shaderName=m.shader.name, aniso=t.anisoLevel, rank=float.MaxValue};
                cache.Add(id,e);
                t.anisoLevel=16;
            }
            bool priority=hero || n.Contains("crescentrose") || m.name.ToLowerInvariant().Contains("weapon");
            e.hero|=priority;
            e.rank=Math.Min(e.rank,priority ? -2f : r is SkinnedMeshRenderer ? -1f : distance);
            if((mode!=1 || priority) && !e.materials.Contains(m)) e.materials.Add(m);
            if(e.output && (mode!=1 || priority)) Bind(e,m);
        }
    }

    void FinishScan()
    {
        queue.Clear();
        foreach(Entry e in cache.Values)
        {
            if(!e.source) continue;
            if(export) dump.Enqueue(e);
            if(!e.attempted && mode>0 && (mode!=1 || e.hero)) queue.Add(e);
        }
        queue.Sort(delegate(Entry a,Entry b){return b.rank.CompareTo(a.rank);});
        export=false; renderers=null;
        // No modo 0 evita FindObjectsOfType<Renderer>() periodico apos aplicar aniso inicial da cena.
        refresh=(mode==0) ? float.PositiveInfinity : (Time.realtimeSinceStartup+15f);
    }

    bool TryPack(Entry e)
    {
        string name=SafeName(e.source);
        if(name==null) return false;
        EnsureDdsIndex();
        string path;
        if(!ddsIndex.TryGetValue(name, out path)) return false;
        Texture2D t=null;
        try
        {
            TexturePolicy.DDS d;
            using(FileStream s=File.OpenRead(path)) d=TexturePolicy.DDS.Read(s,budget*1048576L-used);
            if(d.dxgiFormat==97 || d.dxgiFormat==98 || d.dxgiFormat==99)
                throw new InvalidDataException("BC7 requer PoC M3");
            t=new Texture2D(d.width,d.height,d.block==8 ? TextureFormat.DXT1 : TextureFormat.DXT5,d.mips>1);
            t.LoadRawTextureData(d.data);
            t.Apply(false,true);
            Apply(e,t,d.data.Length);
            return true;
        }
        catch(Exception ex) { Free(t); Debug.LogWarning("[Luz] "+name+" DDS: "+ex.Message); return false; }
    }

    void StartJob(Entry e)
    {
        e.attempted=true;
        if(!e.source || (mode==3 && TryPack(e)) || !owner.HasCNN) return;
        int w=e.source.width,h=e.source.height;
        // Include staging RGBA8 and both FP16 scratch maps in peak allocation.
        if(!TexturePolicy.Fits(used,TexturePolicy.Bytes(w*2,h*2,0),20L*w*h,budget)) return;
        pending=e;
        staging=new RenderTexture(w,h,0,RenderTextureFormat.ARGB32,RenderTextureReadWrite.Linear);
        target=new RenderTexture(2*w,2*h,0,RenderTextureFormat.ARGB32,RenderTextureReadWrite.Linear);
        target.useMipMap=true; target.generateMips=true;
        target.filterMode=FilterMode.Trilinear; target.anisoLevel=16; target.mipMapBias=-0.35f;
        if(!staging.Create() || !target.Create()) throw new InvalidOperationException("RenderTexture 2x");
        RenderTexture active=RenderTexture.active;
        try { Graphics.Blit(e.source,staging); }
        finally { RenderTexture.active=active; }
        owner.QueueTexture(staging.GetNativeTexturePtr(),target.GetNativeTexturePtr(),w,h);
    }

    void Complete(int status)
    {
        owner.CancelTexture();
        if(status==2 && pending.source)
        {
            Apply(pending,target,TexturePolicy.Bytes(target.width,target.height,0));
            target=null;
        }
        Free(staging); Free(target);
        staging=target=null; pending=null;
    }

    void Dump(Entry e)
    {
        if (!e.source) return;
        string name=SafeName(e.source);
        if(name==null) return;
        string folder=Path.Combine(root,"TextureDump");
        Directory.CreateDirectory(folder);
        int w=e.source.width,h=e.source.height;
        RenderTexture active=RenderTexture.active;
        RenderTexture tmp=RenderTexture.GetTemporary(w,h,0,RenderTextureFormat.ARGB32,RenderTextureReadWrite.Linear);
        Texture2D cpu=null;
        try
        {
            Graphics.Blit(e.source,tmp); RenderTexture.active=tmp;
            cpu=new Texture2D(w,h,TextureFormat.RGBA32,false);
            cpu.ReadPixels(new Rect(0,0,w,h),0,0,false);
            cpu.Apply(false,false);
            Color32[] px=cpu.GetPixels32();
            ulong hash=14695981039346656037UL;
            bool hasAlpha=false;
            int hashSamples=Math.Min(px.Length,1024);
            for(int i=0;i<hashSamples;i++)
            {
                Color32 c=px[i];
                hash=(hash^c.r)*1099511628211UL;
                hash=(hash^c.g)*1099511628211UL;
                hash=(hash^c.b)*1099511628211UL;
                hash=(hash^c.a)*1099511628211UL;
            }
            for(int i=0;i<px.Length;i++)
            {
                if(px[i].a<250) { hasAlpha=true; break; }
            }
            string hashHex=hash.ToString("x16");
            string fileBase=dumpedFiles.Add(name) ? name : (name+"_"+hashHex.Substring(0,8));
            File.WriteAllBytes(Path.Combine(folder,fileBase+".png"),cpu.EncodeToPNG());
            string sh=string.IsNullOrEmpty(e.shaderName) ? "unknown" : e.shaderName.Replace('\t',' ');
            File.AppendAllText(Path.Combine(folder,"manifest.tsv"),
                fileBase+"\t"+w+"\t"+h+"\t"+e.source.GetInstanceID()+"\t"+hashHex+"\t"+
                e.source.wrapMode+"\t"+(hasAlpha?"1":"0")+"\t"+(e.hero?"1":"0")+"\t"+sh+"\n");
        }
        finally
        {
            RenderTexture.active=active;
            RenderTexture.ReleaseTemporary(tmp);
            if(cpu) Object.Destroy(cpu);
        }
    }

    public void Tick(LuzConfig cfg,Camera cam,ShaderBridge bridge)
    {
        if(lastFrame==Time.frameCount) return;
        lastFrame=Time.frameCount;
        try
        {
            int level=UnityEngine.SceneManagement.SceneManager.GetActiveScene().GetHashCode();
            if(halted)
            {
                if(level==haltedScene && cfg.TextureUpscaleMode==haltedMode && cfg.TextureVramBudgetMB==haltedBudget) return;
                halted=false;
            }
            if(mode!=cfg.TextureUpscaleMode || budget!=cfg.TextureVramBudgetMB || level!=scene || generation!=bridge.TextureGeneration)
            {
                Clear(); owner=bridge; scene=level; generation=bridge.TextureGeneration;
                root=Path.Combine(Application.dataPath,"Farewell");
                mode=cfg.TextureUpscaleMode; budget=cfg.TextureVramBudgetMB;
            }
            if(pending!=null)
            {
                int status=owner.TextureStatus;
                if(status==1) return;
                Complete(status);
            }
            if(cfg.DumpSceneTextures)
            {
                cfg.DumpSceneTextures=false;
                string folder=Path.Combine(root,"TextureDump");
                Directory.CreateDirectory(folder);
                dumpedFiles.Clear();
                File.WriteAllText(Path.Combine(folder,"manifest.tsv"),"name\twidth\theight\tinstanceID\thash\twrapMode\thasAlpha\tisHero\tshader\n");
                dump.Clear(); export=true; renderers=null; refresh=0;
            }
            if(dump.Count>0)
            {
                Dump(dump.Dequeue());
                if(dump.Count==0) Debug.Log("[Luz] Texturas exportadas em "+Path.Combine(root,"TextureDump"));
                return;
            }
            if(renderers==null && Time.realtimeSinceStartup>=refresh && (queue.Count==0 || export))
            {
                renderers=Object.FindObjectsOfType<Renderer>(); scan=0;
            }
            if(renderers!=null)
            {
                int end=Math.Min(scan+48,renderers.Length);
                while(scan<end) Inspect(renderers[scan++],cam);
                if(scan==renderers.Length) FinishScan();
            }
            if(queue.Count>0 && !export && dump.Count==0)
            {
                int i=queue.Count-1; Entry e=queue[i]; queue.RemoveAt(i);
                StartJob(e);
            }
        }
        catch(Exception ex)
        {
            if(pending!=null) Complete(-1);
            Debug.LogWarning("[Luz] Texturas: "+ex.Message);
        }
    }
}
