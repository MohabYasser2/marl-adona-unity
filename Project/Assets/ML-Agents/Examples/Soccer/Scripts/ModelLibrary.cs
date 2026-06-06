using System.Collections.Generic;
using System.Linq;
using Unity.InferenceEngine;
using UnityEngine;


// A scanned catalogue of trained models, grouped by role + episode, so the
// MainMenu can offer "Latest" or a specific episode per role for each team.
//
//Populate it with:  Tools ▸ Soccer ▸ Rebuild Model Library
// It lives in Resources so it loads in both the editor and a built player.
//
//Naming convention (see Models/README in the Models folder):
//  <Role>_<Obs>_ep<Episode>.onnx     e.g.  Striker_FO_ep1500000.onnx
//   Role  = Goalie | Defender | Striker  (Team = applies to all roles)
//   Obs   = FO | PO            (optional; omitted = Any)
// ep<N> = training step / episode number (optional; omitted = unversioned)
public class ModelLibrary : ScriptableObject
{
    public enum Role {Any,Goalie,Defender,Striker }
    public enum Obs{Any,FO,PO}

    public enum Players{Any,TwoVTwo,FiveVFive}

    [System.Serializable]
    public class Entry
    {

        public Role    role=Role.Any;
        public Obs     obs=Obs.Any;
        public Players players =Players.Any;
        public int     episode=-1;// -1 = unversioned
        public ModelAsset model;

        public string display;// label shown in the dropdown
    }


    public List<Entry> entries=new List<Entry>();

    public static ModelLibrary Load()=> Resources.Load<ModelLibrary>("ModelLibrary");

    // Models valid for a (role, obs, players) slot. Exact match OR "Any" on each
    // dimension. Sorted newest-episode first.
    public List<Entry> ForRole(Role role,Obs obs= Obs.Any,Players players=Players.Any)
    {
        // Debug.Log($"ForRole {role}/{obs}/{players}");
        return entries
            .Where(e => e.model != null) //skip empty slots
            .Where(e => e.role == role || e.role == Role.Any)
            .Where(e => obs == Obs.Any || e.obs == Obs.Any || e.obs == obs)
            .Where(e => players == Players.Any || e.players == Players.Any || e.players == players)
            .OrderByDescending(e => e.episode)
            .ToList();
    }

    public Entry Latest(Role role,Obs obs = Obs.Any,Players players =Players.Any)
    {
        var list=ForRole(role,obs,players);
        return list.Count > 0 ? list[0]: null;
    }
}
