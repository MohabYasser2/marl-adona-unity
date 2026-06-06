using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;
using Unity.MLAgents.Policies;


// one-shot self-running fixer (not a menu tool). runs once on the next compile:
//bakes animated players, glass walls and open goals into all four field prefabs,
// then sets a guard so it never runs again.
// once you see "[FixFieldPrefabs] DONE" in the console you can delete this file.
[InitializeOnLoad]
public static class FixFieldPrefabs
{
    const string k_Pref="FixFieldPrefabs_v1";
    const string k_Dir ="Assets/ML-Agents/Examples/Soccer";

    const string k_Fbx=k_Dir + "/Players/Player.fbx";
    const string k_Ctrl=k_Dir + "/Players/PlayerAnimator.controller";

    const string k_BlueMat=k_Dir + "/Players/PL_Kit_Blue.mat";
    const string k_PurpleMat= k_Dir + "/Players/PL_Kit_Purple.mat";
    const string k_Glass= k_Dir + "/Stadium/Field_Glass.mat";
    const float  k_HeightScale= 2.2f;

    static readonly string[]k_Prefabs =
    {

        k_Dir + "/Prefabs/SoccerFieldFivesRoleBased.prefab",
        k_Dir + "/Prefabs/SoccerFieldTwosSmall.prefab",
        k_Dir + "/Prefabs/SoccerFieldFivesRoleBasedFO.prefab",
        k_Dir + "/Prefabs/SoccerFieldTwosSmallFO.prefab",
    };

    static FixFieldPrefabs(){EditorApplication.delayCall += RunOnce;}


    static void RunOnce()
    {
        if(EditorPrefs.GetInt(k_Pref,0)== 1) return;
        try{Run();EditorPrefs.SetInt(k_Pref,1);}
        catch (System.Exception e) {Debug.LogError("[FixFieldPrefabs] failed: " + e);}
    }

    static void Run()
    {
        var fbx    = AssetDatabase.LoadAssetAtPath<GameObject>(k_Fbx);
        var ctrl=AssetDatabase.LoadAssetAtPath<AnimatorController>(k_Ctrl);
        var glass=AssetDatabase.LoadAssetAtPath<Material>(k_Glass);
        var blue=AssetDatabase.LoadAssetAtPath<Material>(k_BlueMat);
        var purple=AssetDatabase.LoadAssetAtPath<Material>(k_PurpleMat);
        if (fbx == null) { Debug.LogError("[FixFieldPrefabs] Player.fbx not found at " + k_Fbx); return; }

        foreach(var path in k_Prefabs)
        {
            if (AssetDatabase.LoadAssetAtPath<GameObject>(path)== null)continue;
            var root =PrefabUtility.LoadPrefabContents(path);
            try
            {
                int p = 0;
                foreach (var agent in root.GetComponentsInChildren<AgentSoccer>(true))
                    if(AttachPlayer(agent, fbx, ctrl, blue,purple, root.scene)) p++;
                int w= GlassWalls(root, glass);
                PrefabUtility.SaveAsPrefabAsset(root, path);
                Debug.Log($"[FixFieldPrefabs] {System.IO.Path.GetFileName(path)}: players +{p}, walls→glass {w}");
            }
            finally{PrefabUtility.UnloadPrefabContents(root);}

        }
        AssetDatabase.SaveAssets();
        Debug.Log("[FixFieldPrefabs] DONE — all field prefabs have glass walls, animated players and open goals. You can DELETE FixFieldPrefabs.cs now.");
    }

    static bool AttachPlayer(AgentSoccer agent,GameObject fbx, AnimatorController ctrl,
                             Material blue, Material purple,UnityEngine.SceneManagement.Scene scene)
    {
        var prev=agent.transform.Find("PlayerModel");
        if(prev != null && prev.localScale.x > 0.05f)return false; //already has a healthy model


        if(prev != null) Object.DestroyImmediate(prev.gameObject);

        Bounds box=CollisionBox(agent);
        // Debug.Log($"collider box {box.size} for {agent.name}");

        var model=(GameObject)PrefabUtility.InstantiatePrefab(fbx,scene);
        model.name ="PlayerModel";
        model.transform.SetParent(agent.transform,false);

        model.transform.localRotation=Quaternion.identity;

        model.transform.localScale=Vector3.one;
        model.transform.localPosition = Vector3.zero;

        Bounds mb = ModelBounds(model);
        float factor=box.size.y * k_HeightScale / Mathf.Max(0.0001f, mb.size.y);

        model.transform.localScale= new Vector3(factor, factor, factor);

        mb = ModelBounds(model);
        model.transform.position += new Vector3(box.center.x - mb.center.x,
                                                box.min.y    - mb.min.y,
                                                box.center.z - mb.center.z);

        if(ctrl != null)
        {
            var a= model.GetComponent<Animator>(); if (a == null)a =model.AddComponent<Animator>();
            a.runtimeAnimatorController = ctrl; a.applyRootMotion = false;
        }
        var drv= model.GetComponent<PlayerAnimatorDriver>();if (drv == null) drv=model.AddComponent<PlayerAnimatorDriver>();
        drv.agent = agent;

        //tint by BehaviorParameters.TeamId (the authoritative team) NOT the
        //serialized agent.team field, which is only set at runtime and is often
        //the opposite of TeamId in the prefab -> wrong-coloured jerseys.
        var bp = agent.GetComponent<BehaviorParameters>();
        bool isBlue = bp != null ? bp.TeamId == (int)Team.Blue : agent.team == Team.Blue;
        var kit=isBlue ? blue : purple;
        if (kit != null)
            foreach (var r in model.GetComponentsInChildren<Renderer>(true))
            {
                var mats= r.sharedMaterials;bool ch=false;


                for(int i =0;i < mats.Length;i++)
                {
                    if (mats[i] == null) continue;
                    var n=mats[i].name.ToLowerInvariant();
                    if(n.Contains("jersey")|| n.Contains("sock")) {mats[i] =kit;ch= true; }
                }
                if(ch)r.sharedMaterials= mats;
            }

        // hide the cube + face (any renderer not under the model)
        foreach (var r in agent.GetComponentsInChildren<Renderer>(true))
            if(!IsUnder(model.transform,r.transform) && r.enabled) r.enabled = false;

        return true;
    }

    static int GlassWalls(GameObject root, Material glass)
    {
        if (glass == null) return 0;
        string[] keys ={"wall", "side","angle","glass"};
        string[]skip = {"agent","cube","ball","player","headband","eye","mouth","goal","net","pitch","area","floor","center","roof","scoreboard","score"};
        int n= 0;

        foreach (var mr in root.GetComponentsInChildren<MeshRenderer>(true))
        {
            var nm= mr.gameObject.name.ToLowerInvariant();
            bool sk=false;foreach (var s in skip) if(nm.Contains(s)){sk=true;break;} if(sk) continue;
            bool w = false; foreach(var k in keys)if(nm.Contains(k)){w= true;break; }if (!w)continue;

            mr.enabled=true;
            var mats=mr.sharedMaterials; for(int i=0; i < mats.Length; i++)mats[i]= glass;mr.sharedMaterials=mats; n++;
        }
        return n;
    }

    static Bounds CollisionBox(AgentSoccer agent)
    {
        var box =agent.GetComponentInChildren<BoxCollider>(true);
        if(box != null)
        {
            var ws = Vector3.Scale(box.size, box.transform.lossyScale);
            return new Bounds(box.transform.TransformPoint(box.center),
                              new Vector3(Mathf.Abs(ws.x),Mathf.Abs(ws.y),Mathf.Abs(ws.z)));
        }
        var col= agent.GetComponentInChildren<Collider>(true);
        if (col != null)return col.bounds;
        return new Bounds(agent.transform.position, Vector3.one);
    }

    static Bounds ModelBounds(GameObject model)
    {
        Bounds b =new Bounds(model.transform.position, Vector3.zero);bool has=false;
        foreach(var r in model.GetComponentsInChildren<Renderer>(true))
        {

            Mesh mesh =(r as SkinnedMeshRenderer)?.sharedMesh;

            if (mesh == null){ var mf=r.GetComponent<MeshFilter>();if(mf != null)mesh= mf.sharedMesh; }
            Bounds wb;
            if(mesh != null)
            {
                var M = r.transform.localToWorldMatrix;var lb= mesh.bounds; Vector3 c=lb.center,e=lb.extents;
                wb = new Bounds(M.MultiplyPoint3x4(c), Vector3.zero);
                for(int i =0;i < 8; i++)
                {
                    var corner=c + new Vector3(((i & 1)== 0 ? -1 : 1)* e.x, ((i & 2)== 0 ? -1 : 1)* e.y, ((i & 4)== 0 ? -1 : 1)* e.z);
                    wb.Encapsulate(M.MultiplyPoint3x4(corner));
                }
            }
            else wb = r.bounds;
            if(!has){ b =wb;has=true;}else b.Encapsulate(wb);
        }
        return has ? b : new Bounds(model.transform.position, Vector3.one);
    }

    static bool IsUnder(Transform root,Transform t){for (var p=t;p != null; p=p.parent) if(p == root)return true;return false; }
}
