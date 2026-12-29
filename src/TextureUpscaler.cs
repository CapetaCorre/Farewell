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
        public int aniso;
        public float rank;
        public bool hero, attempted;
    }

    readonly Dictionary<int,Entry> cache=new Dictionary<int,Entry>();
    readonly Dictionary<Material,Texture> originals=new Dictionary<Material,Texture>();
    readonly Dictionary<Material,Texture> installed=new Dictionary<Material,Texture>();
    readonly List<Entry> queue=new List<Entry>();
    readonly Queue<Entry> dump=new Queue<Entry>();
    Renderer[] renderers;
    int scan, mode=-1, budget, scene, generation, lastFrame=-1;
    float refresh;
    bool export;
    long used;
    Entry pending;
    RenderTexture staging, target;
    ShaderBridge owner;
    string root;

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
        used=0; scan=0; mode=-1; renderers=null; refresh=0; export=false;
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
            string n=t.name.ToLowerInvariant();
            if (n.Contains("normal") || n.Contains("lightmap") || n.Contains("bump") ||
                n.EndsWith("_n") || n.EndsWith("_nrm") || n.Contains("cubemap")) continue;
            Entry e;
            int id=t.GetInstanceID();
            if (!cache.TryGetValue(id,out e))
            {
                e=new Entry {source=t, aniso=t.anisoLevel, rank=float.MaxValue};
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
        export=false; renderers=null; refresh=Time.realtimeSinceStartup+8f;
    }

    bool TryPack(Entry e)
    {
        string name=SafeName(e.source);
        if(name==null) return false;
        string path=Path.Combine(Path.Combine(root,"Textures"),name+".dds");
        if(!File.Exists(path)) return false;
        Texture2D t=null;
        try
        {
            TexturePolicy.DDS d;
            using(FileStream s=File.OpenRead(path)) d=TexturePolicy.DDS.Read(s,budget*1048576L-used);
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
        RenderTexture tmp=RenderTexture.GetTemporary(w,h,0,RenderTextureFormat.ARGB32);
        Texture2D cpu=null;
        try
        {
            Graphics.Blit(e.source,tmp); RenderTexture.active=tmp;
            cpu=new Texture2D(w,h,TextureFormat.RGBA32,false);
            cpu.ReadPixels(new Rect(0,0,w,h),0,0,false);
            cpu.Apply(false,false);
            File.WriteAllBytes(Path.Combine(folder,name+".png"),cpu.EncodeToPNG());
            File.AppendAllText(Path.Combine(folder,"manifest.tsv"),name+"\t"+w+"\t"+h+"\t"+e.source.GetInstanceID()+"\n");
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
                File.WriteAllText(Path.Combine(folder,"manifest.tsv"),"name\twidth\theight\tinstanceID\n");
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
