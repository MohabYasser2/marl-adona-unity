using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;


// decides what loads when you hit Play, based on whats open:
//  MainMenu or Showdown open -> boot through MainMenu (normal game flow + MatchConfig)
// anything else -> just play the open scene as-is (training/test scenes)
// overrides Unity's global "Play Mode Start Scene" every time, so training a
//tiled field scene doesnt pop the menu anymore.
[InitializeOnLoad]
public static class PlayModeStartSceneRouter
{
    const string k_MainMenuPath="Assets/ML-Agents/Examples/Soccer/Scenes/MainMenu.unity";

    //scenes that should boot via the MainMenu instead of playing directly
    static readonly string[] k_BootThroughMenu = {"MainMenu","Showdown"};


    static PlayModeStartSceneRouter()
    {
        EditorApplication.playModeStateChanged += OnPlayModeChanged;

    }

    static void OnPlayModeChanged(PlayModeStateChange state)
    {
        //only act in the instant before we enter play mode
        if (state != PlayModeStateChange.ExitingEditMode)return;

        string active =SceneManager.GetActiveScene().name;

        bool bootMenu=false;

        foreach (var n in k_BootThroughMenu)
            if (active == n) { bootMenu = true; break; }

        if (bootMenu)
        {

            var menu=AssetDatabase.LoadAssetAtPath<SceneAsset>(k_MainMenuPath);
            if(menu != null)
            {
                EditorSceneManager.playModeStartScene =menu;
                return;
            }
            Debug.LogWarning($"[PlayModeStartSceneRouter] MainMenu scene not found at {k_MainMenuPath}; playing open scene instead.");
        }

        //play whatever scene is currently open (no forced start scene)
        EditorSceneManager.playModeStartScene=null;
    }
}
