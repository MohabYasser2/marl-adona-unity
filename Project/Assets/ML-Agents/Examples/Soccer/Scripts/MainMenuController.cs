using System.Collections.Generic;
using System.Reflection;
using UnityEngine;
using UnityEngine.UIElements;

using UnityEngine.SceneManagement;
using Unity.InferenceEngine;

// UI Toolkit controller for the MainMenu. Drives a multi-step wizard (Home →
//Watch A/B/C or Play A/B/C), reads the user's selections, and launches the
// Showdown scene with a populated MatchConfig. The data side (MatchConfig /
// ModelLibrary) is only read/written here — never changed.
[RequireComponent(typeof(UIDocument))]
public class MainMenuController : MonoBehaviour
{

    public string showdownSceneName="Showdown";

    enum Step { Home, WatchA, WatchB, WatchC, PlayA, PlayB, PlayLoadout, PlayC }


    ModelLibrary m_Lib;

    // watch dropdowns
    DropdownField m_Env, m_Speed, m_Camera, m_BlueObs, m_PurpleObs;
    DropdownField m_BTeam, m_PTeam; // 2v2 team model
    DropdownField m_BG, m_BD, m_BS, m_PG, m_PD, m_PS;     // 5v5 per role
    VisualElement m_BlueTeamGrp, m_BlueRolesGrp, m_PurpleTeamGrp, m_PurpleRolesGrp;

    VisualElement m_SummaryGrid;

    static readonly float[] k_Speeds ={ 0.5f,1f, 2f, 4f, 8f};


    // per-dropdown filtered entry list (index 0 = Latest = newest episode)
    readonly Dictionary<DropdownField, List<ModelLibrary.Entry>> m_Map =
        new Dictionary<DropdownField, List<ModelLibrary.Entry>>();

    // play-yourself
    DropdownField m_PlayerCount, m_EnvSelf, m_P1Dev, m_P2Dev, m_CamSelf, m_P1Team,m_P2Team;
    VisualElement m_P2Card,m_CtrlGrid;
    Label m_DeviceStatus, m_HomeStatus;
    readonly List<MatchConfig.HumanDevice> m_Devices = new List<MatchConfig.HumanDevice>();

    // play-yourself AI loadout (mirrors watch-mode loadout)
    DropdownField m_SBlueObs,m_SPurpleObs;
    DropdownField m_SBTeam, m_SPTeam; //2v2 team-wide
    DropdownField m_SBG, m_SBD, m_SBS, m_SPG, m_SPD, m_SPS; //5v5 per role
    VisualElement m_SBlueTeamGrp, m_SBlueRolesGrp, m_SPurpleTeamGrp, m_SPurpleRolesGrp;

    //screens
    readonly Dictionary<Step, VisualElement> m_Screens=new Dictionary<Step,VisualElement>();
    Step m_Current =Step.Home;

    void Awake()
    {
        //self-heal: if the scene didn't serialize a PanelSettings, load ours from
        //Resources BEFORE UIDocument.OnEnable builds the panel.
        var doc = GetComponent<UIDocument>();
        if (doc != null && doc.panelSettings == null)
        {
            var ps=Resources.Load<PanelSettings>("MainMenuPanelSettings");
            if(ps != null)doc.panelSettings=ps;
        }
    }

    void Start()
    {
        m_Lib = ModelLibrary.Load();
        var doc = GetComponent<UIDocument>();
        var root= doc != null ? doc.rootVisualElement : null;
        if (root == null)
        {

            Debug.LogError("[MainMenu] UIDocument has no root — assign a PanelSettings asset to the UIDocument.");
            return;
        }

        // ---- screens ----
        m_Screens[Step.Home]   = root.Q<VisualElement>("screen-home");
        m_Screens[Step.WatchA]=root.Q<VisualElement>("screen-watch-a");
        m_Screens[Step.WatchB] = root.Q<VisualElement>("screen-watch-b");
        m_Screens[Step.WatchC]=root.Q<VisualElement>("screen-watch-c");


        m_Screens[Step.PlayA] = root.Q<VisualElement>("screen-play-a");
        m_Screens[Step.PlayB] =root.Q<VisualElement>("screen-play-b");
        m_Screens[Step.PlayLoadout]=root.Q<VisualElement>("screen-play-loadout");
        m_Screens[Step.PlayC] = root.Q<VisualElement>("screen-play-c");

        //---- watch dropdowns ----
        m_Env=root.Q<DropdownField>("env");

        m_Speed = root.Q<DropdownField>("speed");

        m_Camera= root.Q<DropdownField>("camera");
        m_BlueObs =root.Q<DropdownField>("blueObs");
        m_PurpleObs=root.Q<DropdownField>("purpleObs");
        m_BTeam= root.Q<DropdownField>("blueTeam");

        m_PTeam=root.Q<DropdownField>("purpleTeam");
        m_BG =root.Q<DropdownField>("blueGoalie");
        m_BD= root.Q<DropdownField>("blueDefender");
        m_BS = root.Q<DropdownField>("blueStriker");
        m_PG= root.Q<DropdownField>("purpleGoalie");
        m_PD=root.Q<DropdownField>("purpleDefender");
        m_PS =root.Q<DropdownField>("purpleStriker");
        m_BlueTeamGrp=root.Q<VisualElement>("blueTeamGroup");
        m_BlueRolesGrp =root.Q<VisualElement>("blueRolesGroup");
        m_PurpleTeamGrp =root.Q<VisualElement>("purpleTeamGroup");
        m_PurpleRolesGrp=root.Q<VisualElement>("purpleRolesGroup");
        m_SummaryGrid =root.Q<VisualElement>("summaryGrid");
        m_HomeStatus= root.Q<Label>("homeStatus");

        SetChoices(m_Env,new List<string> {"Showdown  2 v 2", "Showdown  5 v 5"});


        SetChoices(m_Speed,new List<string>{"0.5x","1x","2x","4x","8x" });
        if(m_Speed != null)m_Speed.index=1; // default to 1x, not 0.5x
        SetChoices(m_Camera,new List<string>{"Broadcast","Top-Down", "Goal Cam", "Corner","Stadium"});
        SetChoices(m_BlueObs,ObsOpts());
        SetChoices(m_PurpleObs,ObsOpts());

        if(m_BlueObs   != null) m_BlueObs.RegisterValueChangedCallback(_ => PopulateTeam(false));
        if (m_PurpleObs != null) m_PurpleObs.RegisterValueChangedCallback(_ => PopulateTeam(true));
        if (m_Env       != null) m_Env.RegisterValueChangedCallback(_ => { PopulateTeam(false); PopulateTeam(true); UpdateMode(); });

        //---- play dropdowns ----
        m_PlayerCount = root.Q<DropdownField>("playerCount");
        m_EnvSelf=root.Q<DropdownField>("envSelf");
        m_CamSelf     = root.Q<DropdownField>("camSelf");
        m_P1Team= root.Q<DropdownField>("p1team");
        m_P2Team      = root.Q<DropdownField>("p2team");
        m_P1Dev=root.Q<DropdownField>("p1device");
        m_P2Dev=root.Q<DropdownField>("p2device");

        m_P2Card =root.Q<VisualElement>("p2card");
        m_CtrlGrid    = root.Q<VisualElement>("ctrlGrid");
        m_DeviceStatus=root.Q<Label>("deviceStatus");

        //---- play-yourself AI loadout (parallel to watch-mode loadout) ----
        m_SBlueObs= root.Q<DropdownField>("selfBlueObs");

        m_SPurpleObs =root.Q<DropdownField>("selfPurpleObs");
        m_SBTeam = root.Q<DropdownField>("selfBlueTeam");
        m_SPTeam          = root.Q<DropdownField>("selfPurpleTeam");
        m_SBG = root.Q<DropdownField>("selfBlueGoalie");
        m_SBD= root.Q<DropdownField>("selfBlueDefender");
        m_SBS             = root.Q<DropdownField>("selfBlueStriker");
        m_SPG=root.Q<DropdownField>("selfPurpleGoalie");
        m_SPD=root.Q<DropdownField>("selfPurpleDefender");
        m_SPS             = root.Q<DropdownField>("selfPurpleStriker");
        m_SBlueTeamGrp    = root.Q<VisualElement>("selfBlueTeamGroup");
        m_SBlueRolesGrp= root.Q<VisualElement>("selfBlueRolesGroup");
        m_SPurpleTeamGrp=root.Q<VisualElement>("selfPurpleTeamGroup");
        m_SPurpleRolesGrp= root.Q<VisualElement>("selfPurpleRolesGroup");

        SetChoices(m_PlayerCount,new List<string>{"1 Player", "2 Players" });
        SetChoices(m_EnvSelf, new List<string>{ "2 v 2", "5 v 5"});
        SetChoices(m_CamSelf,new List<string>{"Broadcast","First Person", "Top-Down","Goal Cam","Corner","Stadium"});
        SetChoices(m_P1Team,new List<string>{"Play as BLUE","Play as PURPLE"});
        SetChoices(m_P2Team,new List<string> {"Play as BLUE","Play as PURPLE"});

        if(m_P2Team != null)m_P2Team.index=1; //default P2 to the opposite side (Purple)

        SetChoices(m_SBlueObs, ObsOpts());
        SetChoices(m_SPurpleObs,ObsOpts());

        if(m_PlayerCount != null) m_PlayerCount.RegisterValueChangedCallback(_ => UpdatePlayerCount());
        if (m_P1Dev    != null) m_P1Dev.RegisterValueChangedCallback(_ => BuildControls());
        if(m_P2Dev    != null) m_P2Dev.RegisterValueChangedCallback(_ => BuildControls());
        if (m_SBlueObs   != null) m_SBlueObs.RegisterValueChangedCallback(_ => PopulateSelfTeam(false));
        if (m_SPurpleObs != null) m_SPurpleObs.RegisterValueChangedCallback(_ => PopulateSelfTeam(true));
        if(m_EnvSelf  != null)m_EnvSelf.RegisterValueChangedCallback(_ => { PopulateSelfTeam(false); PopulateSelfTeam(true);UpdateModeSelf(); });

        //---- navigation ----
        Wire(root, "btnWatch", ()=> GoTo(Step.WatchA));
        Wire(root, "btnPlay",()=> GoTo(Step.PlayA));
        Wire(root, "quit", OnQuit);

        Wire(root, "wA-back", () => GoTo(Step.Home));
        Wire(root, "wA-next", () => GoTo(Step.WatchB));
        Wire(root, "wB-back",() => GoTo(Step.WatchA));
        Wire(root,"wB-next",() => GoTo(Step.WatchC));
        Wire(root, "wC-back", () => GoTo(Step.WatchB));
        Wire(root, "play", OnPlay);

        Wire(root, "pA-back",() => GoTo(Step.Home));
        Wire(root,"pA-next", ()=> GoTo(Step.PlayB));
        Wire(root, "pB-back", () => GoTo(Step.PlayA));

        Wire(root,"pB-next",()=> GoTo(Step.PlayLoadout));
        Wire(root,"pL-back",() => GoTo(Step.PlayB));
        Wire(root,"pL-next",() => GoTo(Step.PlayC));
        Wire(root,"pC-back", ()=> GoTo(Step.PlayLoadout));
        Wire(root,"startSelf",OnStartSelf);

        //---- visuals + initial state ----
        //Appearance is driven entirely by USS (MarladonaTheme.uss + MainMenu.uss).
        // We only load the brand logo texture here; no inline style painting, so
        // the stylesheet stays in control (inline styles can't be overridden by USS).
        LoadLogo(root);



        PopulateTeam(false);
        PopulateTeam(true);
        UpdateMode();
        PopulateSelfTeam(false);
        PopulateSelfTeam(true);
        UpdateModeSelf();
        RefreshDevices();
        UpdatePlayerCount();

        if(m_HomeStatus != null)
        {
            int n=m_Lib != null ? m_Lib.entries.Count : 0;
            m_HomeStatus.text = n > 0
                ? $"{n} trained model(s) available  ·  pick Latest or a specific episode per role."
                : "No trained models found — drop .onnx files in Soccer/Models and run  Tools ▸ Soccer ▸ Rebuild Model Library.  (Agents use built-in behaviour until then.)";
        }

        //show all screens first so they exist in layout, then collapse to Home
        foreach(var kv in m_Screens)Show(kv.Value,false);
        m_Current= Step.Home;
        Show(m_Screens[Step.Home], true);
        AnimateIn(m_Screens[Step.Home]);
    }

    // ---- navigation ----
    void Wire(VisualElement root,string name,System.Action onClick)
    {
        var b = root.Q<Button>(name);
        if(b != null)b.clicked += onClick;
    }

    void GoTo(Step step)
    {
        if (m_Screens.TryGetValue(m_Current,out var prev)) Show(prev,false);
        m_Current= step;
        if (!m_Screens.TryGetValue(step,out var next) || next == null) return;

        OnEnter(step);

        Show(next,true);
        AnimateIn(next);
    }

    void OnEnter(Step step)
    {
        switch (step)
        {

            case Step.WatchB:
                PopulateTeam(false);PopulateTeam(true);UpdateMode();
                break;


            case Step.WatchC:
                BuildSummary();
                break;
            case Step.PlayB:
                RefreshDevices();UpdatePlayerCount();
                break;


            case Step.PlayLoadout:
                PopulateSelfTeam(false); PopulateSelfTeam(true); UpdateModeSelf();
                break;
            case Step.PlayC:
                BuildControls();
                break;
        }
    }

    //---- visuals ----
    void LoadLogo(VisualElement root)
    {
        var logo= root.Q<VisualElement>("logoBig");if (logo == null)return;
        var tex=Resources.Load<Texture2D>("MarladonaLogo");
        if (tex != null){logo.style.backgroundImage =new StyleBackground(tex);logo.style.unityBackgroundScaleMode=ScaleMode.ScaleToFit; }


    }


    void AnimateIn(VisualElement el)
    {
        if(el == null)return;
        el.AddToClassList("screen--enter");
        el.schedule.Execute(() => el.RemoveFromClassList("screen--enter")).StartingIn(30);
    }

    // ---- summary (watch C) ----
    void BuildSummary()
    {
        if(m_SummaryGrid == null)return;
        m_SummaryGrid.Clear();

        bool fives=m_Env != null && m_Env.index == 1;
        AddSumRow("Mode","Watch AI Match", null);
        AddSumRow("Environment", fives ? "Showdown  5 v 5" : "Showdown  2 v 2", null);
        AddSumRow("Camera",m_Camera != null ? m_Camera.value : "Broadcast", null);
        AddSumRow("Speed", m_Speed != null ? m_Speed.value : "1x", null);

        AddSumRow("Blue  ·  Observability", ObsLabel(m_BlueObs), "blue");
        if(fives)
        {
            AddSumRow("Blue  ·  Goalie", ValOf(m_BG),"blue");
            AddSumRow("Blue  ·  Defender", ValOf(m_BD), "blue");
            AddSumRow("Blue  ·  Striker",ValOf(m_BS), "blue");
        }
        else AddSumRow("Blue  ·  Team",ValOf(m_BTeam), "blue");

        AddSumRow("Purple  ·  Observability",ObsLabel(m_PurpleObs),"purple");
        if(fives)
        {
            AddSumRow("Purple  ·  Goalie",ValOf(m_PG),"purple");
            AddSumRow("Purple  ·  Defender", ValOf(m_PD), "purple");
            AddSumRow("Purple  ·  Striker", ValOf(m_PS),"purple");
        }
        else AddSumRow("Purple  ·  Team",ValOf(m_PTeam),"purple");
    }

    void AddSumRow(string key, string val, string accent)
    {
        var row =new VisualElement(); row.AddToClassList("sum-row");
        var k =new Label(key); k.AddToClassList("sum-key");
        var v= new Label(string.IsNullOrEmpty(val)? "—" : val);v.AddToClassList("sum-val");
        if(!string.IsNullOrEmpty(accent))v.AddToClassList(accent);
        row.Add(k); row.Add(v); m_SummaryGrid.Add(row);
    }

    static string ObsLabel(DropdownField d)=> (d != null && d.index == 1)? "Partially Observable" : "Fully Observable";
    static string ValOf(DropdownField d) =>(d != null && !string.IsNullOrEmpty(d.value)) ? d.value : "—";

    //---- play-yourself ----
    void UpdatePlayerCount()
    {

        Show(m_P2Card,m_PlayerCount != null && m_PlayerCount.index == 1);
        BuildControls();
    }

    void RefreshDevices()
    {
        m_Devices.Clear();
        var opts= new List<string>();
        m_Devices.Add(MatchConfig.HumanDevice.KeyboardWASD); opts.Add("Keyboard — WASD");
        m_Devices.Add(MatchConfig.HumanDevice.KeyboardArrows);opts.Add("Keyboard — Arrows");

        var names=new List<string>();

        int pads=CountGamepads(names);
        for (int i=0; i < pads && i < 4;i++)
        {
            m_Devices.Add((MatchConfig.HumanDevice)((int)MatchConfig.HumanDevice.Gamepad1 + i));
            opts.Add($"Gamepad {i + 1}: {names[i]}");
        }

        int keep1=(m_P1Dev != null)? m_P1Dev.index : 0;
        int keep2=(m_P2Dev != null)? m_P2Dev.index : (pads > 0 ? 2 : 1);
        SetChoices(m_P1Dev, new List<string>(opts)); if(m_P1Dev != null)m_P1Dev.index=Mathf.Clamp(keep1,0,opts.Count - 1);
        SetChoices(m_P2Dev,new List<string>(opts)); if (m_P2Dev != null)m_P2Dev.index= Mathf.Clamp(keep2,0,opts.Count - 1);

        if(m_DeviceStatus != null)
            m_DeviceStatus.text = pads > 0
                ? $"{pads} controller(s) detected. Each player can use a gamepad or a half of the keyboard."
                : "No controllers detected — using keyboard halves. Connect a gamepad and reopen this screen to use it.";
        BuildControls();
    }

    //reflection so we don't hard-depend on the Input System assembly
    static int CountGamepads(List<string> names)
    {
        try
        {
            var t =System.Type.GetType("UnityEngine.InputSystem.Gamepad, Unity.InputSystem");
            if (t == null) return 0;
            var all = t.GetProperty("all", BindingFlags.Public | BindingFlags.Static)?.GetValue(null) as System.Collections.IEnumerable;
            if (all == null) return 0;

            int c=0;
            foreach(var g in all)
            {
                var dn = g.GetType().GetProperty("displayName")?.GetValue(g) as string;
                names.Add(string.IsNullOrEmpty(dn) ? $"Controller {c + 1}" : dn);
                c++;
            }
            return c;
        }
        catch{ return 0; }
    }

    MatchConfig.HumanDevice DeviceAt(DropdownField d)
    {
        int i = d != null ? d.index : 0;
        return(i >= 0 && i < m_Devices.Count)? m_Devices[i]: MatchConfig.HumanDevice.KeyboardWASD;
    }

    static (string key, string desc)[] Scheme(MatchConfig.HumanDevice dev)
    {
        switch (dev)
        {
            case MatchConfig.HumanDevice.KeyboardWASD:
                return new[]{ ("W A S D","Move"), ("Space","Shoot"), ("E","Pass"),("Q","Tackle"),("L-Shift","Hold"),("Tab","Switch") };
            case MatchConfig.HumanDevice.KeyboardArrows:
                return new[]{ ("Arrows","Move"), ("R-Shift","Shoot"),("R-Ctrl","Pass"), ("/","Tackle"),(".","Hold"), ("R-Alt","Switch")};


            default: // gamepad — FIFA layout (PS / Xbox)
                return new[] {("L-Stick","Move"), ("Circle / B","Shoot"),("Cross / A","Pass"), ("Square / X","Tackle"),("L2 / LT","Hold"),("L1 / LB","Switch") };

        }
    }

    void BuildControls()
    {


        if(m_CtrlGrid == null)return;
        m_CtrlGrid.Clear();
        AddCtrlHeader("PLAYER 1  ·  " + DeviceName(DeviceAt(m_P1Dev)));
        foreach(var c in Scheme(DeviceAt(m_P1Dev)))AddCtrl(c.key,c.desc);
        if (m_PlayerCount != null && m_PlayerCount.index == 1)
        {
            AddCtrlHeader("PLAYER 2  ·  " + DeviceName(DeviceAt(m_P2Dev)));
            foreach (var c in Scheme(DeviceAt(m_P2Dev)))AddCtrl(c.key, c.desc);
        }
    }

    static string DeviceName(MatchConfig.HumanDevice dev)
    {
        switch(dev)
        {

            case MatchConfig.HumanDevice.KeyboardWASD:   return "Keyboard WASD";
            case MatchConfig.HumanDevice.KeyboardArrows: return "Keyboard Arrows";
            default: return "Gamepad";
        }
    }

    void AddCtrlHeader(string t)
    {
        var l = new Label(t); l.AddToClassList("ctrl-head"); m_CtrlGrid.Add(l);

    }


    void AddCtrl(string key,string desc)
    {
        var item=new VisualElement();item.AddToClassList("ctrl-item");
        var k = new Label(key);  k.AddToClassList("ctrl-key");
        var d=new Label(desc); d.AddToClassList("ctrl-desc");
        item.Add(k);item.Add(d); m_CtrlGrid.Add(item);
    }

    void OnStartSelf()
    {
        MatchConfig.Clear();
        MatchConfig.HasConfig= true;
        MatchConfig.playYourself= true;
        MatchConfig.humanCount =(m_PlayerCount != null && m_PlayerCount.index == 1)? 2 : 1;

        MatchConfig.humanTeam=(m_P1Team != null && m_P1Team.index == 1)? Team.Purple : Team.Blue;
        MatchConfig.humanTeam2 = (m_P2Team != null && m_P2Team.index == 1) ? Team.Purple : Team.Blue;
        bool fives= m_EnvSelf != null && m_EnvSelf.index == 1;
        MatchConfig.fieldSize =fives ? ShowdownManager.FieldSize.FiveVsFive : ShowdownManager.FieldSize.TwoVsTwo;
        MatchConfig.p1Device =DeviceAt(m_P1Dev);
        MatchConfig.p2Device= DeviceAt(m_P2Dev);
        MatchConfig.blueObs= ObsOf(m_SBlueObs) == ModelLibrary.Obs.PO ? ShowdownManager.ObsMode.PartiallyObservable : ShowdownManager.ObsMode.FullyObservable;

        MatchConfig.purpleObs= ObsOf(m_SPurpleObs)== ModelLibrary.Obs.PO ? ShowdownManager.ObsMode.PartiallyObservable : ShowdownManager.ObsMode.FullyObservable;
        MatchConfig.timeScale= 1f;//real-time for humans
        // single continuous match — no auto-end at 5:00, no Match N/M counter
        MatchConfig.matchCount    = 1;
        MatchConfig.matchDuration =0f;
        int camIdx=m_CamSelf != null ? m_CamSelf.index : 0;
        MatchConfig.firstPerson=camIdx == 1;//"First Person"
        MatchConfig.cameraView =camIdx switch
        {

            2 => ShowdownManager.CameraView.TopDown,
            3 => ShowdownManager.CameraView.GoalCam,
            4 => ShowdownManager.CameraView.Corner,
            5 => ShowdownManager.CameraView.Stadium,
            _ => ShowdownManager.CameraView.Broadcast,
        };

        // AI loadout chosen on the new PlayLoadout step (mirrors Watch flow)
        if (fives)
        {
            MatchConfig.blueGoalie =Pick(m_SBG);
            MatchConfig.blueDefender= Pick(m_SBD);
            MatchConfig.blueStriker=Pick(m_SBS);
            MatchConfig.purpleGoalie= Pick(m_SPG);
            MatchConfig.purpleDefender=Pick(m_SPD);
            MatchConfig.purpleStriker  = Pick(m_SPS);
        }
        else //2v2: one model for each team
        {
            MatchConfig.blueTeam =Pick(m_SBTeam);
            MatchConfig.purpleTeam =Pick(m_SPTeam);
        }

        Debug.Log($"[MainMenu] Play-Yourself start: firstPerson={MatchConfig.firstPerson}, camera={MatchConfig.cameraView}, players={MatchConfig.humanCount}, team={MatchConfig.humanTeam}, blueObs={MatchConfig.blueObs}, purpleObs={MatchConfig.purpleObs}");
        SceneManager.LoadScene(showdownSceneName);
    }

    static List<string> ObsOpts()=> new List<string> { "Fully Observable","Partially Observable" };

    // ---- play-yourself AI loadout: populate + 2v2/5v5 group visibility ----
    void PopulateSelfTeam(bool purple)
    {
        var obs =ObsOf(purple ? m_SPurpleObs : m_SBlueObs);

        var pl=PlayersOfSelf();
        Populate(purple ? m_SPTeam : m_SBTeam, ModelLibrary.Role.Any, obs,pl); // 2v2 team
        Populate(purple ? m_SPG    : m_SBG, ModelLibrary.Role.Goalie, obs,pl);
        Populate(purple ? m_SPD    : m_SBD,ModelLibrary.Role.Defender,obs,pl);
        Populate(purple ? m_SPS    : m_SBS,ModelLibrary.Role.Striker,obs, pl);
    }



    void UpdateModeSelf()
    {
        bool fives=m_EnvSelf != null && m_EnvSelf.index == 1;
        Show(m_SBlueTeamGrp,   !fives); Show(m_SBlueRolesGrp,   fives);
        Show(m_SPurpleTeamGrp, !fives);Show(m_SPurpleRolesGrp,fives);
    }

    ModelLibrary.Players PlayersOfSelf() => (m_EnvSelf != null && m_EnvSelf.index == 1)
        ? ModelLibrary.Players.FiveVFive : ModelLibrary.Players.TwoVTwo;


    static void SetChoices(DropdownField d, List<string> opts)
    {
        if (d == null) return;
        d.choices= opts;
        d.index = 0;
    }


    ModelLibrary.Obs ObsOf(DropdownField d)=>(d != null && d.index == 1) ? ModelLibrary.Obs.PO : ModelLibrary.Obs.FO;
    ModelLibrary.Players PlayersOf() =>(m_Env != null && m_Env.index == 1)? ModelLibrary.Players.FiveVFive : ModelLibrary.Players.TwoVTwo;

    void PopulateTeam(bool purple)
    {
        var obs =ObsOf(purple ? m_PurpleObs : m_BlueObs);
        var pl  = PlayersOf();
        Populate(purple ? m_PTeam : m_BTeam, ModelLibrary.Role.Any,obs,pl);//2v2 team
        Populate(purple ? m_PG : m_BG,ModelLibrary.Role.Goalie, obs, pl);
        Populate(purple ? m_PD : m_BD, ModelLibrary.Role.Defender,obs,pl);
        Populate(purple ? m_PS : m_BS,ModelLibrary.Role.Striker, obs,pl);
    }

    // 2v2 = one team model; 5v5 = three role models. Show the right group.
    void UpdateMode()
    {
        bool fives = m_Env != null && m_Env.index == 1;
        Show(m_BlueTeamGrp,!fives); Show(m_BlueRolesGrp, fives);
        Show(m_PurpleTeamGrp, !fives); Show(m_PurpleRolesGrp, fives);
    }

    static void Show(VisualElement e, bool on)
    {
        if (e != null) e.style.display = on ? DisplayStyle.Flex : DisplayStyle.None;

    }

    void Populate(DropdownField d,ModelLibrary.Role role, ModelLibrary.Obs obs,ModelLibrary.Players players)
    {
        if (d == null)return;
        var list =m_Lib != null ? m_Lib.ForRole(role,obs,players): new List<ModelLibrary.Entry>();
        var opts =new List<string>();

        if (list.Count == 0)opts.Add("(none)");
        else for(int i=0;i < list.Count;i++)opts.Add((i == 0 ? "Latest · " : "")+ list[i].display);
        m_Map[d]=list;
        d.choices = opts;
        d.index = 0;//newest episode = Latest, selected by default

    }

    ModelAsset Pick(DropdownField d)
    {
        if(d == null)return null;
        var list =m_Map.TryGetValue(d, out var l) ? l : null;
        if (list == null || list.Count == 0)return null;// "(none)" → null → built-in behaviour
        int idx=d.index; // 0 = Latest = list[0]
        return (idx >= 0 && idx < list.Count)? list[idx].model : list[0].model;

    }

    void OnPlay()
    {
        MatchConfig.Clear();
        MatchConfig.HasConfig= true;

        bool fives=m_Env != null && m_Env.index == 1;


        MatchConfig.fieldSize = fives ? ShowdownManager.FieldSize.FiveVsFive : ShowdownManager.FieldSize.TwoVsTwo;

        MatchConfig.blueObs= ObsOf(m_BlueObs)== ModelLibrary.Obs.PO ? ShowdownManager.ObsMode.PartiallyObservable : ShowdownManager.ObsMode.FullyObservable;
        MatchConfig.purpleObs = ObsOf(m_PurpleObs) == ModelLibrary.Obs.PO ? ShowdownManager.ObsMode.PartiallyObservable : ShowdownManager.ObsMode.FullyObservable;


        if(fives)
        {
            MatchConfig.blueGoalie=Pick(m_BG);
            MatchConfig.blueDefender = Pick(m_BD);
            MatchConfig.blueStriker =Pick(m_BS);
            MatchConfig.purpleGoalie=Pick(m_PG);
            MatchConfig.purpleDefender= Pick(m_PD);
            MatchConfig.purpleStriker  = Pick(m_PS);
        }
        else //2v2: one model for the whole team
        {
            MatchConfig.blueTeam= Pick(m_BTeam);
            MatchConfig.purpleTeam = Pick(m_PTeam);
        }

        MatchConfig.timeScale=(m_Speed != null && m_Speed.index >= 0 && m_Speed.index < k_Speeds.Length)
            ? k_Speeds[m_Speed.index] : 1f;

        MatchConfig.cameraView = (m_Camera != null)
            ? (ShowdownManager.CameraView)Mathf.Clamp(m_Camera.index,0,4)
            : ShowdownManager.CameraView.Broadcast;

        //Showdown is a single continuous match — no auto-end, no "Match N/M". The
        // user stops it with the END GAME button. Goals still reset to a kickoff
        //(SoccerEnvController owns that); only the OUTER cap is removed.
        MatchConfig.matchCount = 1;
        MatchConfig.matchDuration =0f; // 0 == unlimited (ShowdownManager treats it that way)

        // Debug.Log($"[MainMenu] watch start: {MatchConfig.fieldSize} speed {MatchConfig.timeScale}");
        SceneManager.LoadScene(showdownSceneName);
    }

    void OnQuit()
    {

#if UNITY_EDITOR
        UnityEditor.EditorApplication.isPlaying= false;
#else
        Application.Quit();
#endif
    }
}
