using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

using Unity.MLAgents.Policies;

// menu tool: re-adds the two Showdown field instances from their prefabs and
//wires them into the ShowdownManager (fivesField / twosField). also re-applies
// the cosmetic fixes so they look right right away:
//   perimeter walls -> clear-plastic Field_Glass
//  goal nets -> white Net.mat
//  goal backboards -> team colours (Blue / Purple), goals + walls re-enabled
//run it from the menu: MARL-ADONA > Rebuild Showdown Fields (Showdown scene must be open)
public static class RebuildShowdownFields
{
    //prefab + material GUIDs (stable across the project)
    const string k_FivesPrefab="a3f7c92e1b4d58049e0aa8bcd1f7e91f";//SoccerFieldFivesRoleBasedFO

    const string k_TwosPrefab ="c8f5b2d4e6a9035f1b2c4d6e8f0a1b3c";// SoccerFieldTwosSmallFO
    const string k_Glass       = "67ba409056d982041a1f7acc84485708"; //Field_Glass (clear plastic)

    const string k_Net         = "daad6e777b6e99a46bbcded7cf6816ee"; // Net.mat (white)
    const string k_Blue= "c9fa44c2c3f8ce74ca39a3355ea42631";//AgentBlue
    const string k_Purple ="b0da1813c36914e678ba57f2790424e1";//AgentPurple
    const string k_KitBlue     = "991bd76958c402f4682b7887411dbe3f"; //PL_Kit_Blue  (player jersey)
    const string k_KitPurple = "9b4829db1f740aa4c9b8941d044f9e67";//PL_Kit_Purple


    [MenuItem("MARL-ADONA/Rebuild Showdown Fields")]
    static void Rebuild()
    {
        var scene=SceneManager.GetActiveScene();

        if(!scene.IsValid()|| !scene.isLoaded)
        { Debug.LogError("[RebuildShowdownFields] No scene open. Open Showdown.unity first."); return;}

        var mgr=Object.FindFirstObjectByType<ShowdownManager>(FindObjectsInactive.Include);
        if(mgr == null)
        { Debug.LogError("[RebuildShowdownFields] No ShowdownManager in the open scene. Open Showdown.unity.");return; }

        var fivesPrefab=LoadGo(k_FivesPrefab, "SoccerFieldFivesRoleBasedFO");
        var twosPrefab=LoadGo(k_TwosPrefab,"SoccerFieldTwosSmallFO");
        if(fivesPrefab == null || twosPrefab == null)return;

        var glass=LoadMat(k_Glass,"Field_Glass");
        var net = LoadMat(k_Net,"Net");
        var blue =LoadMat(k_Blue,"AgentBlue");
        var purple= LoadMat(k_Purple,"AgentPurple");

        Undo.IncrementCurrentGroup();
        int group= Undo.GetCurrentGroup();

        // remove whatever is currently wired (avoids duplicates / leftovers)
        if (mgr.fivesField != null) Undo.DestroyObjectImmediate(mgr.fivesField);
        if (mgr.twosField  != null) Undo.DestroyObjectImmediate(mgr.twosField);

        var fives = Spawn(fivesPrefab, "SoccerFieldFives", scene);
        var twos= Spawn(twosPrefab, "SoccerFieldTwos", scene);
        //Debug.Log($"spawned {fives.name} + {twos.name}");

        var kitBlue   = LoadMat(k_KitBlue,   "PL_Kit_Blue");
        var kitPurple = LoadMat(k_KitPurple, "PL_Kit_Purple");

        FixLook(fives, glass,net, blue,purple);
        FixLook(twos, glass, net,blue,purple);
        RetintByTeam(fives, kitBlue, kitPurple);
        RetintByTeam(twos,kitBlue, kitPurple);

        Undo.RecordObject(mgr,"Wire Showdown Fields");

        mgr.fivesField = fives;
        mgr.twosField=twos;
        EditorUtility.SetDirty(mgr);

        EditorSceneManager.MarkSceneDirty(scene);
        EditorSceneManager.SaveScene(scene);
        Undo.CollapseUndoOperations(group);

        Debug.Log("[RebuildShowdownFields] DONE — fivesField + twosField re-added, fixed and wired. Scene saved.");


    }

    static GameObject Spawn(GameObject prefab, string name, Scene scene)
    {
        var go= (GameObject)PrefabUtility.InstantiatePrefab(prefab, scene);
        Undo.RegisterCreatedObjectUndo(go, "Add " + name);
        go.name=name;

        go.transform.SetParent(null,false);

        go.transform.localPosition = Vector3.zero;
        go.transform.localRotation=Quaternion.identity;
        go.transform.localScale     = Vector3.one;
        go.SetActive(true);

        return go;
    }

    //walls -> glass, nets -> net, goal backboards -> team colour; everything enabled.
    static void FixLook(GameObject root, Material glass, Material net, Material blue, Material purple)
    {
        string[]wallKeys ={"wall", "side","angle", "glass" };
        foreach(var mr in root.GetComponentsInChildren<MeshRenderer>(true))
        {
            string raw=mr.gameObject.name;
            string n   = raw.ToLowerInvariant();

            if (raw == "GoalBlue") { SetAll(mr, blue); mr.enabled= true; continue;}
            if(raw == "GoalPurple"){SetAll(mr,purple);mr.enabled= true;continue; }
            if(n.Contains("goalnet")){SetAll(mr, net); mr.enabled=true;continue;}

            // skip pitch / play-area / agents / ball / players etc. for the wall pass
            if(n.Contains("goal")|| n.Contains("area") || n.Contains("pitch")||
                n.Contains("agent")|| n.Contains("cube")|| n.Contains("ball")||
                n.Contains("player")|| n.Contains("floor") || n.Contains("score") ||
                n.Contains("eye")|| n.Contains("mouth"))continue;

            bool isWall = false;
            foreach (var k in wallKeys) if (n.Contains(k)) { isWall = true; break; }
            if (isWall && glass != null){ SetAll(mr, glass);mr.enabled= true; }


        }
    }

    //fix the inverted jersey colours directly in BOTH field prefabs. the kit was
    // originally tinted from AgentSoccer.team (a stale serialized field thats the
    //OPPOSITE of BehaviorParameters.TeamId, the real team). re-tint every player
    //model by TeamId: 0 = Blue, 1 = Purple.
    [MenuItem("MARL-ADONA/Fix Player Kit Colours (Prefabs)")]
    static void FixKitColours()
    {
        var kitBlue= LoadMat(k_KitBlue,"PL_Kit_Blue");
        var kitPurple =LoadMat(k_KitPurple, "PL_Kit_Purple");
        if(kitBlue == null || kitPurple == null)return;

        string[]guids= { k_FivesPrefab, k_TwosPrefab };
        foreach (var guid in guids)
        {
            var path =AssetDatabase.GUIDToAssetPath(guid);
            if(string.IsNullOrEmpty(path)) {Debug.LogError($"[RebuildShowdownFields] prefab guid {guid} not found.");continue;}

            var root=PrefabUtility.LoadPrefabContents(path);
            try
            {
                int n = RetintByTeam(root,kitBlue, kitPurple);
                PrefabUtility.SaveAsPrefabAsset(root, path);
                Debug.Log($"[RebuildShowdownFields] {System.IO.Path.GetFileName(path)}: re-tinted {n} player(s) by TeamId.");

            }
            finally { PrefabUtility.UnloadPrefabContents(root); }
        }
        AssetDatabase.SaveAssets();

        Debug.Log("[RebuildShowdownFields] DONE — kit colours now match TeamId (Blue=0, Purple=1) in both prefabs.");
    }

    //swap every PL_Kit_* material on each agent's player model to match TeamId.
    // returns the number of agents whose kit was corrected.
    static int RetintByTeam(GameObject root, Material kitBlue, Material kitPurple)
    {
        if(kitBlue == null || kitPurple == null)return 0;
        int fixedCount = 0;
        foreach (var bp in root.GetComponentsInChildren<BehaviorParameters>(true))
        {
            Material want = bp.TeamId == (int)Team.Blue ? kitBlue : kitPurple;
            bool changedAgent= false;
            foreach(var r in bp.GetComponentsInChildren<Renderer>(true))
            {
                var mats= r.sharedMaterials;bool ch = false;
                for(int i= 0;i < mats.Length;i++)
                    if((mats[i]== kitBlue || mats[i]== kitPurple)&& mats[i]!= want)
                    {mats[i]=want; ch=true;}
                if (ch) { r.sharedMaterials = mats; changedAgent = true;}
            }
            if(changedAgent) fixedCount++;
        }
        return fixedCount;
    }

    static void SetAll(Renderer r,Material m)
    {

        if (m == null)return;

        var mats=r.sharedMaterials;
        for(int i=0; i < mats.Length; i++) mats[i] =m;
        r.sharedMaterials =mats;
    }

    static GameObject LoadGo(string guid,string label)
    {
        var path=AssetDatabase.GUIDToAssetPath(guid);
        var go = string.IsNullOrEmpty(path) ? null : AssetDatabase.LoadAssetAtPath<GameObject>(path);
        if (go == null) Debug.LogError($"[RebuildShowdownFields] prefab '{label}' (guid {guid}) not found.");
        return go;
    }

    static Material LoadMat(string guid,string label)
    {
        var path= AssetDatabase.GUIDToAssetPath(guid);
        var m=string.IsNullOrEmpty(path)? null : AssetDatabase.LoadAssetAtPath<Material>(path);
        if(m == null) Debug.LogWarning($"[RebuildShowdownFields] material '{label}' (guid {guid}) not found — skipping that swap.");
        return m;
    }
}
