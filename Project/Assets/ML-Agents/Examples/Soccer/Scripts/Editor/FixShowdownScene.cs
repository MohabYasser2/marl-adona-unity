using System.Collections.Generic;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

using UnityEngine.Rendering;

// One-click Showdown scene fix-ups (no Unity MCP needed):
//  - force-reimports Stadium.fbx (new field: colors, grass, no parking, rounded pitch lines)
// - guarantees the brand recolour by reassigning the stadium renderers to project .mat
//     assets (works even when the FBX material import caches old colours)
//  - drops the MARL-ADONA logo as a flat quad at the pitch centre (Unity-side, not Blender)
//  - assigns the bright-blue skybox + a Directional Light "Sun"
//
//  Tools ▸ Soccer ▸ Fix Showdown Scene (Field + Sky + Sun)
public static class FixShowdownScene
{
    const string k_Dir = "Assets/ML-Agents/Examples/Soccer";

    const string k_Stadium =k_Dir + "/Stadium/Stadium.fbx";
    const string k_Sky=k_Dir + "/Materials/SoccerSky.mat";

    const string k_Logo = k_Dir + "/Resources/MarladonaLogo.png";
    const string k_Showdown= k_Dir + "/Scenes/Showdown.unity";
    const string k_Brand=k_Dir + "/Stadium/Brand";

    //(substring to match in the material name, brand .mat name, colour)
    static readonly(string key, string asset,Color col)[]k_Recolor=
    {
        ("seatred","GA_SeatRed",new Color(0.176f, 0.424f, 0.965f)),// team blue
        ("seatgold", "GA_SeatGold", new Color(0.478f, 0.247f, 0.878f)),  //team purple
        ("ribbon",   "GA_Ribbon",   new Color(0f,     0.76f,  0.85f)),   // cyan ring
        ("cyan","GA_Cyan",new Color(0f,0.76f,0.85f)),//brand cyan
        ("navy","GA_Navy", new Color(0.043f,0.106f, 0.227f)), //navy
        ("orange","GA_Orange", new Color(0.043f,0.106f,0.227f)), //-> navy
    };


    [MenuItem("Tools/Soccer/Fix Showdown Scene (Field + Sky + Sun)")]
    public static void Fix()
    {
        AssetDatabase.ImportAsset(k_Stadium,
            ImportAssetOptions.ForceUpdate | ImportAssetOptions.ForceSynchronousImport);


        if (!System.IO.File.Exists(k_Showdown)) { Debug.LogError("[Fix] Showdown scene missing."); return; }
        var scene=EditorSceneManager.OpenScene(k_Showdown,OpenSceneMode.Single);

        //brand materials
        if(!AssetDatabase.IsValidFolder(k_Brand)) AssetDatabase.CreateFolder(k_Dir + "/Stadium","Brand");
        var brand =new List<(string key,Material mat)>();
        foreach(var(key, asset,col)in k_Recolor)
        {
            string path = k_Brand + "/" + asset + ".mat";
            var m=AssetDatabase.LoadAssetAtPath<Material>(path);
            if(m == null){ m= new Material(Shader.Find("Standard"));AssetDatabase.CreateAsset(m, path); }
            m.color=col;EditorUtility.SetDirty(m);
            brand.Add((key,m));
        }
        AssetDatabase.SaveAssets();

        // reassign matching materials on every renderer (substring, case-insensitive)
        int swapped= 0;
        Renderer pitch= null;
        foreach (var r in Object.FindObjectsByType<Renderer>(FindObjectsInactive.Include,FindObjectsSortMode.None))
        {
            var mats=r.sharedMaterials;
            bool changed =false;
            for (int i = 0; i < mats.Length; i++)
            {
                if(mats[i]== null)continue;
                string n = mats[i].name.ToLowerInvariant();
                if(pitch == null && n.Contains("pitch")) pitch= r;
                foreach (var (key, mat) in brand)
                    if (n.Contains(key)) { mats[i] = mat; changed = true; swapped++; break; }
            }

            if(changed)r.sharedMaterials = mats;
        }

        //Debug.Log($"rebranded {swapped} material slots");
        AddCenterLogo(pitch);

        //sky + sun
        var sky=AssetDatabase.LoadAssetAtPath<Material>(k_Sky);
        if(sky != null) RenderSettings.skybox=sky;
        RenderSettings.ambientMode =AmbientMode.Skybox;
        RenderSettings.fog=false;



        Light sun =null;
        foreach(var l in Object.FindObjectsByType<Light>(FindObjectsSortMode.None))
            if(l.type == LightType.Directional) {sun = l; break;}
        if (sun == null) { var go = new GameObject("Sun"); sun =go.AddComponent<Light>();sun.type = LightType.Directional;}
        sun.intensity = 1.25f; sun.color=new Color(1f,0.97f,0.9f); sun.shadows= LightShadows.Soft;
        sun.transform.rotation=Quaternion.Euler(48f,-28f,0f);

        RenderSettings.sun = sun;


        DynamicGI.UpdateEnvironment();
        EditorSceneManager.MarkSceneDirty(scene);
        EditorSceneManager.SaveScene(scene, k_Showdown);
        Debug.Log($"[Fix] Showdown updated: reimported, {swapped} material slot(s) rebranded, logo + skybox + sun set.");

    }

    static void AddCenterLogo(Renderer pitch)
    {
        var tex = AssetDatabase.LoadAssetAtPath<Texture2D>(k_Logo);
        if (tex == null) { Debug.LogWarning("[Fix] Logo texture not found at " + k_Logo); return; }

        var existing= GameObject.Find("PitchLogo");
        var quad= existing != null ? existing : GameObject.CreatePrimitive(PrimitiveType.Quad);
        quad.name = "PitchLogo";
        var col =quad.GetComponent<Collider>();if(col != null) Object.DestroyImmediate(col);

        // place flat at pitch centre, facing up
        Vector3 center=pitch != null ? pitch.bounds.center : Vector3.zero;
        float span= pitch != null ? Mathf.Min(pitch.bounds.size.x,pitch.bounds.size.z): 6f;
        quad.transform.position=new Vector3(center.x,(pitch != null ? pitch.bounds.max.y : 0f)+ 0.05f, center.z);
        quad.transform.rotation = Quaternion.Euler(90f,0f, 0f);
        float s = span * 0.32f;
        quad.transform.localScale=new Vector3(s, s,1f);



        var mr = quad.GetComponent<MeshRenderer>();
        var lmat=new Material(Shader.Find("Unlit/Transparent"));
        lmat.mainTexture= tex;
        mr.sharedMaterial= lmat;
        mr.shadowCastingMode =ShadowCastingMode.Off;
        mr.receiveShadows = false;
    }
}
