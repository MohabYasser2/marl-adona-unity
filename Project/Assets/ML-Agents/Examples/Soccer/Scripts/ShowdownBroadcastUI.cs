using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UIElements;
using UnityEngine.EventSystems;

using UnityEngine.SceneManagement;

//Broadcast-style in-match HUD, rebuilt on UI Toolkit (USS).
// Drives a UIDocument (HUD.uxml + HUD.uss) wired into the Showdown scene by
// Tools ▸ Soccer ▸ Build HUD (UI Toolkit).
// Data side is unchanged — this only reads ShowdownManager / SoccerEnvController
// and the per-agent events, exactly like before.
[RequireComponent(typeof(ShowdownManager))]
[DefaultExecutionOrder(50)]
public class ShowdownBroadcastUI : MonoBehaviour
{
    // brand hex for inline rich text (matches the design tokens)
    const string kBlueHex="#2D6CF6";

    const string kPurpleHex = "#7A3FE0";
    const string kGrayHex ="#8A98AE";

    const string kGreenHex ="#1F9D55";
    const string kRedHex    = "#F2362E";

    const int   kMaxEvents=10;
    const float kGoalDuration=4.5f;

    // references
    ShowdownManager     m_Manager;

    SoccerEnvController m_Controller;
    UIDocument          m_Doc;

    bool m_Initialized;

    //UITK elements
    Label m_BlueName, m_BlueScore, m_PurpleName,m_PurpleScore,m_Timer,m_MatchInfo;
    VisualElement m_PossBlueFill,m_PossPurpleFill;
    Label m_PossBluePct,m_PossPurplePct;
    Label m_EventFeed;
    VisualElement m_Minimap, m_BallDot;
    readonly List<VisualElement> m_AgentDots = new List<VisualElement>();
    float m_MapHalfX= 1f,m_MapHalfZ = 1f;// minimap extents, auto-fit to the real play area
    VisualElement m_StatsOverlay; Label m_StatsContent;
    VisualElement m_GoalBanner; Label m_GoalMain,m_GoalSub;
    Label m_SpeedLabel,m_CamLabel,m_FpLabel;
    Button m_SpeedBtn;

    //match-details (END GAME) overlay
    VisualElement m_DetailsOverlay;
    Label   m_DetailsMeta,m_DBlueScore,m_DPurpleScore;
    Label   m_DPossBlueLbl, m_DPossPurpleLbl;
    VisualElement m_DPossBlueFill, m_DPossPurpleFill;
    VisualElement m_DH2hList,m_DBlueAgents,m_DPurpleAgents,m_DTimeline,
                  m_DBallHeat,m_DAgentHeats,m_DMatchInfo;
    Label   m_DTimelineCount;
    // tabs
    Button m_TabOverviewBtn, m_TabAgentsBtn,m_TabTimelineBtn, m_TabHeatmapsBtn;
    VisualElement m_TabOverview, m_TabAgents, m_TabTimeline, m_TabHeatmaps;
    readonly List<Texture2D> m_HeatTextures=new List<Texture2D>();//owned, destroyed on teardown

    //live stats
    int   m_BluePossFrames,m_PurplePossFrames;
    float m_PossSmooth=0.5f;

    int   m_BlueShots,m_PurpleShots;
    int   m_BluePasses,m_PurplePasses;
    int   m_BluePassesCompleted,m_PurplePassesCompleted;
    int   m_BlueIntercepts, m_PurpleIntercepts;
    int   m_BlueSaves, m_PurpleSaves;
    int   m_LastMatchNum;
    float m_GoalTimer;



    readonly List<string> m_EventLog=new List<string>();

    //lifecycle

    void Awake()
    {
        // self-heal a PanelSettings (mirrors MainMenuController) so the HUD renders
        m_Doc=GetComponent<UIDocument>();
        if (m_Doc != null && m_Doc.panelSettings == null)
        {
            var ps= Resources.Load<PanelSettings>("MainMenuPanelSettings");

            if (ps != null) m_Doc.panelSettings=ps;

        }
    }

    void Start()
    {
        m_Manager=GetComponent<ShowdownManager>();

    }

    void LateUpdate()
    {
        if (!m_Initialized)
        {
            m_Controller = m_Manager.ActiveController;
            if(m_Controller == null) return;

            if(m_Doc == null)m_Doc= GetComponent<UIDocument>();
            var root=m_Doc != null ? m_Doc.rootVisualElement : null;
            if(root == null)
            {
                Debug.LogError("[HUD] No UIDocument found in the Showdown scene. " +
                               "Run  Tools ▸ Soccer ▸ Build HUD (UI Toolkit)  to wire it.");
                enabled = false;
                return;
            }

            EnsureEventSystem();
            BindUI(root);


            BuildMinimapDots();
            SubscribeEvents();
            m_Initialized = true;
        }

        // new match → reset per-match stats
        if(m_Manager.CurrentMatchNumber != m_LastMatchNum)
        {
            m_LastMatchNum= m_Manager.CurrentMatchNumber;
            ResetMatchStats();
        }

        UpdateScoreboard();
        UpdateTimer();
        UpdatePossession();
        UpdateMinimap();
        UpdateGoalBanner();
        UpdateStatsPanel();
        UpdateTimeScale();

        UpdateFpLabel();

        if (Input.GetKeyDown(KeyCode.F1)&& m_StatsOverlay != null)
            Show(m_StatsOverlay, m_StatsOverlay.resolvedStyle.display == DisplayStyle.None);
    }

    void FixedUpdate()
    {

        if(m_Controller == null)return;
        var holder = m_Controller.ballHolder;
        if(holder != null)
        {
            if(holder.team == Team.Blue) m_BluePossFrames++;
            else m_PurplePossFrames++;
        }
    }

    void OnDestroy()
    {
        UnsubscribeEvents();
        if(m_Manager != null)m_Manager.OnMatchSummaryRequested -= ShowMatchDetails;
        foreach(var t in m_HeatTextures)if(t != null)Destroy(t);
        m_HeatTextures.Clear();
    }

    // ---- UITK wiring ----

    // A gamepad's Submit/Cancel would otherwise "press" the on-screen buttons.
    void EnsureEventSystem()
    {
        var existing = FindFirstObjectByType<EventSystem>();
        if (existing != null) {existing.sendNavigationEvents=false;existing.SetSelectedGameObject(null);return; }
        var es =new GameObject("EventSystem",typeof(EventSystem));
        es.GetComponent<EventSystem>().sendNavigationEvents =false;

        var ism= System.Type.GetType("UnityEngine.InputSystem.UI.InputSystemUIInputModule, Unity.InputSystem");

        if(ism != null)es.AddComponent(ism);
        else es.AddComponent<StandaloneInputModule>();
    }

    void BindUI(VisualElement root)
    {
        m_BlueName =root.Q<Label>("blueName");
        m_BlueScore=root.Q<Label>("blueScore");
        m_PurpleName=root.Q<Label>("purpleName");
        m_PurpleScore =root.Q<Label>("purpleScore");
        m_Timer       = root.Q<Label>("matchTimer");
        m_MatchInfo= root.Q<Label>("matchInfo");

        m_PossBlueFill=root.Q<VisualElement>("possBlueFill");
        m_PossPurpleFill = root.Q<VisualElement>("possPurpleFill");
        m_PossBluePct    = root.Q<Label>("possBluePct");
        m_PossPurplePct= root.Q<Label>("possPurplePct");

        m_EventFeed=root.Q<Label>("eventFeed");
        m_Minimap =root.Q<VisualElement>("minimap");

        m_StatsOverlay=root.Q<VisualElement>("statsOverlay");
        m_StatsContent=root.Q<Label>("statsContent");
        m_GoalBanner   = root.Q<VisualElement>("goalBanner");
        m_GoalMain     = root.Q<Label>("goalMain");

        m_GoalSub =root.Q<Label>("goalSub");
        m_SpeedLabel = root.Q<Label>("speedLabel");
        m_SpeedBtn =root.Q<Button>("speedBtn");
        m_CamLabel=root.Q<Label>("camLabel");

        if (m_SpeedBtn != null)m_SpeedBtn.clicked += ()=>
        {
            m_Manager.CycleSpeed();


            UpdateTimeScale();
        };

        if(m_CamLabel != null)m_CamLabel.text =ShowdownManager.CamLabel(m_Manager.CameraViewState).ToUpper();

        var camBtn=root.Q<Button>("camBtn");
        if(camBtn != null)camBtn.clicked += ()=>
        {
            var lbl=m_Manager.CycleCamera();
            if(m_CamLabel != null)m_CamLabel.text=lbl.ToUpper();
        };
        // END GAME → freeze match, show summary, then user clicks "Return to Main Menu"
        var menuBtn= root.Q<Button>("menuBtn");
        if (menuBtn != null) menuBtn.clicked +=()=> m_Manager.RequestMatchSummary();
        m_Manager.OnMatchSummaryRequested += ShowMatchDetails;

        // match-details overlay bindings
        m_DetailsOverlay= root.Q<VisualElement>("detailsOverlay");
        m_DetailsMeta= root.Q<Label>("detailsMeta");
        m_DBlueScore =root.Q<Label>("dBlueScore");
        m_DPurpleScore= root.Q<Label>("dPurpleScore");
        m_DPossBlueFill = root.Q<VisualElement>("dPossBlueFill");
        m_DPossPurpleFill=root.Q<VisualElement>("dPossPurpleFill");
        m_DPossBlueLbl    = root.Q<Label>("dPossBluePct");
        m_DPossPurpleLbl= root.Q<Label>("dPossPurplePct");
        m_DH2hList=root.Q<VisualElement>("dH2hList");
        m_DBlueAgents=root.Q<VisualElement>("dBlueAgents");
        m_DPurpleAgents =root.Q<VisualElement>("dPurpleAgents");
        m_DTimeline= root.Q<VisualElement>("dTimeline");
        m_DTimelineCount = root.Q<Label>("dTimelineCount");
        m_DBallHeat= root.Q<VisualElement>("dBallHeat");
        m_DAgentHeats =root.Q<VisualElement>("dAgentHeats");

        m_DMatchInfo= root.Q<VisualElement>("dMatchInfo");

        // tab buttons + panels
        m_TabOverviewBtn =root.Q<Button>("tabOverviewBtn");
        m_TabAgentsBtn=root.Q<Button>("tabAgentsBtn");
        m_TabTimelineBtn= root.Q<Button>("tabTimelineBtn");
        m_TabHeatmapsBtn=root.Q<Button>("tabHeatmapsBtn");

        m_TabOverview= root.Q<VisualElement>("tabOverview");
        m_TabAgents       = root.Q<VisualElement>("tabAgents");


        m_TabTimeline= root.Q<VisualElement>("tabTimeline");
        m_TabHeatmaps =root.Q<VisualElement>("tabHeatmaps");

        if (m_TabOverviewBtn != null) m_TabOverviewBtn.clicked += () => SelectTab(0);
        if(m_TabAgentsBtn   != null)m_TabAgentsBtn.clicked   +=()=> SelectTab(1);


        if (m_TabTimelineBtn != null)m_TabTimelineBtn.clicked +=()=> SelectTab(2);
        if(m_TabHeatmapsBtn != null)m_TabHeatmapsBtn.clicked +=() => SelectTab(3);

        if (m_DetailsOverlay != null) Show(m_DetailsOverlay, false);

        var detailsReturn= root.Q<Button>("detailsReturn");
        if(detailsReturn != null)detailsReturn.clicked +=()=>
        {
            Time.timeScale = 1f;
            SceneManager.LoadScene("MainMenu");
        };

        //first-person toggle — only relevant when a human is playing
        m_FpLabel = root.Q<Label>("fpLabel");
        var fpBtn = root.Q<Button>("fpBtn");


        if (fpBtn != null)
        {

            fpBtn.style.display =MatchConfig.playYourself ? DisplayStyle.Flex : DisplayStyle.None;
            fpBtn.clicked +=()=> m_Manager.ToggleFirstPerson();
        }
        UpdateFpLabel();

        if(m_StatsOverlay != null) Show(m_StatsOverlay,false);
        if (m_GoalBanner != null)Show(m_GoalBanner,false);
    }

    void BuildMinimapDots()
    {
        if (m_Minimap == null) return;
        m_AgentDots.Clear();
        m_Minimap.Clear();

        //seed the minimap extents from the spawn bounds (they grow to the real play area at runtime)
        m_MapHalfX =Mathf.Max(m_Controller.FieldHalfWidth,1f);
        m_MapHalfZ= Mathf.Max(m_Controller.FieldHalfLength,1f);

        //faint pitch markings so the dots read as a tactical board, not floating chips
        var midline = new VisualElement(); midline.AddToClassList("mm-midline");midline.pickingMode=PickingMode.Ignore; m_Minimap.Add(midline);
        var circle= new VisualElement(); circle.AddToClassList("mm-circle");circle.pickingMode=PickingMode.Ignore; m_Minimap.Add(circle);

        foreach (var item in m_Controller.AgentsList)
        {
            var a =item.Agent;
            var dot=new VisualElement();
            dot.AddToClassList("mm-dot");
            dot.pickingMode =PickingMode.Ignore;
            var col=(a != null && a.team == Team.Purple)? new Color(0.69f,0.41f, 0.94f): new Color(0.18f,0.42f,0.96f);
            dot.style.backgroundColor = col;

            // role marker: G/D/M/S (tactical-board kit label)
            var lbl=new Label(a != null ? RoleInitial(a.position): "");
            lbl.AddToClassList("mm-dot__lbl");
            lbl.pickingMode = PickingMode.Ignore;
            dot.Add(lbl);

            m_Minimap.Add(dot);
            m_AgentDots.Add(dot);
        }

        m_BallDot=new VisualElement();
        m_BallDot.AddToClassList("mm-ball");
        m_BallDot.pickingMode = PickingMode.Ignore;
        m_Minimap.Add(m_BallDot);
    }

    // ---- event subscription (unchanged data side) ----

    void SubscribeEvents()
    {
        if (m_Controller == null) return;
        m_Controller.OnGoalScored        += HandleGoal;
        m_Controller.OnPossessionChanged += HandlePossession;

        m_Controller.OnPassCompleted     += HandlePassCompleted;

        foreach(var item in m_Controller.AgentsList)
        {
            var a =item.Agent;
            if(a == null)continue;
            a.OnShot        += HandleShot;
            a.OnPassAttempt += HandlePass;
            a.OnIntercept   += HandleIntercept;
            a.OnSave        += HandleSave;
        }

    }

    void UnsubscribeEvents()
    {
        if(m_Controller == null)return;
        m_Controller.OnGoalScored        -= HandleGoal;
        m_Controller.OnPossessionChanged -= HandlePossession;
        m_Controller.OnPassCompleted     -= HandlePassCompleted;

        foreach (var item in m_Controller.AgentsList)
        {
            if (item.Agent == null)continue;
            item.Agent.OnShot        -= HandleShot;
            item.Agent.OnPassAttempt -= HandlePass;
            item.Agent.OnIntercept   -= HandleIntercept;
            item.Agent.OnSave        -= HandleSave;
        }
    }

    // ---- event handlers ----

    void HandleGoal(Team team,AgentSoccer scorer,AgentSoccer assister)
    {
        string tc= team == Team.Blue ? kBlueHex : kPurpleHex;
        string sName =scorer != null ? scorer.name : "Unknown";
        string line = $"<color={tc}><b>GOAL</b></color>  {sName}";

        if (assister != null)
            line += $"  <color={kGrayHex}>(Assist: {assister.name})</color>";

        PushEvent(line);
        ShowGoalBanner(team,scorer,assister);
    }

    void HandleShot(AgentSoccer shooter, Vector3 ballPos, Vector3 goalPos, float dist)
    {
        string tc=shooter.team == Team.Blue ? kBlueHex : kPurpleHex;
        if (shooter.team == Team.Blue) m_BlueShots++; else m_PurpleShots++;
        PushEvent($"<color={tc}>SHOT</color>  {shooter.name}  <color={kGrayHex}>({dist:F0}m)</color>");
    }

    void HandlePass(AgentSoccer passer,AgentSoccer target)
    {
        if (passer.team == Team.Blue) m_BluePasses++; else m_PurplePasses++;
    }

    void HandlePassCompleted(AgentSoccer passer,AgentSoccer target,bool success)
    {
        if(success)
        {
            if (passer.team == Team.Blue)m_BluePassesCompleted++;
            else m_PurplePassesCompleted++;
        }
        string tName = target != null ? target.name : "?";


        if (success)
            PushEvent($"<color={kGreenHex}>PASS</color>  {passer.name} <color={kGrayHex}>-></color> {tName}");

        else
            PushEvent($"<color={kRedHex}>FAIL</color>  {passer.name} <color={kGrayHex}>-></color> {tName}");
    }

    void HandleIntercept(AgentSoccer interceptor, AgentSoccer victim)
    {


        string tc=interceptor.team == Team.Blue ? kBlueHex : kPurpleHex;
        if (interceptor.team == Team.Blue)m_BlueIntercepts++;else m_PurpleIntercepts++;
        PushEvent($"<color={tc}>TACKLE</color>  {interceptor.name} <color={kGrayHex}>←</color> {victim.name}");
    }

    void HandleSave(AgentSoccer goalie)
    {
        string tc=goalie.team == Team.Blue ? kBlueHex : kPurpleHex;
        if (goalie.team == Team.Blue)m_BlueSaves++;else m_PurpleSaves++;
        PushEvent($"<color={kGreenHex}>SAVE</color>  <color={tc}>{goalie.name}</color>");
    }

    void HandlePossession(AgentSoccer prev,AgentSoccer next){/* tracked in FixedUpdate */}

    //---- per-frame updates ----

    void UpdateScoreboard()
    {

        if(m_BlueScore   != null)m_BlueScore.text =m_Manager.LiveBlueGoals.ToString();
        if(m_PurpleScore != null) m_PurpleScore.text = m_Manager.LivePurpleGoals.ToString();
    }

    void UpdateTimer()
    {
        float elapsed=m_Manager.MatchElapsedTime;
        int mins=Mathf.FloorToInt(elapsed / 60f);
        int secs= Mathf.FloorToInt(elapsed % 60f);

        if(m_Timer != null) m_Timer.text= $"{mins:00}:{secs:00}";



        string size= m_Manager.fieldSize == ShowdownManager.FieldSize.FiveVsFive ? "5 V 5" : "2 V 2";
        if(m_MatchInfo != null)
            m_MatchInfo.text = size;// continuous match — no MATCH N/M counter
    }

    void UpdatePossession()
    {
        int total=m_BluePossFrames + m_PurplePossFrames;
        float blueRatio =total > 0 ? (float)m_BluePossFrames / total : 0.5f;
        m_PossSmooth=Mathf.Lerp(m_PossSmooth,blueRatio,Time.unscaledDeltaTime * 3f);
        m_PossSmooth = Mathf.Clamp(m_PossSmooth, 0.05f,0.95f);

        if (m_PossBlueFill   != null)m_PossBlueFill.style.width= Length.Percent(m_PossSmooth * 100f);
        if(m_PossPurpleFill != null) m_PossPurpleFill.style.width =Length.Percent((1f - m_PossSmooth) * 100f);
        int bp=Mathf.RoundToInt(m_PossSmooth * 100);

        if (m_PossBluePct   != null)m_PossBluePct.text =$"{bp}%";
        if (m_PossPurplePct != null)m_PossPurplePct.text =$"{100 - bp}%";
    }

    void UpdateMinimap()
    {
        if (m_Controller == null || m_Minimap == null)return;
        const float margin =0.06f;

        var fieldT=m_Controller.transform;


        //local positions of ball + agents
        Vector3 ballLocal=Vector3.zero;
        bool haveBall = m_Controller.ball != null;
        if (haveBall) ballLocal = fieldT.InverseTransformPoint(m_Controller.ball.transform.position);

        int count =m_Controller.AgentsList.Count;
        var agentLocal=new Vector3[count];
        var valid= new bool[count];
        for (int i = 0; i < count; i++)
        {

            var a = m_Controller.AgentsList[i].Agent;
            if (a == null)continue;
            agentLocal[i] =fieldT.InverseTransformPoint(a.transform.position);
            valid[i] = true;
        }

        //grow the mapped extents to fit everything — FieldHalfWidth/Length are only
        // the spawn box, so players roam beyond it; this auto-fits the true play area.
        float hx = m_MapHalfX, hz = m_MapHalfZ;
        if (haveBall){ hx= Mathf.Max(hx,Mathf.Abs(ballLocal.x)); hz = Mathf.Max(hz, Mathf.Abs(ballLocal.z)); }
        for (int i = 0; i < count; i++)
            if(valid[i]) {hx=Mathf.Max(hx,Mathf.Abs(agentLocal[i].x));hz=Mathf.Max(hz,Mathf.Abs(agentLocal[i].z));}
        m_MapHalfX= hx;m_MapHalfZ=hz;

        if(m_BallDot != null && haveBall) SetDot(m_BallDot,ballLocal.x, ballLocal.z,hx,hz,margin);
        for (int i = 0; i < count && i < m_AgentDots.Count; i++)
            if(valid[i])SetDot(m_AgentDots[i],agentLocal[i].x,agentLocal[i].z,hx,hz,margin);
    }

    static string RoleInitial(AgentSoccer.Position p)
    {
        switch (p)
        {
            case AgentSoccer.Position.Goalie:   return "G";
            case AgentSoccer.Position.Defender: return "D";
            case AgentSoccer.Position.Striker:  return "S";
            default:                            return "M";// Midfielder
        }

    }

    static void SetDot(VisualElement dot,float localX, float localZ,float halfW,float halfL, float margin)
    {
        float nx = Mathf.Clamp01(localX / (2f * halfW) + 0.5f);
        float nz =Mathf.Clamp01(localZ /(2f * halfL)+ 0.5f);
        nx = Mathf.Lerp(margin, 1f - margin,nx);
        nz= Mathf.Lerp(margin,1f - margin, nz);


        dot.style.left = Length.Percent(nx * 100f);
        dot.style.top =Length.Percent((1f - nz)* 100f);//+Z up
    }

    void UpdateGoalBanner()
    {
        if(m_GoalBanner == null || m_GoalTimer <= 0f)return;
        m_GoalTimer -= Time.unscaledDeltaTime;


        float alpha;
        float fadeIn= kGoalDuration - m_GoalTimer;
        if(fadeIn < 0.3f) alpha =fadeIn / 0.3f;
        else if (m_GoalTimer < 0.8f) alpha=m_GoalTimer / 0.8f;
        else                      alpha = 1f;


        m_GoalBanner.style.opacity =Mathf.Clamp01(alpha);
        if (m_GoalTimer <= 0f) Show(m_GoalBanner, false);
    }

    void UpdateStatsPanel()
    {
        if (m_StatsOverlay == null || m_StatsContent == null)return;
        if (m_StatsOverlay.resolvedStyle.display == DisplayStyle.None) return;

        int total= m_BluePossFrames + m_PurplePossFrames;
        int bp = total > 0 ? Mathf.RoundToInt((float)m_BluePossFrames / total * 100) : 50;

        m_StatsContent.text =
            $"<b>{bp}%</b>     Possession     <b>{100 - bp}%</b>\n" +
            $"<b>{m_BlueShots}</b>     Shots     <b>{m_PurpleShots}</b>\n" +
            $"<b>{m_BluePassesCompleted}/{m_BluePasses}</b>     Passes     <b>{m_PurplePassesCompleted}/{m_PurplePasses}</b>\n" +
            $"<b>{m_BlueIntercepts}</b>     Tackles     <b>{m_PurpleIntercepts}</b>\n" +
            $"<b>{m_BlueSaves}</b>     Saves     <b>{m_PurpleSaves}</b>\n" +
            $"<b>{m_Manager.LiveBlueGoals}</b>     Goals     <b>{m_Manager.LivePurpleGoals}</b>";
    }

    void UpdateFpLabel()
    {
        if(m_FpLabel == null) return;
        m_FpLabel.text =(m_Manager != null && m_Manager.FirstPersonActive) ? "1ST PERSON: ON" : "1ST PERSON";
    }

    // Speed button: always visible (it's interactive), label reads "0.5X / 1X / …",
    // and we tint it yellow when faster than real-time so it pops as a warning.
    void UpdateTimeScale()
    {
        float ts =m_Manager.timeScale;
        if(m_SpeedLabel != null)
            m_SpeedLabel.text = (Mathf.Approximately(ts, 0.5f) ? "0.5X" : $"{ts:0.#}X");

        if(m_SpeedBtn != null)
        {
            bool fast=ts > 1.01f;
            if(fast)m_SpeedBtn.AddToClassList("hud-btn--speed-fast");
            else      m_SpeedBtn.RemoveFromClassList("hud-btn--speed-fast");
        }

    }

    void ShowGoalBanner(Team team,AgentSoccer scorer,AgentSoccer assister)
    {
        if(m_GoalBanner == null) return;
        Show(m_GoalBanner, true);
        m_GoalTimer=kGoalDuration;

        m_GoalBanner.style.opacity=0f;

        if (m_GoalMain != null)m_GoalMain.text= "GOAL";
        string sName = scorer != null ? scorer.name : "";
        string sub=$"{sName}   {m_Manager.LiveBlueGoals} - {m_Manager.LivePurpleGoals}";
        if(assister != null)sub += $"   (Assist: {assister.name})";
        if (m_GoalSub != null) m_GoalSub.text = sub;
    }


    void PushEvent(string formatted)
    {
        float elapsed=m_Manager.MatchElapsedTime;
        int mins= Mathf.FloorToInt(elapsed / 60f);
        int secs = Mathf.FloorToInt(elapsed % 60f);
        string ts = $"<color={kGrayHex}>{mins:00}:{secs:00}</color>";



        m_EventLog.Insert(0, $"{ts}  {formatted}");
        if (m_EventLog.Count > kMaxEvents)m_EventLog.RemoveAt(m_EventLog.Count - 1);
        if (m_EventFeed != null) m_EventFeed.text= string.Join("\n",m_EventLog);

    }

    void ResetMatchStats()
    {
        m_BluePossFrames=0;m_PurplePossFrames=0;m_PossSmooth=0.5f;
        m_BlueShots= 0; m_PurpleShots = 0;
        m_BluePasses=0;m_PurplePasses=0;
        m_BluePassesCompleted=0; m_PurplePassesCompleted=0;
        m_BlueIntercepts=0;m_PurpleIntercepts=0;
        m_BlueSaves =0;m_PurpleSaves= 0;
        m_EventLog.Clear();
        if (m_EventFeed != null) m_EventFeed.text = "";
    }

    static void Show(VisualElement e,bool on)
    {
        if(e != null) e.style.display=on ? DisplayStyle.Flex : DisplayStyle.None;
    }

    //match details overlay: END GAME -> summary, then Return to Main Menu

    void ShowMatchDetails()
    {
        if (m_DetailsOverlay == null)return;
        var lg=m_Manager.Logger;
        if (lg == null) {Show(m_DetailsOverlay, true); return; }
        //Debug.Log($"details: {lg.BlueGoalsCount}-{lg.PurpleGoalsCount}");

        //meta line
        float dur =lg.MatchDuration;

        int mins = Mathf.FloorToInt(dur / 60f);
        int secs=Mathf.FloorToInt(dur % 60f);
        if(m_DetailsMeta != null)
            m_DetailsMeta.text =$"{lg.MatchFormat}  ·  {mins:00}:{secs:00}  ·  {lg.TotalFrames:N0} frames  ·  Match {m_Manager.CurrentMatchNumber}";

        //score
        if (m_DBlueScore   != null) m_DBlueScore.text= lg.BlueGoalsCount.ToString();
        if(m_DPurpleScore != null)m_DPurpleScore.text=lg.PurpleGoalsCount.ToString();



        //possession
        int totalPoss =lg.BluePossessionFrames + lg.PurplePossessionFrames;
        float bp = totalPoss > 0 ?(float)lg.BluePossessionFrames / totalPoss : 0.5f;
        int bpct = Mathf.RoundToInt(bp * 100f);
        if(m_DPossBlueFill   != null) m_DPossBlueFill.style.width=Length.Percent(bpct);
        if (m_DPossPurpleFill != null) m_DPossPurpleFill.style.width= Length.Percent(100 - bpct);
        if (m_DPossBlueLbl   != null) m_DPossBlueLbl.text= $"{bpct}%";
        if (m_DPossPurpleLbl != null)m_DPossPurpleLbl.text=$"{100 - bpct}%";

        // head-to-head totals (sum agent stats per team)
        BuildH2H(lg);

        // agent tables
        BuildAgentTable(lg,"Blue",m_DBlueAgents);
        BuildAgentTable(lg, "Purple", m_DPurpleAgents);

        // timeline (goals → shots → passes/tackles/saves), sorted by time
        BuildTimeline(lg);

        // heatmaps (ball + each agent)
        BuildHeatmaps(lg);

        // match info tiles
        BuildMatchInfo(lg,dur);

        //open on Overview by default
        SelectTab(0);
        Show(m_DetailsOverlay, true);
    }

    // Switch which tab content is visible + toggle the active tab pill.
    //0 = Overview, 1 = Agents, 2 = Timeline, 3 = Heatmaps.
    void SelectTab(int idx)
    {
        var btns   = new[] { m_TabOverviewBtn, m_TabAgentsBtn, m_TabTimelineBtn, m_TabHeatmapsBtn };
        var panels=new[] { m_TabOverview, m_TabAgents, m_TabTimeline, m_TabHeatmaps};

        for (int i = 0; i < btns.Length; i++)
        {
            if (btns[i] != null)
            {
                if(i == idx)btns[i].AddToClassList("results-tab--active");

                else          btns[i].RemoveFromClassList("results-tab--active");
            }
            if(panels[i]!= null)
            {
                if(i == idx)panels[i].AddToClassList("results-tab-content--active");
                else          panels[i].RemoveFromClassList("results-tab-content--active");
            }
        }
    }

    void BuildH2H(ShowdownLogger lg)
    {
        if (m_DH2hList == null)return;

        m_DH2hList.Clear();

        int bShots= 0, pShots = 0, bPasses = 0,pPasses= 0,
            bInt= 0,pInt = 0,bSaves= 0, pSaves =0;
        foreach (var kv in lg.AgentStatsByName)
        {
            var s = kv.Value;
            if(s.team == "Blue") {bShots += s.shots;bPasses += s.passes; bInt += s.interceptions;bSaves += s.saves; }

            else { pShots += s.shots;pPasses += s.passes;pInt += s.interceptions; pSaves += s.saves;}
        }

        AddH2HRow("Goals",lg.BlueGoalsCount,lg.PurpleGoalsCount);
        AddH2HRow("Shots", bShots,pShots);
        AddH2HRow("Passes",       bPasses,           pPasses);
        AddH2HRow("Interceptions",bInt,pInt);
        AddH2HRow("Saves", bSaves, pSaves);
    }

    void AddH2HRow(string label, int blueVal, int purpleVal)
    {
        var row = new VisualElement();row.AddToClassList("d-h2h-row");
        var l= new Label(blueVal.ToString());l.AddToClassList("d-h2h-left");
        var c = new Label(label.ToUpper());      c.AddToClassList("d-h2h-label");
        var r = new Label(purpleVal.ToString());r.AddToClassList("d-h2h-right");
        row.Add(l); row.Add(c); row.Add(r); m_DH2hList.Add(row);
    }

    void BuildAgentTable(ShowdownLogger lg, string team, VisualElement container)
    {
        if(container == null)return;
        container.Clear();

        // header
        var head = new VisualElement(); head.AddToClassList("d-agent-head");

        head.Add(MakeCol("Agent", "d-col d-col--head d-col-name"));
        head.Add(MakeCol("Role","d-col d-col--head d-col-role"));
        head.Add(MakeCol("Goals",    "d-col d-col--head d-col-stat"));
        head.Add(MakeCol("Assists","d-col d-col--head d-col-stat"));
        head.Add(MakeCol("Shots","d-col d-col--head d-col-stat"));
        head.Add(MakeCol("Passes","d-col d-col--head d-col-stat"));
        head.Add(MakeCol("Tackles","d-col d-col--head d-col-stat"));
        head.Add(MakeCol("Saves","d-col d-col--head d-col-stat"));
        head.Add(MakeCol("Dist (m)","d-col d-col--head d-col-stat"));
        container.Add(head);

        //rows — sort by role (Goalie → Defender → Midfielder → Striker)
        var rows = new List<ShowdownLogger.AgentStats>();
        foreach(var kv in lg.AgentStatsByName)if (kv.Value.team == team)rows.Add(kv.Value);
        rows.Sort((a, b)=> RoleOrder(a.role).CompareTo(RoleOrder(b.role)));

        bool isBlue= team == "Blue";
        foreach(var s in rows)
        {
            var row=new VisualElement();
            row.AddToClassList("d-agent-row");
            row.AddToClassList(isBlue ? "d-agent-row--blue" : "d-agent-row--purple");
            row.Add(MakeCol(s.agentName,"d-col d-col-name"));
            row.Add(MakeCol(s.role,"d-col d-col-role"));
            row.Add(MakeCol(s.goals.ToString(),"d-col d-col-stat"));
            row.Add(MakeCol(s.assists.ToString(),"d-col d-col-stat"));
            row.Add(MakeCol(s.shots.ToString(),"d-col d-col-stat"));
            row.Add(MakeCol($"{s.passesCompleted}/{s.passes}","d-col d-col-stat"));
            row.Add(MakeCol(s.interceptions.ToString(),"d-col d-col-stat"));
            row.Add(MakeCol(s.saves.ToString(), "d-col d-col-stat"));
            row.Add(MakeCol($"{s.distanceCovered:F0}", "d-col d-col-stat"));

            container.Add(row);
        }

        if(rows.Count == 0)
            container.Add(MakeCol("(no agents)", "d-col"));
    }

    static int RoleOrder(string r)=>
        r == "Goalie"   ? 0 :
        r == "Defender" ? 1 :
        r == "Striker"  ? 3 :
                          2;// Midfielder & anything else


    static Label MakeCol(string text,string classes)
    {
        var l =new Label(text);
        foreach(var c in classes.Split(' ')) if(!string.IsNullOrEmpty(c))l.AddToClassList(c);
        return l;
    }

    void BuildTimeline(ShowdownLogger lg)
    {
        if(m_DTimeline == null) return;
        m_DTimeline.Clear();

        //collect every event with a unified shape
        var items =new List<(float t, string tag,string cls, string text)>();

        foreach (var g in lg.Goals) items.Add((g.matchTime, "GOAL", "d-time-item--goal",
            string.IsNullOrEmpty(g.assister)? $"{g.team}  ·  {g.scorer} scores ({g.distanceToGoal:F0}m)"
                                              : $"{g.team}  ·  {g.scorer} scores  (Assist: {g.assister})"));
        foreach (var sh in lg.Shots)items.Add((sh.matchTime,"SHOT", "d-time-item--shot",
            $"{sh.team}  ·  {sh.shooter} from {sh.distanceToGoal:F0}m"));
        foreach (var sv in lg.Saves) items.Add((sv.matchTime, "SAVE", "d-time-item--save",
            $"{sv.team}  ·  {sv.goalie} makes the save"));
        foreach(var ic in lg.Interceptions)items.Add((ic.matchTime, "TACKLE","d-time-item--tackle",
            $"{ic.team}  ·  {ic.interceptor} wins the ball from {ic.victim}"));
        //pass spam can drown the list — only include completed passes, capped
        int passCap=18; int passesShown =0;
        foreach (var p in lg.Passes)
        {
            if(p.result != "completed") continue;
            if (passesShown >= passCap) break;

            items.Add((p.matchTime,"PASS","d-time-item--pass",$"{p.team}  ·  {p.passer} → {p.target}"));
            passesShown++;
        }

        items.Sort((a, b) => a.t.CompareTo(b.t));


        if(m_DTimelineCount != null)
            m_DTimelineCount.text= items.Count == 0 ? "" : $"{items.Count} EVENTS";

        if(items.Count == 0)
        {
            var l =new Label("No events recorded.");
            l.AddToClassList("d-time-text");
            l.style.color = new Color(0.59f, 0.65f, 0.75f);
            m_DTimeline.Add(l);
            return;
        }

        foreach(var(t, tag,cls, text) in items)
        {
            var row=new VisualElement();row.AddToClassList("d-time-item");row.AddToClassList(cls);
            int m= Mathf.FloorToInt(t / 60f), s= Mathf.FloorToInt(t % 60f);
            var ts= new Label($"{m:00}:{s:00}");ts.AddToClassList("d-time-stamp");
            var tg=new Label(tag);tg.AddToClassList("d-time-tag");
            var txt=new Label(text);txt.AddToClassList("d-time-text");
            row.Add(ts); row.Add(tg); row.Add(txt);
            m_DTimeline.Add(row);
        }
    }

    void BuildHeatmaps(ShowdownLogger lg)
    {

        if (m_DBallHeat == null || m_DAgentHeats == null)return;

        // dispose prior textures so re-opening the overlay doesn't leak
        foreach(var t in m_HeatTextures)if (t != null) Destroy(t);
        m_HeatTextures.Clear();
        m_DBallHeat.Clear();

        m_DAgentHeats.Clear();

        // ball — navy over light surface (legible on the light-mode summary)
        if(lg.BallHeatmap != null)
            m_DBallHeat.Add(MakeHeatTile(lg.BallHeatmap, new Color(11f / 255f, 27f / 255f, 58f / 255f), "Ball", true));

        // per-agent — team tint, sorted by team then role
        var entries=new List<KeyValuePair<string,ShowdownLogger.AgentStats>>(lg.AgentStatsByName);
        entries.Sort((a,b)=>
        {
            int t=string.Compare(a.Value.team, b.Value.team,System.StringComparison.Ordinal);
            return t != 0 ? t : RoleOrder(a.Value.role).CompareTo(RoleOrder(b.Value.role));
        });


        foreach (var kv in entries)
        {
            var s = kv.Value;


            var tint=(s.team == "Blue")
                ? new Color(0.18f,0.42f, 0.96f)
                : new Color(0.69f, 0.41f, 0.94f);
            m_DAgentHeats.Add(MakeHeatTile(s.heatmap,tint, $"{s.agentName}  ·  {s.role}",false));
        }
    }

    VisualElement MakeHeatTile(int[,] grid,Color tint, string label, bool isBall)
    {
        var tile= new VisualElement(); tile.AddToClassList("d-heat-tile");
        var img=new VisualElement(); img.AddToClassList("d-heat-img");
        if (isBall) img.AddToClassList("d-heat-img--ball");

        var tex= BuildHeatTexture(grid, tint);

        if (tex != null)
        {
            m_HeatTextures.Add(tex);
            img.style.backgroundImage= new StyleBackground(tex);
        }
        tile.Add(img);

        var lbl = new Label(label); lbl.AddToClassList("d-heat-lbl");
        tile.Add(lbl);
        return tile;
    }

    static Texture2D BuildHeatTexture(int[,]grid,Color tint)
    {
        if (grid == null) return null;
        int nx = grid.GetLength(0), nz = grid.GetLength(1);


        if(nx <= 0 || nz <= 0) return null;

        int maxVal = 0;
        for(int x = 0;x < nx;x++)for(int z =0; z < nz; z++)if(grid[x, z]> maxVal)maxVal = grid[x,z];

        var tex =new Texture2D(nx,nz,TextureFormat.RGBA32,false);
        tex.filterMode=FilterMode.Bilinear;
        tex.wrapMode= TextureWrapMode.Clamp;

        // cold cells = light surface (surface-3), hot cells = team tint — matches the
        // light-mode summary palette so the heatmap blends with the brand page.
        var dark = new Color(236f / 255f, 240f / 255f, 247f / 255f, 1f);
        var pixels = new Color[nx * nz];
        //(x, z) → texture pixel. Texture origin is bottom-left; the field's local +z
        //maps to "forward / blue's offensive end". Putting z directly as the row keeps
        // the orientation consistent with the in-game minimap.
        for(int z =0; z < nz;z++)
        {

            for(int x = 0; x < nx; x++)
            {
                float v= maxVal > 0 ?(float)grid[x, z] / maxVal : 0f;
                v=Mathf.Pow(v, 0.5f);// gamma so low values still show
                pixels[z * nx + x] = Color.Lerp(dark, tint, v);
            }
        }
        tex.SetPixels(pixels);
        tex.Apply(false,false);
        return tex;
    }

    void BuildMatchInfo(ShowdownLogger lg, float dur)
    {
        if(m_DMatchInfo == null)return;
        m_DMatchInfo.Clear();

        int mins = Mathf.FloorToInt(dur / 60f);
        int secs=Mathf.FloorToInt(dur % 60f);
        AddInfoTile("Format",lg.MatchFormat);
        AddInfoTile("Duration", $"{mins:00}:{secs:00}");
        AddInfoTile("Total Frames", $"{lg.TotalFrames:N0}");
        AddInfoTile("Match #",$"{m_Manager.CurrentMatchNumber}");
        AddInfoTile("Blue Models",string.IsNullOrEmpty(lg.BlueModelInfo)? "default" : lg.BlueModelInfo);
        AddInfoTile("Purple Models", string.IsNullOrEmpty(lg.PurpleModelInfo) ? "default" : lg.PurpleModelInfo);
    }

    void AddInfoTile(string key,string val)
    {
        var tile = new VisualElement(); tile.AddToClassList("d-info-tile");
        var k =new Label(key.ToUpper());k.AddToClassList("d-info-key");
        var v = new Label(val);v.AddToClassList("d-info-val");
        tile.Add(k);tile.Add(v); m_DMatchInfo.Add(tile);
    }
}
