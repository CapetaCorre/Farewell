using System;
using System.IO;
using System.Globalization;
using UnityEngine;

internal sealed class FarewellMotion
{
    public static readonly string[] States = {"Idle","Move","Dodge","Air","Attack","Victory","Special"};
    readonly float[][,] curves = new float[7][,];
    readonly float[] pose = new float[6];
    readonly string[] bones;
    readonly Quaternion[] offset;
    public readonly ArmoryWeaponBinding Binding;
    public string State = "Idle";
    public bool Loaded { get { return curves[0] != null; } }

    public FarewellMotion(string folder, string[] slots, ArmoryWeaponBinding binding)
    {
        Binding = binding;
        bones = slots;
        offset = new Quaternion[slots.Length];
        for (int i=0;i<slots.Length;i++) offset[i] = Quaternion.identity;
        if (string.IsNullOrEmpty(folder)) return;
        string path = Path.Combine(folder,"anims.ini");
        if (!File.Exists(path)) return;
        try
        {
            foreach (string line in File.ReadAllLines(path))
            {
                int eq = line.IndexOf('=');
                if (eq < 1) continue;
                int state = Array.IndexOf(States,line.Substring(0,eq).Trim());
                if (state < 0) continue;
                string[] keys = line.Substring(eq+1).Split('|');
                if (keys.Length < 2) continue;
                float[,] data = new float[keys.Length,6];
                bool ok = true;
                for (int k=0;k<keys.Length && ok;k++)
                {
                    string[] fields = keys[k].Split(',');
                    ok = fields.Length == 6;
                    for (int j=0;j<6 && ok;j++)
                        ok = float.TryParse(fields[j],NumberStyles.Float,CultureInfo.InvariantCulture,out data[k,j])
                            && Mathf.Abs(data[k,j]) <= 120;
                }
                if (ok) curves[state] = data;
                else Debug.LogWarning("Farewell: curva inválida em "+path);
            }
        }
        catch (IOException e) { Debug.LogWarning("Farewell: "+e.Message); }
        catch (UnauthorizedAccessException e) { Debug.LogWarning("Farewell: "+e.Message); }
    }

    public void Apply(Transform[] proxy, int state, float phase, SkinAnimPreset preset, float weight, bool tired)
    {
        State = States[state];
        bool attack = state==4 || state==6;
        float[,] curve = curves[state] ?? (state==6 ? curves[4] : null);
        if (phase<0) phase = Time.time * (state==1 ? 1.7f : .75f);
        float t = attack || state==2 || state==5 ? Mathf.Clamp01(phase) : Mathf.Repeat(phase,1);
        Array.Clear(pose,0,6);
        if (curve!=null)
        {
            float f = t*(curve.GetLength(0)-1);
            int a = Mathf.Min((int)f,curve.GetLength(0)-2);
            for (int j=0;j<6;j++) pose[j] = Mathf.Lerp(curve[a,j],curve[a+1,j],f-a);
        }
        if (tired && state<=1)
        {
            pose[0]+=10+4*Mathf.Sin(Time.time*6);
            pose[5]+=22;
        }
        if (state==6) { pose[0]-=13; pose[2]*=.4f; }
        float blend = 1-Mathf.Exp(-Mathf.Max(6,preset.Smoothness*2)*Time.deltaTime);
        bool both = Binding.Grip!="Single";
        for (int i=0;i<bones.Length;i++)
        {
            if (!proxy[i]) continue;
            Vector3 v = Vector3.zero;
            bool left = bones[i]=="l upperarm" || bones[i]=="l forearm";
            bool locked = false;
            switch (bones[i])
            {
                case "spine1": v = new Vector3(pose[0],pose[1],0)*preset.TorsoTilt*(attack?.4f:1); break;
                case "head": v = new Vector3(-pose[0]*.45f,-pose[1]*.4f,pose[2])*preset.HeadBob; break;
                case "l upperarm": case "r upperarm": case "l forearm": case "r forearm":
                    locked = attack && (both || left==(Binding.AttachBone=="L Hand"));
                    float sign = left ? -1 : 1;
                    v = bones[i].EndsWith("forearm",StringComparison.Ordinal)
                        ? new Vector3(0,-sign*pose[5],0) : new Vector3(0,0,sign*pose[left?3:4]);
                    v *= preset.ArmSwing;
                    break;
                default: continue;
            }
            offset[i] = locked ? Quaternion.identity : Quaternion.Slerp(offset[i],Quaternion.Euler(v*weight),blend);
            proxy[i].localRotation *= offset[i];
        }
    }
}
