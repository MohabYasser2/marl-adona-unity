using System.Collections.Generic;
using System.Reflection;
using UnityEngine;
using Unity.MLAgents.Policies;
using Unity.MLAgents.Sensors;

using Unity.InferenceEngine;
using TMPro;
using Random =UnityEngine.Random;


//runs showdown matches (FO vs PO, 5v5 or 2v2) with json logging.
//one 5v5 field and one 2v2 field live in the scene. each agent's obs mode is set at
//startup from the FO/PO setting (ConfigureAgentObsModes): obs size + child sensors +
//ray sensors, so we don't need separate PO/FO field prefabs.
//
// setup:
//  1) Soccer > Create Showdown Scene
// 2) assign models on SoccerSettings (per-role slots)
//  3) pick field size, blue/purple obs mode, match duration
// 4) press play
//
//json logs go to Application.persistentDataPath/Showdown/
[DefaultExecutionOrder(-100)] //must run before AgentSoccer.Awake to reconfigure PO agents
public class ShowdownManager : MonoBehaviour
{
    public enum FieldSize{ FiveVsFive,TwoVsTwo }

    public enum ObsMode  { FullyObservable, PartiallyObservable }
    public enum CameraView { Broadcast, TopDown, GoalCam, Corner, Stadium }

    [Header("Field Instances (drag from Hierarchy)")]
    [Tooltip("5v5 field (FO variant - contains all sensors; PO agents are configured at runtime).")]
    public GameObject fivesField;
    [Tooltip("2v2 field (FO variant - contains all sensors; PO agents are configured at runtime).")]
    public GameObject twosField;

    [Header("Match Settings")]
    public FieldSize fieldSize = FieldSize.FiveVsFive;


    [Tooltip("Blue team observation mode. FO models need FullyObservable, ray-based models need PartiallyObservable.")]
    public ObsMode blueObsMode = ObsMode.FullyObservable;

    [Tooltip("Purple team observation mode.")]
    public ObsMode purpleObsMode=ObsMode.FullyObservable;


    [Tooltip("Match duration in seconds (real time). 0 = unlimited.")]
    public float matchDurationSeconds = 300f;

    [Tooltip("Number of matches to play in sequence.")]
    public int matchCount = 1;

    [Tooltip("Time.timeScale during the match.")]
    [Range(1f, 100f)]
    public float timeScale=1f;

    [Header("Blue Team Models (optional - also reads from SoccerSettings)")]
    public ModelAsset blueTeamModel;
    public ModelAsset blueGoalieModel;
    public ModelAsset blueDefenderModel;
    public ModelAsset blueStrikerModel;

    [Header("Purple Team Models (optional - also reads from SoccerSettings)")]
    public ModelAsset purpleTeamModel;
    public ModelAsset purpleGoalieModel;
    public ModelAsset purpleDefenderModel;
    public ModelAsset purpleStrikerModel;

    [Header("UI (Optional)")]
    public TMP_Text matchTimerText;
    public TMP_Text matchInfoText;
    public TMP_Text blueScoreText;
    public TMP_Text purpleScoreText;

    [Header("Output")]
    [Tooltip("Directory for JSON log files. Leave empty for persistentDataPath/Showdown.")]
    public string outputDirectory = "";

    //internal state

    ShowdownLogger m_Logger;
    SoccerEnvController m_ActiveController;
    GameObject m_ActiveFieldObj;
    float m_MatchStartTime;
    float m_FinalElapsedTime;
    int m_CurrentMatch;
    bool m_MatchActive;

    int m_BlueGoals, m_PurpleGoals;
    readonly List<string> m_SavedLogPaths= new List<string>();

    // public read-only accessors (for broadcast ui)
    public int CurrentMatchNumber    => m_CurrentMatch;
    public int LiveBlueGoals         => m_BlueGoals;
    public int LivePurpleGoals       => m_PurpleGoals;
    public bool IsMatchActive        => m_MatchActive;
    public float MatchElapsedTime    => m_MatchActive ? Time.time - m_MatchStartTime : m_FinalElapsedTime;


    public SoccerEnvController ActiveController => m_ActiveController;
    public ShowdownLogger Logger     => m_Logger;

    // raised by the END GAME button so the HUD can show the post-match summary
    // (logging is stopped + the simulation paused; UI is responsible for the scene swap).
    public event System.Action OnMatchSummaryRequested;

    // cached reflection: BehaviorParameters.m_UseChildSensors is internal
    static readonly FieldInfo k_UseChildSensorsField=
        typeof(BehaviorParameters).GetField("m_UseChildSensors",
            BindingFlags.NonPublic | BindingFlags.Instance);

    // lifecycle

    void Awake()
    {

        // pull selections from the MainMenu (if the user launched via it)
        ApplyMatchConfig();


        // ORDER MATTERS. This runs before AgentSoccer.Awake (DefaultExecutionOrder -100).
        // 1) pick the field + deactivate the other (so only one is ever live)
        // 2) set PO observation sizes on the (still-inactive) agents
        // 3) THEN activate the chosen field, so each agent's Awake reads the
        //     correct obs size and a matching model can be applied.
        // Activating the field BEFORE configuring obs makes agents Awake with the
        // wrong obs size -> model/brain mismatch -> crash.
        SelectField();
        ConfigureAgentObsModes();
        ConfigureHumanControl();   //Play-Yourself: flip chosen agents to heuristic BEFORE activation
        ActivateField();

    }

    // ---- Play-Yourself: human control + player switching ----
    class HumanSlot
    {
        public MatchConfig.HumanDevice device;
        public int  playerIndex; //0 = P1 (yellow ring), 1 = P2 (red ring)
        public Team team;//which side this player controls
        public AgentSoccer agent;
        public bool prevSwitch;// edge-detect for gamepad switch button
        public FollowCam cam;// first-person follow camera (if enabled)
        public float lastAutoSwitchTime; //unscaled-time cooldown so FIFA auto-switch doesn't thrash
    }

    readonly List<HumanSlot> m_HumanSlots=new List<HumanSlot>();
    bool m_PlayYourselfActive;

    // Hand the selected agents to the human(s). MUST run before ActivateField(),
    // because each agent builds its policy at OnEnable from BehaviorType.
    //Each player controls an agent on THEIR chosen team (humanTeam / humanTeam2).
    void ConfigureHumanControl()
    {
        if (!MatchConfig.HasConfig || !MatchConfig.playYourself) return;


        if (m_ActiveController == null) return;

        int want=Mathf.Clamp(MatchConfig.humanCount,1,2);
        var devices = new[]{MatchConfig.p1Device,MatchConfig.p2Device };
        var teams   = new[] { MatchConfig.humanTeam, MatchConfig.humanTeam2 };

        m_HumanSlots.Clear();
        int assigned=0;
        for(int i=0;i < want;i++)
        {
            var agent=PickFreeAgent(teams[i]);// outfield agent on that team, not already taken
            if(agent == null)continue;
            var slot = new HumanSlot {device =devices[i],playerIndex=i, team=teams[i],agent=agent };
            m_HumanSlots.Add(slot);
            BindHuman(agent,slot);
            assigned++;
        }
        m_PlayYourselfActive =assigned > 0;


        Debug.Log($"[ShowdownManager] Play-Yourself: {assigned}/{want} human agent(s). " +
                  $"P1={MatchConfig.humanTeam}/{devices[0]}" +
                  (want > 1 ? $", P2={MatchConfig.humanTeam2}/{devices[1]}" : "") + ".  Switch: Tab / R-Alt / L1.");
    }

    //agents on a team, outfield first (striker → midfielder → defender → goalie last)
    List<AgentSoccer> TeamAgents(Team team)
    {
        var list=new List<AgentSoccer>();

        foreach(var item in m_ActiveController.AgentsList)
        {
            var a =item.Agent;
            if(a == null) continue;
            var bp= a.GetComponent<BehaviorParameters>();
            bool isBlue = bp != null ? bp.TeamId ==(int)Team.Blue : a.team == Team.Blue;
            if ((isBlue ? Team.Blue : Team.Purple) == team) list.Add(a);
        }
        list.Sort((x,y)=> HumanPriority(x.position).CompareTo(HumanPriority(y.position)));
        return list;
    }

    //first agent on `team` not already controlled by a human slot
    AgentSoccer PickFreeAgent(Team team)
    {
        foreach(var a in TeamAgents(team))
        {
            bool taken =false;
            foreach (var s in m_HumanSlots) if (s.agent == a) { taken = true; break; }
            if (!taken) return a;
        }
        return null;
    }


    void BindHuman(AgentSoccer a, HumanSlot slot)
    {

        var bp=a.GetComponent<BehaviorParameters>();
        if(bp != null)bp.BehaviorType= BehaviorType.HeuristicOnly;
        a.SetHumanControl(true,slot.device);
        a.SetControlHighlight(true,slot.playerIndex);
    }

    void ReleaseToAI(AgentSoccer a)
    {
        var bp=a.GetComponent<BehaviorParameters>();
        if(bp != null)bp.BehaviorType= BehaviorType.Default;// model already assigned → inference
        a.SetHumanControl(false,MatchConfig.HumanDevice.KeyboardWASD);
        a.SetControlHighlight(false,0);
    }

    void PollHumanSwitch()
    {
        if (!m_PlayYourselfActive)return;
        foreach(var slot in m_HumanSlots)
            if (SwitchPressed(slot)) DoSwitch(slot);
    }

    bool SwitchPressed(HumanSlot slot)
    {
        switch(slot.device)
        {
            case MatchConfig.HumanDevice.KeyboardWASD:   return Input.GetKeyDown(KeyCode.Tab);
            case MatchConfig.HumanDevice.KeyboardArrows: return Input.GetKeyDown(KeyCode.RightAlt);
            default:
                int pad=(int)slot.device -(int)MatchConfig.HumanDevice.Gamepad1;

                bool now = AgentSoccer.GamepadSwitch(pad);
                bool edge = now && !slot.prevSwitch;
                slot.prevSwitch = now;
                return edge;
        }
    }



    // FIFA-style manual switch (L1 / LB / Tab): pick the free teammate CLOSEST to
    // the ball. If the ball is loose, that's "next defender"; if a teammate has it,
    // it'll be them. Falls back to next-in-list if the ball reference is missing.
    void DoSwitch(HumanSlot slot)
    {
        var pool=TeamAgents(slot.team);
        if(pool.Count <= 1) return;

        // candidates: free teammates other than my current agent
        var cands=new List<AgentSoccer>(pool.Count);
        foreach (var a in pool)
        {
            if(a == null || a == slot.agent)continue;
            bool taken =false;
            foreach(var s in m_HumanSlots) if(s != slot && s.agent == a){taken=true;break;}
            if (!taken)cands.Add(a);
        }
        if (cands.Count == 0)return;

        AgentSoccer pick=null;
        Rigidbody br= m_ActiveController != null ? m_ActiveController.ballRb : null;
        if (br != null)
        {
            Vector3 bp=br.position;
            float best=float.PositiveInfinity;
            foreach (var a in cands)
            {
                float d= Vector3.SqrMagnitude(a.transform.position - bp);
                if(d < best) { best =d; pick= a;}
            }
        }
        if(pick == null)pick=cands[0]; // fallback to first free teammate

        ReleaseToAI(slot.agent);
        slot.agent=pick;
        BindHuman(pick,slot);
        slot.lastAutoSwitchTime= Time.unscaledTime;//manual switch counts as recent

        if(slot.cam != null)slot.cam.target=pick.transform;
        Debug.Log($"[ShowdownManager] P{slot.playerIndex + 1} switched to {pick.name} (closest to ball).");
    }

    // FIFA-style auto-switch on possession gain:
    //  1. Detect the ball-holder on each side that has a human.
    // 2. If the holder is not already the human's controlled agent, switch to them.
    //  3. In 2-player co-op (both humans on the same team), give the new holder to
    //      whichever human's currently-controlled agent is closer to them — matches
    //     FIFA's "owner-claim" rule so both humans don't fight over the same player.
    //Skipped when the human still has the ball; cooldown prevents thrash.
    void AutoSwitchOnPossession()
    {
        if(!m_PlayYourselfActive || m_ActiveController == null)return;


        // group human slots by team (1p: one team; 2p coop: same team x2; 2p versus: two teams x1)
        var byTeam =new Dictionary<Team, List<HumanSlot>>();
        foreach (var s in m_HumanSlots)
        {


            if(!byTeam.TryGetValue(s.team, out var list)) byTeam[s.team] =list =new List<HumanSlot>();
            list.Add(s);
        }

        foreach (var kv in byTeam)
        {


            // find this team's ball-holder (at most one — Hold is exclusive)
            AgentSoccer holder=null;
            foreach(var a in TeamAgents(kv.Key))
                if(a != null && a.IsHoldingBall) {holder =a; break; }
            if(holder == null) continue;

            // skip if one of our humans already owns the holder
            bool alreadyOurs=false;
            foreach(var s in kv.Value)if(s.agent == holder) { alreadyOurs= true; break; }
            if (alreadyOurs) continue;

            // FIFA owner-claim: pick the human whose CURRENT agent is closest to the holder.
            // Single human → that's the only candidate. P1 wins ties.
            HumanSlot best = null; float bestSqr= float.PositiveInfinity;
            foreach(var s in kv.Value)
            {
                if (s.agent == null) continue;
                //small per-slot cooldown so we don't auto-switch twice on the same hand-off
                if(Time.unscaledTime - s.lastAutoSwitchTime < 0.25f)continue;


                float d=Vector3.SqrMagnitude(s.agent.transform.position - holder.transform.position);

                if (d < bestSqr) {bestSqr= d;best = s;}
            }
            if (best == null) continue;

            //safety: don't poach an agent another human already controls
            bool taken=false;
            foreach (var s in m_HumanSlots)if(s != best && s.agent == holder){taken =true;break; }
            if (taken)continue;

            ReleaseToAI(best.agent);
            best.agent=holder;
            BindHuman(holder, best);
            best.lastAutoSwitchTime= Time.unscaledTime;
            if (best.cam != null) best.cam.target=holder.transform;
            Debug.Log($"[ShowdownManager] P{best.playerIndex + 1} auto-switched to {holder.name} (possession gained).");
        }
    }

    static int HumanPriority(AgentSoccer.Position p) => p switch
    {
        AgentSoccer.Position.Striker    => 0,
        AgentSoccer.Position.Midfielder => 1,
        AgentSoccer.Position.Defender   => 2,
        AgentSoccer.Position.Goalie     => 3,
        _                               => 4
    };

    // ---- first-person follow cameras (Play-Yourself), live-toggleable ----
    readonly List<GameObject> m_FpCams= new List<GameObject>();
    readonly List<Camera>     m_DisabledCams = new List<Camera>();
    bool m_FirstPerson;
    bool m_PendingFirstPerson;

    public bool FirstPersonActive    => m_FirstPerson;
    public bool FirstPersonAvailable => MatchConfig.playYourself && m_HumanSlots.Count > 0;

    public void ToggleFirstPerson()=> SetFirstPerson(!m_FirstPerson);

    // Builds one follow camera per human (split-screen top/bottom for two), each
    // chasing that player's controlled agent. Off restores the broadcast camera.
    public void SetFirstPerson(bool on)
    {
        if(on == m_FirstPerson) return;
        if(on && !FirstPersonAvailable)
        {
            Debug.LogWarning($"[ShowdownManager] First-person requested but unavailable: " +
                             $"playYourself={MatchConfig.playYourself}, humanSlots={m_HumanSlots.Count}.");
            return;
        }

        if (on)
        {
            //turn off every on-screen camera (broadcast, AgentCamera, …) and remember
            //them so we can restore on toggle-off. AudioListeners stay (component only).
            m_DisabledCams.Clear();
            foreach(var c in Object.FindObjectsByType<Camera>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
                if (c != null && c.enabled && c.targetTexture == null) { c.enabled= false;m_DisabledCams.Add(c);}

            int n=m_HumanSlots.Count;
            for(int i = 0; i < n;i++)
            {
                var slot = m_HumanSlots[i];
                var go = new GameObject($"PlayerCam{i + 1}");
                var cam =go.AddComponent<Camera>();
                cam.fieldOfView = 62f;

                cam.depth=100 + i;
                cam.allowMSAA = true;   //crisp edges on fast movement (uses project MSAA)
                cam.rect = (n >= 2)
                    ?(i == 0 ? new Rect(0f,0.5f,1f, 0.5f): new Rect(0f, 0f, 1f, 0.5f))
                    : new Rect(0f,0f,1f,1f);
                var fc=go.AddComponent<FollowCam>();
                fc.forward= (slot.team == Team.Blue) ? Vector3.right : Vector3.left;//face their goal
                fc.target  = slot.agent != null ? slot.agent.transform : null;
                slot.cam =fc;
                m_FpCams.Add(go);
            }

            //KEY jitter fix: interpolate the AGENTS (they move by physics) so the camera
            //(LateUpdate) reads smooth positions. NOT the ball — when held it's teleported
            // in front of the dribbler each FixedUpdate, and interpolating a teleport jitters.
            if(m_ActiveController != null)
            {
                foreach(var item in m_ActiveController.AgentsList)
                {
                    var rb= item.Agent != null ? item.Agent.GetComponent<Rigidbody>(): null;
                    if(rb != null) rb.interpolation=RigidbodyInterpolation.Interpolate;
                }
            }

            // distance haze softens the far-stand shimmer while moving (first-person only)
            if(m_ActiveFieldObj != null)
            {
                var fb=FieldRenderBounds(m_ActiveFieldObj);
                float rad=Mathf.Max(fb.size.x,fb.size.z)* 0.5f;
                RenderSettings.fog= true;
                RenderSettings.fogMode=FogMode.Linear;
                RenderSettings.fogColor= new Color(0.62f,0.78f, 0.96f);
                RenderSettings.fogStartDistance = rad * 0.7f;
                RenderSettings.fogEndDistance   = rad * 2.0f;
            }

            m_FirstPerson=true;
            Debug.Log($"[ShowdownManager] First-person ON ({n} follow cam(s){(n >= 2 ? ", split-screen" : "")}); disabled {m_DisabledCams.Count} screen camera(s).");
        }

        else
        {
            foreach (var go in m_FpCams) if(go != null)Destroy(go);
            m_FpCams.Clear();
            foreach (var slot in m_HumanSlots) slot.cam =null;
            foreach(var c in m_DisabledCams)if (c != null) c.enabled=true;
            m_DisabledCams.Clear();
            RenderSettings.fog = false;// haze was first-person only
            m_FirstPerson =false;
            ConfigureCamera(m_CamView);// restore the broadcast view
            Debug.Log("[ShowdownManager] First-person OFF.");
        }
    }

    void ApplyMatchConfig()
    {
        if (!MatchConfig.HasConfig)return;

        fieldSize = MatchConfig.fieldSize;
        blueObsMode =MatchConfig.blueObs;
        purpleObsMode=MatchConfig.purpleObs;

        if (MatchConfig.blueTeam      != null)blueTeamModel=MatchConfig.blueTeam;


        if (MatchConfig.purpleTeam    != null)purpleTeamModel = MatchConfig.purpleTeam;

        if (MatchConfig.blueGoalie    != null) blueGoalieModel =MatchConfig.blueGoalie;
        if (MatchConfig.blueDefender  != null) blueDefenderModel  = MatchConfig.blueDefender;
        if (MatchConfig.blueStriker   != null) blueStrikerModel=MatchConfig.blueStriker;


        if(MatchConfig.purpleGoalie  != null)purpleGoalieModel=MatchConfig.purpleGoalie;
        if(MatchConfig.purpleDefender!= null)purpleDefenderModel= MatchConfig.purpleDefender;
        if (MatchConfig.purpleStriker != null) purpleStrikerModel = MatchConfig.purpleStriker;

        // Apply unconditionally so the menu can pass 0 to mean "no cap" (infinite match).
        //Negative is reserved as "leave the scene's serialized default alone".
        if(MatchConfig.matchDuration >= 0f) matchDurationSeconds =MatchConfig.matchDuration;
        if(MatchConfig.matchCount    >= 1) matchCount=MatchConfig.matchCount;
        timeScale =Mathf.Clamp(MatchConfig.timeScale,0.1f,100f);

        //Push the chosen models into SoccerSettings so the controller's own
        // ApplyTeamModels() assigns them at the correct time (after ballRb init,
        //before the first decision). This is the crash-free path — we do NOT
        // call Agent.SetModel ourselves (that fires an observation pass too early).
        var settings =FindFirstObjectByType<SoccerSettings>();
        if (settings != null)
        {
            if(fieldSize == FieldSize.TwoVsTwo)
            {
                //one model for the whole team; clear per-role so team-wide wins
                settings.blueGoalieModel =settings.blueDefenderModel =settings.blueStrikerModel =null;
                settings.purpleGoalieModel=settings.purpleDefenderModel=settings.purpleStrikerModel=null;

                settings.blueTeamModel= MatchConfig.blueTeam;
                settings.purpleTeamModel=MatchConfig.purpleTeam;
            }
            else
            {
                settings.blueGoalieModel = MatchConfig.blueGoalie;
                settings.blueDefenderModel  = MatchConfig.blueDefender;
                settings.blueStrikerModel= MatchConfig.blueStriker;

                settings.purpleGoalieModel =MatchConfig.purpleGoalie;


                settings.purpleDefenderModel=MatchConfig.purpleDefender;
                settings.purpleStrikerModel = MatchConfig.purpleStriker;
            }
        }

        Debug.Log($"[ShowdownManager] Applied MainMenu config: {fieldSize}, Blue={blueObsMode}, Purple={purpleObsMode}");
    }

    void Start()
    {
        // set FIRST so nothing later (a throw, etc.) can skip it; activated next Update.
        m_PendingFirstPerson=MatchConfig.HasConfig && MatchConfig.playYourself && MatchConfig.firstPerson;

        m_Logger= GetComponent<ShowdownLogger>();
        if (m_Logger == null)
            m_Logger =gameObject.AddComponent<ShowdownLogger>();

        // Models are applied by SoccerEnvController.ApplyTeamModels() from the
        // SoccerSettings values we set in ApplyMatchConfig() — no SetModel here.

        // controller settings that don't affect agent init
        if (m_ActiveController != null)
        {

            m_ActiveController.MaxEnvironmentSteps= 999999;
            m_ActiveController.pointsToWin = 99999;
            m_ActiveController.OnGoalScored += OnGoalScoredLive;
        }

        var settings =FindFirstObjectByType<SoccerSettings>();
        if(settings != null)
            settings.randomizePlayersTeamForTraining= false;

        ConfigureCamera(MatchConfig.HasConfig ? MatchConfig.cameraView : CameraView.Broadcast);


        StartNextMatch();
        // (m_PendingFirstPerson was set at the top of Start; activated on the first Update)
    }

    //Called by the END GAME HUD button. Stops the current match (which freezes the
    // logger and writes its JSON), prevents the watch-mode loop from kicking off
    //another match, pauses the simulation, and asks the HUD to show the summary
    // overlay. The actual scene swap is owned by the HUD's "Return to Main Menu".
    public void RequestMatchSummary()
    {
        // don't loop another match after this one
        matchCount=m_CurrentMatch;
        //cancel any queued auto-restart from EndMatch's Invoke chain
        CancelInvoke(nameof(StartNextMatch));
        if (m_MatchActive)EndMatch();
        Time.timeScale = 0f; //freeze the action behind the summary

        OnMatchSummaryRequested?.Invoke();
        Debug.Log("[ShowdownManager] END GAME — match summary requested.");
    }

    //---- camera presets ----
    static readonly CameraView[] k_CamCycle =
        {CameraView.Broadcast, CameraView.TopDown,CameraView.GoalCam,CameraView.Corner, CameraView.Stadium};
    CameraView m_CamView =CameraView.Broadcast;
    bool m_LegacyInputOk = true;

    public CameraView CameraViewState => m_CamView;

    // advance to the next camera view, apply it, and return its label (for UI).
    public string CycleCamera()
    {
        if (m_FirstPerson) {SetFirstPerson(false);return CamLabel(m_CamView);}
        int i=System.Array.IndexOf(k_CamCycle, m_CamView);
        var next= k_CamCycle[(i + 1 + k_CamCycle.Length)% k_CamCycle.Length];
        ConfigureCamera(next);
        return CamLabel(next);
    }

    public static string CamLabel(CameraView v)
    {
        switch(v)
        {
            case CameraView.TopDown: return "Top-Down";
            case CameraView.GoalCam: return "Goal Cam";
            default: return v.ToString();

        }
    }

    //---- speed presets (HUD's speed button cycles through these) ----
    static readonly float[]k_SpeedCycle={ 0.5f,1f,2f, 4f, 8f };

    // Advance to the next time-scale preset and apply it. Returns the new value
    // so the HUD can update its label. Match-summary pause (timeScale = 0) is
    //unaffected — the overlay covers the speed button so it can't be hit then.
    public float CycleSpeed()
    {
        int cur =1;//default to 1x if the current value doesn't match a preset
        for(int i= 0;i < k_SpeedCycle.Length; i++)
            if(Mathf.Approximately(timeScale,k_SpeedCycle[i])){cur=i;break;}



        timeScale=k_SpeedCycle[(cur + 1)% k_SpeedCycle.Length];
        if (m_MatchActive) Time.timeScale=timeScale;
        Debug.Log($"[ShowdownManager] Speed → {timeScale:0.#}x");
        return timeScale;
    }

    void Update_Camera()
    {

        //press C to cycle camera views live. Guarded because the project may use
        // the new Input System, where legacy Input.* throws — if so we disable it.
        if(!m_LegacyInputOk)return;
        try
        {
            if (Input.GetKeyDown(KeyCode.C))CycleCamera();
            else if (Input.GetKeyDown(KeyCode.V)) ToggleFirstPerson();
        }

        catch { m_LegacyInputOk = false; }
    }

    // Positions Camera.main for the chosen view, sized to the active field.
    public void ConfigureCamera(CameraView view)
    {
        m_CamView = view;
        if (m_FirstPerson)return; // follow cams own the screen in first-person
        var cam = ResolveGameCamera();
        if (cam == null || m_ActiveFieldObj == null) return;

        Bounds b = FieldRenderBounds(m_ActiveFieldObj);
        Vector3 c =b.center;
        float hx= Mathf.Max(2f, b.size.x * 0.5f); // half length (goal axis, X)
        float hz = Mathf.Max(2f, b.size.z * 0.5f);   //half width (lateral, Z)
        float r  = Mathf.Max(hx, hz);

        Vector3 pos;Vector3 look =c; float fov =45f;
        switch(view)
        {
            case CameraView.TopDown:
                pos=c + new Vector3(0f,r * 2.4f, -0.01f); fov =46f; break;
            case CameraView.GoalCam:                          //behind the blue goal, down the pitch
                pos= c + new Vector3(-(hx * 1.55f), hx * 0.5f, 0f); look =c + Vector3.up * hx * 0.12f; fov =52f;break;
            case CameraView.Corner:                            //elevated 3/4 from a corner
                pos = c + new Vector3(-(hx * 1.3f), hx * 0.95f, -(hz * 1.6f)); fov = 48f; break;

            case CameraView.Stadium:                           //pulled-back cinematic wide
                pos = c + new Vector3(-(hx * 1.9f), hx * 1.7f, -(hz * 2.15f)); fov = 56f; break;
            default:                                            //Broadcast: high on the touchline
                pos = c + new Vector3(0f, hx * 0.8f, -(hz + hx * 0.95f)); look = c + Vector3.up * hx * 0.1f; fov = 42f; break;
        }

        cam.orthographic=false;
        cam.fieldOfView=fov;

        cam.transform.position = pos;
        cam.transform.rotation = Quaternion.LookRotation((look - pos).normalized,Vector3.up);
        Debug.Log($"[ShowdownManager] Camera view: {view}");
    }

    //The camera that actually renders the game to the screen: prefer Camera.main,
    // else the highest-depth enabled camera that draws to the display (not a RT).
    static Camera ResolveGameCamera()
    {

        var cam =Camera.main;
        if (cam != null) return cam;
        Camera best =null;
        foreach(var c in Camera.allCameras)
        {
            if(c == null || !c.enabled || c.targetTexture != null)continue;
            if(best == null || c.depth > best.depth)best= c;
        }

        return best;
    }

    //combined renderer bounds of the field structure (excludes agents/ball/players)
    static Bounds FieldRenderBounds(GameObject field)
    {
        string[]skip = {"agent","cube","ball","player","headband","eye","mouth","anchor","marker","light","camera","canvas","text"};
        bool has= false;Bounds wb= new Bounds();


        foreach (var mr in field.GetComponentsInChildren<MeshRenderer>(true))
        {
            string n =mr.gameObject.name.ToLowerInvariant();
            bool sk=false;foreach(var s in skip) if(n.Contains(s)) { sk = true;break; }

            if (sk) continue;
            if(!has){wb= mr.bounds; has = true;}else wb.Encapsulate(mr.bounds);
        }
        if(!has)wb=new Bounds(field.transform.position,new Vector3(20, 1,12));
        return wb;
    }

    //field selection

    void SelectField()
    {
        // both fields are FO variants. PO agents get reconfigured at runtime.
        m_ActiveFieldObj=fieldSize == FieldSize.FiveVsFive ? fivesField : twosField;
        var other=fieldSize == FieldSize.FiveVsFive ? twosField  : fivesField;

        //deactivate the OTHER field now (only one field may ever be live).
        //Do NOT toggle the chosen field here — toggling would Awake its agents
        //before ConfigureAgentObsModes runs.
        if(other != null)other.SetActive(false);

        if(m_ActiveFieldObj != null)
        {
            //works whether the field is active or inactive
            m_ActiveController =m_ActiveFieldObj.GetComponent<SoccerEnvController>();
            if(m_ActiveController == null)
                m_ActiveController =m_ActiveFieldObj.GetComponentInChildren<SoccerEnvController>(true);
        }
        if (m_ActiveController == null)
            Debug.LogError("[ShowdownManager] No SoccerEnvController found on the active field!");
    }

    void ActivateField()
    {
        if (m_ActiveFieldObj != null && !m_ActiveFieldObj.activeSelf)
            m_ActiveFieldObj.SetActive(true);

        Debug.Log($"[ShowdownManager] Active field: {(m_ActiveFieldObj ? m_ActiveFieldObj.name : "NULL")} " +
                  $"({fieldSize}); fives={(fivesField && fivesField.activeSelf)}, twos={(twosField && twosField.activeSelf)}");

    }

    // per-team obs mode configuration

    void ConfigureAgentObsModes()
    {
        if (m_ActiveController == null)return;

        // full-obs vector size for this field, same shape as AgentSoccer.CollectFullObservations:
        //  26 + (2*teamSize - 1) * 8  ->  2v2 = 50, 5v5 = 98
        int teamSize = fieldSize == FieldSize.FiveVsFive ? 5 : 2;
        int foObsSize= 26 + (2 * teamSize - 1) * 8;

        foreach (var item in m_ActiveController.AgentsList)
        {
            var agent=item.Agent;
            if(agent == null) continue;

            var bp=agent.GetComponent<BehaviorParameters>();
            if(bp == null) continue;

            bool isBlue = bp.TeamId == (int)Team.Blue;
            bool agentIsPO = (isBlue && blueObsMode == ObsMode.PartiallyObservable) ||
                             (!isBlue && purpleObsMode == ObsMode.PartiallyObservable);

            // drive obs size, child-sensor collection and the ray components straight off the
            // PO/FO setting so an agent never rides on whatever mode its prefab shipped in.
            // 2v2 ships FO-default, 5v5 ships PO-default; without the explicit FO branch the
            // 5v5 FO side kept the prefab's obs=20 and never lined up with its FO model.
            // PO -> compact vector (20) + rays on,  FO -> full vector + rays off
            bp.BrainParameters.VectorObservationSize = agentIsPO ? 20 : foObsSize;
            if (k_UseChildSensorsField != null)
                k_UseChildSensorsField.SetValue(bp, agentIsPO);
            foreach (var ray in agent.GetComponentsInChildren<RayPerceptionSensorComponent3D>(true))
                ray.enabled = agentIsPO;

            // Debug.Log($"{agent.name} {(agentIsPO ? "PO 20" : "FO "+foObsSize)}");
            Debug.Log($"[ShowdownManager] {agent.name} -> " +
                      (agentIsPO ? "PO (obs=20, rays on)" : $"FO (obs={foObsSize}, rays off)"));
        }
    }

    // (model assignment is handled by SoccerEnvController.ApplyTeamModels using the
    //  SoccerSettings values written in ApplyMatchConfig — see Start/ApplyMatchConfig.)

    // match flow

    void StartNextMatch()
    {
        if (m_ActiveController == null) return;

        m_CurrentMatch++;
        m_BlueGoals =0;
        m_PurpleGoals=0;
        m_MatchStartTime= Time.time;
        m_FinalElapsedTime   = 0f;
        m_MatchActive= true;

        Time.timeScale = timeScale;

        string format= $"{fieldSize} Blue={blueObsMode} Purple={purpleObsMode}";

        string blueInfo = BuildModelInfo("Blue", blueObsMode,blueTeamModel,
                                           blueGoalieModel, blueDefenderModel, blueStrikerModel);
        string purpleInfo= BuildModelInfo("Purple", purpleObsMode, purpleTeamModel,
                                           purpleGoalieModel, purpleDefenderModel, purpleStrikerModel);

        m_Logger.StartRecording(m_ActiveController, format,blueInfo, purpleInfo);
        // Debug.Log($"kickoff match {m_CurrentMatch}: {format}");
        m_ActiveController.ResetScene(Random.value < 0.5f ? Team.Blue : Team.Purple);

        UpdateUI();
        Debug.Log($"[ShowdownManager] Match {m_CurrentMatch}/{matchCount} started " +
                  $"({fieldSize}, Blue={blueObsMode}, Purple={purpleObsMode}) " +
                  $"- Duration: {matchDurationSeconds}s at {timeScale}x");
    }

    void EndMatch()
    {
        if (!m_MatchActive)return;
        m_FinalElapsedTime=Time.time - m_MatchStartTime;

        m_MatchActive=false;

        m_Logger.StopRecording();

        string dir =string.IsNullOrEmpty(outputDirectory)? null : outputDirectory;
        string path= m_Logger.SaveToFile(dir);
        m_SavedLogPaths.Add(path);


        Debug.Log($"[ShowdownManager] Match {m_CurrentMatch}/{matchCount} ended " +
                  $"- Blue {m_BlueGoals} : {m_PurpleGoals} Purple");

        if (m_CurrentMatch < matchCount)
        {
            Invoke(nameof(StartNextMatch),2f);
        }
        else
        {
            Time.timeScale = 1f;
            Debug.Log($"[ShowdownManager] All {matchCount} match(es) complete. Logs saved to:");
            foreach (var p in m_SavedLogPaths)
                Debug.Log($"  {p}");

            if (matchInfoText != null)
                matchInfoText.text = $"Showdown complete! {matchCount} match(es) logged.";
        }
    }

    //update

    void Update()
    {
        //run first so nothing earlier in Update can block it; log any failure loudly
        if (m_PendingFirstPerson)
        {
            m_PendingFirstPerson= false;
            Debug.Log($"[ShowdownManager] Activating first-person (available={FirstPersonAvailable}, slots={m_HumanSlots.Count})…");
            try {SetFirstPerson(true);}
            catch(System.Exception e){Debug.LogError("[ShowdownManager] SetFirstPerson threw: " + e); }
        }

        Update_Camera(); // 'C' cycles camera views (works any time)

        //if (Input.GetKeyDown(KeyCode.P)) Debug.Log($"slots={m_HumanSlots.Count} fp={m_FirstPerson}");
        PollHumanSwitch();// Play-Yourself: manual switch (works any time)
        AutoSwitchOnPossession();//Play-Yourself: FIFA auto-switch on possession (works any time)
        if (!m_MatchActive) return;

        float elapsed=Time.time - m_MatchStartTime;
        float remaining = matchDurationSeconds > 0 ? matchDurationSeconds - elapsed : 0f;

        if(matchDurationSeconds > 0 && elapsed >= matchDurationSeconds)
        {
            EndMatch();
            return;
        }

        if(matchTimerText != null)
        {
            float display = matchDurationSeconds > 0 ? remaining : elapsed;
            int mins=Mathf.FloorToInt(display / 60f);
            int secs =Mathf.FloorToInt(display % 60f);
            matchTimerText.text=$"{mins:00}:{secs:00}";
        }
    }

    // live goal tracking

    void OnGoalScoredLive(Team team, AgentSoccer scorer, AgentSoccer assister)
    {
        if(team == Team.Blue)m_BlueGoals++;
        else m_PurpleGoals++;
        UpdateUI();
    }

    void UpdateUI()
    {
        if (blueScoreText   != null) blueScoreText.text =$"Blue: {m_BlueGoals}";
        if (purpleScoreText != null)purpleScoreText.text = $"Purple: {m_PurpleGoals}";

        if(matchInfoText != null)
        {
            string blueTag   = blueObsMode   == ObsMode.FullyObservable ? "FO" : "PO";
            string purpleTag=purpleObsMode == ObsMode.FullyObservable ? "FO" : "PO";

            matchInfoText.text = $"Match {m_CurrentMatch}/{matchCount} " +
                                 $"({fieldSize}) Blue({blueTag}) vs Purple({purpleTag}) - {timeScale}x";
        }
    }

    // helpers

    string BuildModelInfo(string teamName, ObsMode mode,ModelAsset teamModel,
                          ModelAsset goalieModel, ModelAsset defenderModel, ModelAsset strikerModel)
    {
        var parts = new List<string>();

        parts.Add(mode == ObsMode.FullyObservable ? "FO" : "PO");
        if(teamModel     != null) parts.Add($"team:{teamModel.name}");
        if (goalieModel   != null)parts.Add($"goalie:{goalieModel.name}");
        if(defenderModel != null)parts.Add($"defender:{defenderModel.name}");
        if(strikerModel  != null)parts.Add($"striker:{strikerModel.name}");
        return string.Join(", ", parts);
    }

    void OnDestroy()
    {
        if (m_ActiveController != null)
            m_ActiveController.OnGoalScored -= OnGoalScoredLive;

        if (m_MatchActive)
            EndMatch();
    }
}
