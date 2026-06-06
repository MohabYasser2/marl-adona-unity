using System.Linq;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEngine;

// batchmode build entry for the showdown demo. use the menu item, or from a shell:
//   Unity.exe -batchmode -quit -projectPath <Project> -executeMethod SoccerShowdownBuild.BuildWindows
//rebuilds the model library first so every onnx under Models shows up in the pickers,
//then builds MainMenu + Showdown.
public static class SoccerShowdownBuild
{
    const string k_Exe= "SoccerShowdown.exe";

    [MenuItem("Tools/Soccer/Build Windows Player")]
    public static void BuildWindows()
    {
        ModelLibraryBuilder.Rebuild();   // so the pickers see every checkpoint that's on disk

        var scenes = EditorBuildSettings.scenes
            .Where(s => s.enabled)
            .Select(s => s.path)
            .ToArray();



        if (scenes.Length == 0)
        {
            //build list got cleared somehow, fall back to the two demo scenes
            scenes =new[]
            {
                "Assets/ML-Agents/Examples/Soccer/Scenes/MainMenu.unity",
                "Assets/ML-Agents/Examples/Soccer/Scenes/Showdown.unity",
            };
        }


        //repo root = parent of the Project folder, drop the build next to it
        var projectDir = System.IO.Directory.GetParent(Application.dataPath).FullName;
        var repoRoot = System.IO.Directory.GetParent(projectDir).FullName;
        var outDir =System.IO.Path.Combine(repoRoot,"Builds","SoccerShowdown");
        System.IO.Directory.CreateDirectory(outDir);
        //var outDir = "Builds/Windows";  // was relative, resolved under Project/ not repo root

        var opts =new BuildPlayerOptions
        {


            scenes = scenes,
            locationPathName = System.IO.Path.Combine(outDir, k_Exe),
            target = BuildTarget.StandaloneWindows64,
            options = BuildOptions.None,
        };

        Debug.Log($"[Build] {scenes.Length} scene(s) -> {opts.locationPathName}");
        var summary= BuildPipeline.BuildPlayer(opts).summary;

        if (summary.result == BuildResult.Succeeded)
        {
            Debug.Log($"[Build] OK  {summary.totalSize / (1024 * 1024)} MB  in {summary.totalTime}");
        }


        else
        {
            Debug.LogError($"[Build] FAILED  ({summary.totalErrors} errors)");
            if (Application.isBatchMode) EditorApplication.Exit(1);  //non-zero so the CLI notices
        }
    }
}
