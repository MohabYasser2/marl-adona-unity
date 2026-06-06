using System.Collections.Generic;
using Unity.InferenceEngine;
using Random =UnityEngine.Random;
using Unity.MLAgents;

using Unity.MLAgents.Policies;
using TMPro;
using UnityEngine;


public class SoccerEnvController : MonoBehaviour
{
    [System.Serializable]
    public class PlayerInfo
    {

        public AgentSoccer Agent;
        [HideInInspector]
        public Vector3 StartingPos;
        [HideInInspector]
        public Quaternion StartingRot;
        [HideInInspector]
        public Rigidbody Rb;
        
    }



    //max academy steps before this arena resets
    [Tooltip("Max Environment Steps")]public int MaxEnvironmentSteps =5000;

    public GameObject ball;

    [HideInInspector]
    public Rigidbody ballRb;
    Vector3 m_BallStartingPos;
    private const float k_BallSpawnY = 1.5f;

    [Header("Goal References")]
    [Tooltip("Goal object for Team Blue's net. Used for progress-based shaping.")]
    public Transform blueGoal;
    [Tooltip("Goal object for Team Purple's net. Used for progress-based shaping.")]
    public Transform purpleGoal;

    [Header("Match Score UI")]
    public TMP_Text blueScoreText;
    public TMP_Text purpleScoreText;
    [Tooltip("Reset both team scores when either team reaches this value.")]
    public int pointsToWin =10;

    [Header("Spawn Settings")]
    [Tooltip("Random X offset applied to each agent around its team base spawn.")]
    public Vector2 agentSpawnXOffsetRange= new Vector2(-3.0f, 3.0f);
    [Tooltip("Random Z offset applied to each agent around its team base spawn.")]
    public Vector2 agentSpawnZOffsetRange=new Vector2(-2.0f,2.0f);
    [Tooltip("Hard local-space X clamp for agent spawn positions inside this arena.")]
    public Vector2 agentSpawnXBounds= new Vector2(-12.5f,12.5f);
    [Tooltip("Hard local-space Z clamp for agent spawn positions inside this arena.")]
    public Vector2 agentSpawnZBounds =new Vector2(-7.0f,7.0f);

    private int m_BlueGoals;
    private int m_PurpleGoals;

    //List of Agents On Platform
    public List<PlayerInfo> AgentsList=new List<PlayerInfo>();

    private SoccerSettings m_SoccerSettings;


    private SimpleMultiAgentGroup m_BlueAgentGroup;
    private SimpleMultiAgentGroup m_PurpleAgentGroup;

    private int m_ResetTimer;
    private bool m_GoalBeingProcessed;
    private float m_LastDistanceToBlueGoal;
    private float m_LastDistanceToPurpleGoal;

    // current ball holder (null = ball is free)
    AgentSoccer _ballHolder;

    public AgentSoccer ballHolder
    {
        get => _ballHolder;
        set
        {
            var prev =_ballHolder;
            _ballHolder = value;
            if(prev != value)
            {
                // resolve any pending pass when someone picks it up
                if(pendingPassPasser != null && value != null)
                {


                    bool success=(value == pendingPassTarget);
                    OnPassCompleted?.Invoke(pendingPassPasser, pendingPassTarget, success);
                    pendingPassPasser= null;
                    pendingPassTarget =null;
                }

                OnPossessionChanged?.Invoke(prev,value);

            }
        }
    }

    // physics steps left where nobody can pick up the ball.
    // set whenever it's released so a same-frame grab can't skip the intercept.
    [HideInInspector]
    public int ballFreeCooldown=0;


    [HideInInspector] public AgentSoccer lastPasser=null;
    [HideInInspector]public int lastPassStep =-1;
    [HideInInspector] public float lastPassAttackingX = 0f;  // passer's atkX at pass time, for progressive-pass bonus
    [HideInInspector] public AgentSoccer lastKicker = null;  //for wall-hit penalty
    [HideInInspector]public AgentSoccer lastShooter=null; // for shot-goal bonus
    [HideInInspector] public int lastShotStep =-1;

    //last touch PER team — used for own-goal filtering + scorer attribution.
    // Distinct from lastKicker because lastKicker is nulled after wall hits to
    //suppress double penalties; the per-team trackers persist until the next
    //ResetScene so deflection goals are still credited to whoever actually shot.
    [HideInInspector]public AgentSoccer lastBlueToucher= null;
    [HideInInspector]public AgentSoccer lastPurpleToucher=null;

    //Single entry point for "an agent just touched the ball" — updates lastKicker
    // and the per-team last-toucher in one call. Callers in AgentSoccer should
    // prefer this over assigning lastKicker directly.
    public void RecordTouch(AgentSoccer agent)
    {
        if(agent == null)return;
        lastKicker =agent;
        if(agent.team == Team.Blue) lastBlueToucher=agent;
        else                          lastPurpleToucher= agent;
    }


    [HideInInspector]public AgentSoccer pendingPassPasser =null;
    [HideInInspector]public AgentSoccer pendingPassTarget=null;

    public int CurrentStep => m_ResetTimer;

    // showdown analytics events
    public System.Action<Team,AgentSoccer, AgentSoccer> OnGoalScored;// team, kicker, passer
    public System.Action OnEpisodeReset;
    public System.Action<AgentSoccer,AgentSoccer> OnPossessionChanged;// prev, new
    public System.Action<AgentSoccer,AgentSoccer,bool> OnPassCompleted; // passer, target, success

    public float FieldHalfWidth  => Mathf.Max(Mathf.Abs(agentSpawnXBounds.x), Mathf.Abs(agentSpawnXBounds.y));
    public float FieldHalfLength => Mathf.Max(Mathf.Abs(agentSpawnZBounds.x), Mathf.Abs(agentSpawnZBounds.y));

    void Awake()
    {
        // Initialize groups in Awake so FixedUpdate never sees null references,
        //even if the Academy's FixedUpdate fires before our Start().
        m_BlueAgentGroup = new SimpleMultiAgentGroup();
        m_PurpleAgentGroup=new SimpleMultiAgentGroup();

        //auto-attach the formation-anchor visualiser so every soccer field
        //prefab (2v2, 5v5, RoleBased, *FO, Small variants) gets the on-pitch
        // markers without prefab edits. Skip if already present (e.g. added in
        // the Inspector with custom colours).
        if(GetComponent<FormationAnchorVisualizer>()== null)
            gameObject.AddComponent<FormationAnchorVisualizer>();

        // Resolve goal references in Awake — the FormationAnchorVisualizer's
        //Start() reads them via GetOwnGoalPosition(), and sibling Start()
        // order is undefined. If we resolved in Start() the visualiser might
        //see nulls and fall back to transform.position ± 12 (the silent
        //bug that put both teams' anchors at ±7.5 instead of the correct
        // ±9.9 against goals at ±16.5).
        TryResolveGoalReferences();
    }


    void Start()
    {
        m_SoccerSettings =FindFirstObjectByType<SoccerSettings>();
        ballRb=ball.GetComponent<Rigidbody>();
        ballRb.collisionDetectionMode= CollisionDetectionMode.ContinuousDynamic;
        ballRb.interpolation = RigidbodyInterpolation.Interpolate; // match the agents so a carried or flying ball doesn't judder

        m_BallStartingPos = new Vector3(ball.transform.position.x, k_BallSpawnY, ball.transform.position.z);
        // (TryResolveGoalReferences already ran in Awake)
        foreach (var item in AgentsList)
        {
            item.StartingPos =item.Agent.transform.position;
            item.StartingRot= item.Agent.transform.rotation;
            item.Rb = item.Agent.GetComponent<Rigidbody>();

            var behaviorParameters=item.Agent.GetComponent<BehaviorParameters>();
            var isBlueTeam= behaviorParameters != null
                ? behaviorParameters.TeamId == (int)Team.Blue
                : item.Agent.team == Team.Blue;

            if (isBlueTeam)
            {
                m_BlueAgentGroup.RegisterAgent(item.Agent);
            }
            else
            {
                m_PurpleAgentGroup.RegisterAgent(item.Agent);
            }
        }
        ResetMatchScore();
        ApplyTeamModels();
        //randomise kickoff so neither side always starts with the ball
        ResetScene(Random.value < 0.5f ? Team.Blue : Team.Purple);
        LogTeamAssignments();

    }


    // applies models from SoccerSettings. empty fields leave the agent's BP
    // model alone, so you can do partial overrides (e.g. trained vs untrained).
    void ApplyTeamModels()
    {
        if (m_SoccerSettings == null) return;

        foreach (var item in AgentsList)
        {
            if (item.Agent == null) continue;

            var bp=item.Agent.GetComponent<BehaviorParameters>();
            if (bp == null)continue;

            //per-role model wins over team-wide
            var isBlueAgent=bp.TeamId ==(int)Team.Blue;
            ModelAsset roleModel =(isBlueAgent,item.Agent.position)switch
            {
                (true, AgentSoccer.Position.Goalie)=> m_SoccerSettings.blueGoalieModel,
                (true,AgentSoccer.Position.Defender)=> m_SoccerSettings.blueDefenderModel,
                (true,AgentSoccer.Position.Striker)=> m_SoccerSettings.blueStrikerModel,
                (false, AgentSoccer.Position.Goalie)=> m_SoccerSettings.purpleGoalieModel,
                (false, AgentSoccer.Position.Defender)=> m_SoccerSettings.purpleDefenderModel,
                (false, AgentSoccer.Position.Striker)   => m_SoccerSettings.purpleStrikerModel,
                _                                       => null
            };

            if(roleModel != null)
            {
                bp.Model =roleModel;
                continue;
            }

            // fall back to team model
            ModelAsset model=isBlueAgent ? m_SoccerSettings.blueTeamModel
                                           : m_SoccerSettings.purpleTeamModel;

            if(model != null)
                bp.Model = model;
        }
    }

    //dumps agent names, team ids, and X positions to the console.
    //expected: blue (TeamId=0) on -X, purple (TeamId=1) on +X.
    // if any agent is on the wrong side, fix its TeamId in the inspector.
    void LogTeamAssignments()
    {
        var sb=new System.Text.StringBuilder();
        sb.AppendLine("=== SoccerEnvController: Team Assignments ===");

        sb.AppendLine($"  BlueGoal  position X = {(blueGoal   != null ? blueGoal.position.x.ToString("F1")   : "NULL")}");
        sb.AppendLine($"  PurpleGoal position X = {(purpleGoal != null ? purpleGoal.position.x.ToString("F1") : "NULL")}");
        sb.AppendLine("  --- Agents ---");

        foreach (var item in AgentsList)
        {
            var bp=item.Agent.GetComponent<BehaviorParameters>();
            var teamId =bp != null ? bp.TeamId : -1;


            var team = item.Agent.team;
            var posX =item.Agent.transform.position.x;
            sb.AppendLine($"  [{item.Agent.name}]  TeamId={teamId}  team={team}  posX={posX:F1}");
        }

        sb.AppendLine("=============================================");
        sb.AppendLine("Expected: blue(TeamId=0) on -X, purple(TeamId=1) on +X.");
        Debug.Log(sb.ToString());
    }

    [ContextMenu("Debug Team Assignments")]
    void DebugTeamAssignmentsMenu()
    {
        LogTeamAssignments();
    }

    private void UpdateScoreText()
    {
        if(blueScoreText != null)
        {
            blueScoreText.text="Blue: " + m_BlueGoals;
        }

        if(purpleScoreText != null)
        {
            purpleScoreText.text ="Purple: " + m_PurpleGoals;
        }
    }

    private void ResetMatchScore()
    {
        m_BlueGoals=0;
        m_PurpleGoals =0;
        UpdateScoreText();
    }

    void FixedUpdate()
    {
        // clear the goal guard on tick 0 so stale physics callbacks can't bleed in
        if (m_ResetTimer == 0)
            m_GoalBeingProcessed= false;


        // watchdog: the guard should only be set for the one frame between a goal
        // and its reset. If it's still set while the timer keeps ticking, a goal
        // handler threw before ResetScene ran — force-clear so detection recovers
        // instead of dying for the rest of the match.
        if (m_GoalBeingProcessed && m_ResetTimer > 2)
        {
            Debug.LogWarning("[SoccerEnvController] goal guard was stuck — force-clearing (a goal handler likely threw).");
            m_GoalBeingProcessed= false;
        }

        if(ballFreeCooldown > 0)ballFreeCooldown--;


        //pass failed (window expired, nobody caught it) -> penalise passer
        if (lastPasser != null && lastPassStep >= 0)
        {
            int elapsed =m_ResetTimer - lastPassStep;


            if (elapsed > m_SoccerSettings.passReceiveWindow)
            {
                lastPasser.AddReward(m_SoccerSettings.passFailPenalty);
                lastPasser=null;
                lastPassStep =-1;


            }
        }

        // backup goal-line check: a held ball is teleported each frame so it
        //can clip past the goal and the collider misses
        CheckBallPastGoalLine();

        // while a goalie is holding the ball, push any opponent inside that
        //goalie's d-zone OUT to the nearest boundary point. Stops opp
        // attackers camping on the keeper and stealing the ball the instant
        //it is released.
        PushEnemiesFromHoldingGkDZone();

        m_ResetTimer += 1;
        // if (m_ResetTimer % 500 == 0) Debug.Log($"env step {m_ResetTimer}");
        if(m_ResetTimer >= MaxEnvironmentSteps && MaxEnvironmentSteps > 0)
        {
            if(m_BlueAgentGroup == null || m_PurpleAgentGroup == null) return;
            // timeout, penalise both teams
            if (m_SoccerSettings != null)
            {
                m_BlueAgentGroup.AddGroupReward(m_SoccerSettings.timeoutPenalty);
                m_PurpleAgentGroup.AddGroupReward(m_SoccerSettings.timeoutPenalty);


            }

            m_BlueAgentGroup.GroupEpisodeInterrupted();
            m_PurpleAgentGroup.GroupEpisodeInterrupted();
            ResetScene(Random.value < 0.5f ? Team.Blue : Team.Purple);
        }
    }

    // backup goal detection for free balls. fast shots can punch through the
    // goal collider without OnCollisionEnter firing.
    // skipped for held balls because they get teleported every frame and would
    // clip past the goal x near the back wall, counting fake "goals".
    void CheckBallPastGoalLine()
    {
        if(m_GoalBeingProcessed)return;
        if (ballHolder != null) return;
        if (ball == null || blueGoal == null || purpleGoal == null) return;

        float ballX = ball.transform.position.x;

        //blue goal on -X, so past it = purple scored
        if(ballX < blueGoal.position.x)
        {
            GoalTouched(Team.Purple);
            return;
        }

        //purple goal on +X, past it = blue scored
        if(ballX > purpleGoal.position.x)
        {
            GoalTouched(Team.Blue);
        }
    }

    // While `ballHolder` is a goalie, treat the goalie's d-zone as a solid
    // wall to opponents — FIFA-style: clamp position to the boundary and
    // cancel ONLY the inward velocity component so the player can still
    //slide tangentially along the edge (rather than being teleported with
    //all motion killed). Mirrors marl_football _push_enemies_from_holding_gk_dzone().
    void PushEnemiesFromHoldingGkDZone()
    {
        if(m_SoccerSettings == null)return;
        var holder= _ballHolder;
        if (holder == null || holder.position != AgentSoccer.Position.Goalie) return;

        var gkTeam =holder.team;
        var goalPos = GetOwnGoalPosition(gkTeam);
        float dirSign = (gkTeam == Team.Blue) ? 1f : -1f;
        float front= m_SoccerSettings.goalieZoneFrontOffset;
        float depth =m_SoccerSettings.goalieZoneDepth;
        float halfW=m_SoccerSettings.goalieZoneHalfWidth;

        foreach(var item in AgentsList)
        {
            var a= item.Agent;
            if(a == null || a.team == gkTeam) continue;//teammates allowed
            var rb=a.agentRb;
            if(rb == null)continue;
            var pos = rb.position;
            var newPos = AgentSoccer.NearestPointOutsideDZone(
                pos,goalPos, dirSign,front,depth,halfW);
            //NearestPointOutsideDZone returns `pos` unchanged when already
            //outside, so identical components mean the agent is already out
            if(newPos.x == pos.x && newPos.z == pos.z)continue;

            //outward direction = vector from agent's current (inside) pos
            // to its boundary clamp point. Normalised it's the wall-normal
            // (approx — exact for the rectangle face, slightly off near the
            // cap junction, close enough for a movement constraint).
            Vector3 outward = newPos - pos;
            outward.y= 0f;

            float outLen= outward.magnitude;

            // clamp to the boundary
            newPos.y=pos.y;
            rb.position = newPos;

            if (outLen > 1e-4f)
            {
                outward /= outLen;
                Vector3 v=rb.linearVelocity;
                float vAlongOut=Vector3.Dot(new Vector3(v.x,0f, v.z),outward);
                // velocity pointing INWARD has negative dot with outward — kill that component
                if (vAlongOut < 0f)
                {
                    v.x -= outward.x * vAlongOut;

                    v.z -= outward.z * vAlongOut;
                    rb.linearVelocity=v;
                }
            }
        }
    }

    public void ResetBall()
    {
        if (ball == null) return;
        //Lazy-init: ShowdownManager (execution order -100) can call ResetScene
        //-> ResetBall BEFORE this controller's Start() runs, so ballRb /
        // m_BallStartingPos may not be set yet. Guard against the null-ref that
        //otherwise spams the console (and eventually crashes the Editor).
        if(ballRb == null) ballRb=ball.GetComponent<Rigidbody>();
        if(m_BallStartingPos == Vector3.zero)
            m_BallStartingPos=new Vector3(ball.transform.position.x, k_BallSpawnY,
                                            ball.transform.position.z);

        var randomPosX=Random.Range(-2.5f,2.5f);
        var randomPosZ = Random.Range(-2.5f, 2.5f);

        ball.transform.position = m_BallStartingPos + new Vector3(randomPosX, 0f,randomPosZ);
        if(ballRb != null)
        {
            ballRb.isKinematic = false; // never let a reset leave the ball frozen
            ballRb.linearVelocity= Vector3.zero;
            ballRb.angularVelocity= Vector3.zero;
        }
        UpdateBallGoalDistances();


    }

    private void TryResolveGoalReferences()
    {
        // transform.Find() only checks DIRECT children. In the stock prefabs
        //GoalBlue/GoalPurple are grandchildren (under the "Field" object),
        // so a Find() lookup silently fails and the goal-position fallback
        // (transform.position ± 12) takes over — wrong for any prefab whose
        // actual goals sit at ±16.5. Search the full hierarchy by name.
        if (blueGoal == null)blueGoal=FindDescendantByName(transform,"GoalBlue");
        if (purpleGoal == null) purpleGoal = FindDescendantByName(transform, "GoalPurple");

        // robust fallback: any field variant tags its goals blueGoal/purpleGoal.
        // Resolving by tag guarantees the anti-tunneling goal-line check stays on
        //even if a field names its goals differently.
        if(blueGoal == null) blueGoal=FindDescendantByTag(transform,"blueGoal");
        if(purpleGoal == null)purpleGoal=FindDescendantByTag(transform, "purpleGoal");

        if (blueGoal == null || purpleGoal == null)
            Debug.LogWarning($"[SoccerEnvController] Goal refs unresolved (blue={(blueGoal!=null)}, purple={(purpleGoal!=null)}) " +
                             "— fast shots may tunnel without scoring.");
    }

    static Transform FindDescendantByTag(Transform parent,string tag)
    {
        if (parent == null)return null;
        for (int i = 0;i < parent.childCount; i++)
        {
            var child =parent.GetChild(i);
            if (child.CompareTag(tag))return child;
            var nested=FindDescendantByTag(child, tag);
            if(nested != null) return nested;
        }
        return null;
    }



    static Transform FindDescendantByName(Transform parent,string name)
    {

        if(parent == null)return null;
        for (int i =0;i < parent.childCount;i++)
        {
            var child= parent.GetChild(i);


            if (child.name == name)return child;
            var nested =FindDescendantByName(child, name);
            if (nested != null)return nested;
        }
        return null;
    }

    private static float Distance2D(Vector3 a, Vector3 b)
    {
        var axz=new Vector2(a.x,a.z);
        var bxz=new Vector2(b.x, b.z);
        return Vector2.Distance(axz,bxz);
    }


    private void UpdateBallGoalDistances()
    {
        if(ball == null || blueGoal == null || purpleGoal == null)
        {
            return;
        }

        var ballPos = ball.transform.position;
        m_LastDistanceToBlueGoal =Distance2D(ballPos,blueGoal.position);
        m_LastDistanceToPurpleGoal = Distance2D(ballPos, purpleGoal.position);

    }



    public float GetBallProgressReward(Team touchingTeam)
    {
        if(ball == null || blueGoal == null || purpleGoal == null || m_SoccerSettings == null)
        {
            return 0f;
        }

        var ballPos = ball.transform.position;
        var currentDistanceToBlueGoal = Distance2D(ballPos, blueGoal.position);
        var currentDistanceToPurpleGoal= Distance2D(ballPos, purpleGoal.position);

        float progress;
        if (touchingTeam == Team.Blue)
        {
            progress =m_LastDistanceToPurpleGoal - currentDistanceToPurpleGoal;
        }

        else
        {
            progress =m_LastDistanceToBlueGoal - currentDistanceToBlueGoal;
        }

        m_LastDistanceToBlueGoal=currentDistanceToBlueGoal;
        m_LastDistanceToPurpleGoal= currentDistanceToPurpleGoal;

        return Mathf.Max(0f,progress) * m_SoccerSettings.ballProgressRewardScale;
    }


    public void GoalTouched(Team scoredTeam)
    {
        if(m_GoalBeingProcessed)return;
        if (m_BlueAgentGroup == null || m_PurpleAgentGroup == null) return;
        m_GoalBeingProcessed = true;

        // Real-soccer attribution: the goal is credited to the last player from
        //the SCORING team who touched the ball. If nobody from that team has
        // touched it this play, the result is a pure own-goal deflection — we
        // discard it: no score change, no reward, no analytics event. The play
        //is still reset so the ball doesn't get stuck in the net.
        AgentSoccer scorer= (scoredTeam == Team.Blue) ? lastBlueToucher : lastPurpleToucher;
        if (scorer == null)
        {
            Debug.Log($"[SoccerEnvController] Own goal discarded — no toucher on scoring team. " +
                      $"(net={(scoredTeam == Team.Blue ? "Purple" : "Blue")}, lastKicker={(lastKicker != null ? lastKicker.name : "null")})");

            lastPasser = null;
            lastPassStep=-1;
            try
            {
                m_PurpleAgentGroup.EndGroupEpisode();
                m_BlueAgentGroup.EndGroupEpisode();
            }
            catch(System.Exception e){ Debug.LogError($"[SoccerEnvController] EndGroupEpisode threw (own goal): {e}"); }
            //Kickoff goes to the team whose net it went into — same rule as a legit goal.
            var concedingTeamOG=scoredTeam == Team.Blue ? Team.Purple : Team.Blue;
            ResetScene(concedingTeamOG);
            return;
        }

        var remainingTimeRatio= 1f - (float)m_ResetTimer / MaxEnvironmentSteps;
        // Debug.Log($"goal {scoredTeam}, scorer {scorer.name}, t={remainingTimeRatio:0.00}");
        var scoreReward=
            m_SoccerSettings.goalReward
            + m_SoccerSettings.fastGoalBonusScale * remainingTimeRatio;

        if(scoredTeam == Team.Blue)
        {
            m_BlueGoals += 1;
            m_BlueAgentGroup.AddGroupReward(scoreReward);
            m_PurpleAgentGroup.AddGroupReward(m_SoccerSettings.concedePenalty);
        }
        else
        {

            m_PurpleGoals += 1;
            m_PurpleAgentGroup.AddGroupReward(scoreReward);
            m_BlueAgentGroup.AddGroupReward(m_SoccerSettings.concedePenalty);
        }

        // group concede penalty is split across all agents, so also hit
        //the conceding goalie/defender personally - clearer signal.
        var concedingTeam = scoredTeam == Team.Blue ? Team.Purple : Team.Blue;
        foreach(var item in AgentsList)
        {


            if (item.Agent.team != concedingTeam) continue;
            if(item.Agent.position == AgentSoccer.Position.Goalie)
                item.Agent.AddReward(m_SoccerSettings.goaliePersonalConcedePenalty);
            else if (m_SoccerSettings.useRoleBasedShaping &&
                     item.Agent.position == AgentSoccer.Position.Defender)
                item.Agent.AddReward(m_SoccerSettings.defenderPersonalConcedePenalty);
        }

        // shot goal: reward goals that came from a Shoot (not a dribble-in) so agents
        // learn to shoot instead of walking the ball over the line.
        if(lastShooter != null &&
            lastShooter.team == scoredTeam &&
            lastShotStep >= 0 &&
            m_ResetTimer - lastShotStep <= m_SoccerSettings.shotGoalWindow)
        {
            lastShooter.AddReward(m_SoccerSettings.shotGoalReward);

            AddTeamGroupReward(scoredTeam, m_SoccerSettings.shotGoalTeamBonus);
        }

        //assist: last passer on scoring team within the step window
        if (lastPasser != null &&
            lastPasser.team == scoredTeam &&
            lastPassStep >= 0 &&
            m_ResetTimer - lastPassStep <= m_SoccerSettings.assistStepWindow)
        {
            lastPasser.AddReward(m_SoccerSettings.assistReward);

            //defender assist bonus, teaches them to create goals via passing
            if(m_SoccerSettings.useRoleBasedShaping &&
                lastPasser.position == AgentSoccer.Position.Defender)
            {

                lastPasser.AddReward(m_SoccerSettings.defenderAssistBonus);
            }
        }
        //fire analytics event before clearing state. A throwing subscriber
        // (HUD banner, logger, etc.) must NOT prevent the reset below — otherwise
        // m_GoalBeingProcessed stays stuck true and goal detection dies for the
        // rest of the match. So everything from here on is exception-isolated and
        // ResetScene() is guaranteed to run.
        try
        {
            AgentSoccer assistAgent = (lastPasser != null &&
                lastPasser.team == scoredTeam &&
                lastPassStep >= 0 &&
                m_ResetTimer - lastPassStep <= m_SoccerSettings.assistStepWindow)
                ? lastPasser : null;
            OnGoalScored?.Invoke(scoredTeam,scorer,assistAgent);
        }
        catch (System.Exception e){Debug.LogError($"[SoccerEnvController] OnGoalScored subscriber threw: {e}");}

        lastPasser=null;
        lastPassStep=-1;

        try { UpdateScoreText();}catch(System.Exception e) {Debug.LogError(e); }

        if(m_BlueGoals >= pointsToWin || m_PurpleGoals >= pointsToWin)
        {
            try { ResetMatchScore(); } catch (System.Exception e) { Debug.LogError(e); }
        }

        try
        {
            m_PurpleAgentGroup.EndGroupEpisode();
            m_BlueAgentGroup.EndGroupEpisode();

        }
        catch (System.Exception e) {Debug.LogError($"[SoccerEnvController] EndGroupEpisode threw: {e}");}

        ResetScene(concedingTeam);//ALWAYS runs -> m_ResetTimer=0 -> guard clears next tick
    }


    //ball-action helpers

    public void AddTeamGroupReward(Team team,float reward)
    {

        if(team == Team.Blue)
            m_BlueAgentGroup?.AddGroupReward(reward);
        else
            m_PurpleAgentGroup?.AddGroupReward(reward);
    }

    public void ReleaseAllBallHolders()
    {
        foreach (var item in AgentsList)
        {

            item.Agent.ForceReleaseBall();
        }
        ballHolder=null;
    }

    public List<AgentSoccer> GetTeammates(AgentSoccer agent)
    {
        var teammates=new List<AgentSoccer>();
        foreach (var item in AgentsList)
        {

            if (item.Agent != agent && item.Agent.team == agent.team)
                teammates.Add(item.Agent);
        }
        return teammates;
    }

    public Vector3 GetOpponentGoalPosition(Team team)
    {


        if(team == Team.Blue && purpleGoal != null)return purpleGoal.position;
        if (team == Team.Purple && blueGoal != null)return blueGoal.position;
        return transform.position +(team == Team.Blue ? Vector3.right : Vector3.left) * 12f;

    }

    public Vector3 GetOwnGoalPosition(Team team)
    {
        if(team == Team.Blue && blueGoal != null) return blueGoal.position;
        if(team == Team.Purple && purpleGoal != null)return purpleGoal.position;
        return transform.position +(team == Team.Blue ? Vector3.left : Vector3.right) * 12f;
    }

    public void ResetScene(Team? kickoffTeam=null)
    {
        m_ResetTimer=0;
        //m_GoalBeingProcessed is cleared on tick 0 in FixedUpdate so that
        //physics callbacks queued in the same frame as GoalTouched can't bypass the guard
        ReleaseAllBallHolders();
        lastPasser=null;
        lastPassStep=-1;
        lastPassAttackingX =0f;
        lastKicker=null;
        lastBlueToucher     = null;
        lastPurpleToucher=null;
        lastShooter=null;
        lastShotStep= -1;
        pendingPassPasser = null;
        pendingPassTarget = null;

        ballFreeCooldown= 0;

        //Reset ball FIRST so we know its centre when picking the kickoff
        //striker's spawn (they spawn ON the ball — no post-spawn snap).
        ResetBall();

        // Decide which striker (if any) is taking the kickoff. They get the
        //ball position as their spawn, the rest of the team plays formation.
        AgentSoccer kickoffAgent =null;
        if(kickoffTeam.HasValue)
        {
            foreach(var item in AgentsList)
            {


                if(item.Agent.team != kickoffTeam.Value) continue;
                if (item.Agent.position == AgentSoccer.Position.Striker)
                { kickoffAgent = item.Agent;break; }
            }
            if (kickoffAgent == null)
                foreach (var item in AgentsList)
                    if (item.Agent.team == kickoffTeam.Value &&
                        item.Agent.position != AgentSoccer.Position.Goalie)
                    {kickoffAgent = item.Agent;break; }
        }

        //Spawn every agent at their formation home (defender/striker anchor
        // points, GK in front of own goal). This is the same point the role
        //shaping reward gradient targets and the FormationAnchorVisualizer
        //draws — so visual, reward target, and spawn now agree.
        foreach(var item in AgentsList)
        {
            Vector3 spawnPos=ComputeFormationSpawn(item.Agent);
            //override the kickoff striker's spawn to the ball position
            if (item.Agent == kickoffAgent)
                spawnPos=ball.transform.position;

            //small jitter so identical episodes don't reproduce bit-exact
            // (smaller than before — formation is the dominant signal now)
            float jx = Random.Range(-0.8f,0.8f);
            float jz= Random.Range(-0.8f,0.8f);
            spawnPos += new Vector3(jx, 0f,jz);

            //Y comes from the controller plane so the agent doesn't sink
            // into the floor (capsule centre sits 1.5 above the pitch)
            spawnPos.y = transform.position.y + 1.5f;

            // Clamp lateral to the pitch (X must stay free to allow GK in net
            // and strikers near opp goal beyond agentSpawnXBounds)
            var localSpawnPos= transform.InverseTransformPoint(spawnPos);
            localSpawnPos.z =Mathf.Clamp(localSpawnPos.z, agentSpawnZBounds.x, agentSpawnZBounds.y);
            spawnPos=transform.TransformPoint(localSpawnPos);

            // Face the attacking goal (MoveAgent will keep enforcing this,
            // but set it here so visualisations on frame-0 look right)
            var faceDir=(item.Agent.team == Team.Blue)? Vector3.right : Vector3.left;
            var newRot =Quaternion.LookRotation(faceDir);

            item.Agent.transform.SetPositionAndRotation(spawnPos, newRot);
            item.Rb.linearVelocity=Vector3.zero;
            item.Rb.angularVelocity =Vector3.zero;
        }

        try {OnEpisodeReset?.Invoke(); }

        catch(System.Exception e){Debug.LogError($"[SoccerEnvController] OnEpisodeReset subscriber threw: {e}"); }
    }

    // Where each role sits at episode start. This is a KICKOFF formation —
    // both teams in their own halves, GK in front of own goal — NOT the
    // attacking anchor home (xFrac=0.80) the strikers' reward gradient
    //targets. Mirrors marl_football's reset() (gk=0.08, def=0.25, atk=0.40
    //x_frac from own goal). The reward shaping then teaches strikers to
    //PUSH FORWARD to the deep anchor; spawning them already at the deep
    // anchor would look like both teams kicked off in the opp box.
    Vector3 ComputeFormationSpawn(AgentSoccer agent)
    {
        var ownGoal= GetOwnGoalPosition(agent.team);
        var oppGoal=GetOpponentGoalPosition(agent.team);
        float halfLength=FieldHalfLength;

        float xFrac;
        float zFracBase=0.5f, zSpacing=0f;
        switch (agent.position)
        {
            case AgentSoccer.Position.Goalie:
                xFrac =0.08f;// just outside own goal, inside D

                zFracBase =0.5f; zSpacing= 0f;
                break;
            case AgentSoccer.Position.Defender:
                xFrac = 0.25f; // deep in own half (matches python reset)
                zFracBase=0.30f;zSpacing=0.40f;
                break;

            case AgentSoccer.Position.Striker:
                xFrac =0.40f;//own half, just before midfield
                zFracBase = 0.30f; zSpacing = 0.40f;
                break;
            default:                    // legacy Midfielder
                xFrac=0.45f;
                zFracBase =0.5f;zSpacing = 0f;
                break;
        }

        int idx = SameRoleTeammateIndex(agent);
        float worldX= Mathf.Lerp(ownGoal.x,oppGoal.x, xFrac);
        float zFrac=Mathf.Min(0.93f, zFracBase + zSpacing * idx);
        float zLocal= -halfLength + zFrac * 2f * halfLength;
        float worldZ = transform.TransformPoint(new Vector3(0f,0f,zLocal)).z;
        return new Vector3(worldX, transform.position.y,worldZ);
    }

    // index of this agent among same-role same-team teammates (sorted by
    //InstanceID), so the two defenders / two strikers land on different
    // zFrac rungs and don't spawn on top of each other.
    int SameRoleTeammateIndex(AgentSoccer agent)
    {
        int idx = 0;
        foreach (var item in AgentsList)
        {
            if (item.Agent == null || item.Agent == agent) continue;
            if (item.Agent.team != agent.team) continue;

            if (item.Agent.position != agent.position) continue;
            if (item.Agent.GetInstanceID() < agent.GetInstanceID())idx++;
        }
        return idx;
    }
}
