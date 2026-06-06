using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

using UnityEditor;
using UnityEngine;
using Unity.InferenceEngine;


// Scans Soccer/Models for .onnx files and (re)builds Resources/ModelLibrary.asset
//so the MainMenu model pickers and the Play-Yourself AI can find trained models.
//
//   Tools ▸ Soccer ▸ Rebuild Model Library
//
//Layout it understands:
//  Models/2v2/<FullyObservable|PartiallyObservable>/Team_<FO|PO>_ep<N>.onnx
//  Models/5v5/<FO|PO folder>/<Goalie|Defender|Striker>/<Role>_<FO|PO>_ep<N>.onnx
//  Models/5v5/<FO|PO folder>/<Goalie|Defender|Striker>/<Role>-<StepCount>.onnx
public static class ModelLibraryBuilder
{
    const string k_Dir="Assets/ML-Agents/Examples/Soccer";

    const string k_ModelsDir = k_Dir + "/Models";
    const string k_AssetPath =k_Dir + "/Resources/ModelLibrary.asset";

    [MenuItem("Tools/Soccer/Rebuild Model Library")]
    public static void Rebuild()
    {
        Directory.CreateDirectory(k_Dir + "/Resources");

        var lib =AssetDatabase.LoadAssetAtPath<ModelLibrary>(k_AssetPath);

        if(lib == null)
        {
            lib =ScriptableObject.CreateInstance<ModelLibrary>();

            AssetDatabase.CreateAsset(lib,k_AssetPath);
        }
        lib.entries.Clear();

        if (!Directory.Exists(k_ModelsDir))
        {
            Debug.LogWarning("[ModelLibrary] No Models folder at " + k_ModelsDir);
            EditorUtility.SetDirty(lib); AssetDatabase.SaveAssets();
            return;
        }

        foreach (var raw in Directory.GetFiles(k_ModelsDir, "*.onnx",SearchOption.AllDirectories))
        {
            string path= raw.Replace('\\','/');
            var model = AssetDatabase.LoadAssetAtPath<ModelAsset>(path);
            if (model == null) continue;

            string lower=path.ToLowerInvariant();
            string file=Path.GetFileNameWithoutExtension(path);

            var e=new ModelLibrary.Entry { model=model};

            // players (from folder)
            e.players =lower.Contains("/5v5/")? ModelLibrary.Players.FiveVFive
                      : lower.Contains("/2v2/")? ModelLibrary.Players.TwoVTwo
                      : ModelLibrary.Players.Any;

            //observability (folder or filename)
            e.obs =(lower.Contains("partiallyobservable") || file.Contains("_PO")) ? ModelLibrary.Obs.PO
                  :(lower.Contains("fullyobservable")|| file.Contains("_FO")) ? ModelLibrary.Obs.FO
                  : ModelLibrary.Obs.Any;

            // role (folder or filename; "Team" = applies to all -> Any)
            e.role=lower.Contains("goalie")? ModelLibrary.Role.Goalie
                   : lower.Contains("defender")? ModelLibrary.Role.Defender
                   : lower.Contains("striker") ? ModelLibrary.Role.Striker
                   : ModelLibrary.Role.Any;

            //episode / training-step count
            //  legacy:  "<Role>_<FO|PO>_ep<N>"            (e.g. Team_FO_ep1)
            //  newer:   "<Role>-<StepCount>"              (e.g. Defender-3999996)
            //  newer:   "<Role>_<StepCount>"              (defensive — same shape with underscore)
            int ep= -1;
            var mEp = Regex.Match(file, @"ep(\d+)",RegexOptions.IgnoreCase);
            if(mEp.Success)
            {
                ep =int.Parse(mEp.Groups[1].Value);
            }

            else
            {
                var mStep= Regex.Match(file,@"[-_](\d{3,})\s*$");
                if(mStep.Success) ep=int.Parse(mStep.Groups[1].Value);
            }
            e.episode = ep;
            //Debug.Log($"{file} -> {e.role}/{e.obs}/{e.players} ep{ep}");

            // display label
            string plStr =e.players == ModelLibrary.Players.FiveVFive ? "5v5"
                           : e.players == ModelLibrary.Players.TwoVTwo  ? "2v2" : "";
            string obsStr  = e.obs == ModelLibrary.Obs.Any ? "" : e.obs.ToString();


            string roleStr =e.role == ModelLibrary.Role.Any ? "Team" : e.role.ToString();
            string epStr =FormatEpisode(e.episode);
            e.display = string.Join("  ·  ",
                new[] { plStr, obsStr, roleStr, epStr }.Where(s => !string.IsNullOrEmpty(s)));

            lib.entries.Add(e);
        }


        //newest episode first within each (matches ForRole's ordering expectation)
        lib.entries=lib.entries.OrderByDescending(x => x.episode).ToList();


        EditorUtility.SetDirty(lib);
        AssetDatabase.SaveAssets();
        AssetDatabase.Refresh();
        Debug.Log($"[ModelLibrary] Rebuilt with {lib.entries.Count} model(s) → {k_AssetPath}");

    }

    // Pretty episode/step suffix. Keep small values as "epN" (legacy 2v2 picks),
    //print real training-step counts in compact K/M form so the dropdown stays readable.
    static string FormatEpisode(int ep)
    {
        if(ep < 0) return "";
        if(ep < 10_000)return "ep" + ep;
        if(ep >= 1_000_000) return (ep / 1_000_000f).ToString("0.##") + "M steps";
        return(ep / 1_000f).ToString("0.#")+ "k steps";
    }
}
