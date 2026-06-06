using UnityEngine;
using Unity.MLAgents;
using Unity.MLAgents.Actuators;
using Unity.MLAgents.Policies;

using Unity.MLAgents.Sensors;

public enum Team
{
    Blue= 0,
    Purple= 1
}


//soccer agent with explicit ball actions (hold/shoot/pass/intercept) and
// role-based reward shaping. set the Position enum in the inspector per agent.
// action space is (3, 3, 5): forward/back, strafe, ball action.
public class AgentSoccer : Agent
{
    public enum Position
    {

        Striker,
        Midfielder,
        Defender,
        Goalie
    }

    [HideInInspector]
    public Team team;

    public Position position;

    [SerializeField]Renderer headbandRenderer;// auto-found if empty

    // headband colors per role
    static readonly Color k_HeadbandStriker=new Color(1f,0.2f,0.2f);

    static readonly Color k_HeadbandMidfielder =new Color(0.2f, 0.85f, 0.2f);
    static readonly Color k_HeadbandDefender= Color.white;

    static readonly Color k_HeadbandGoalie=new Color(1f,0.65f, 0f);

    float m_Existential;
    float m_LateralSpeed;
    float m_ForwardSpeed;

    [HideInInspector]
    public Rigidbody agentRb;
    SoccerSettings m_SoccerSettings;
    SoccerEnvController m_EnvController;
    BehaviorParameters m_BehaviorParameters;
    public Vector3 initialPos;
    public float rotSign;
    EnvironmentParameters m_ResetParams;

    // --- human control (Play-Yourself) ---
    // ShowdownManager flips the chosen agents to BehaviorType.HeuristicOnly and
    //calls SetHumanControl() BEFORE the field activates, so Heuristic() drives them.
    [System.NonSerialized]public bool humanControlled;
    [System.NonSerialized] public MatchConfig.HumanDevice humanDevice=MatchConfig.HumanDevice.KeyboardWASD;
    public void SetHumanControl(bool on,MatchConfig.HumanDevice device)
    {
        humanControlled = on;
        humanDevice = device;
    }

    // ground selection ring marking the human-controlled agent.
    //playerIndex 0 = P1 (yellow), 1 = P2 (red).
    LineRenderer m_Ring;
    public void SetControlHighlight(bool on, int playerIndex)
    {
        EnsureRing();
        if(m_Ring == null)return;
        if (on)
        {
            Color c =playerIndex == 1 ? new Color(0.95f,0.15f, 0.15f): new Color(1f,0.85f,0.05f);

            m_Ring.startColor=c;
            m_Ring.endColor= c;
            if (m_Ring.material != null) m_Ring.material.color = c;
        }
        m_Ring.enabled= on;
    }

    void EnsureRing()
    {


        if(m_Ring != null) return;
        var go=new GameObject("ControlRing");
        go.transform.SetParent(transform, false);
        go.transform.localPosition= new Vector3(0f,0.06f,0f);
        go.transform.localRotation =Quaternion.Euler(90f, 0f, 0f); // lay the ribbon flat on the ground


        var lr=go.AddComponent<LineRenderer>();

        lr.useWorldSpace=false;
        lr.loop =true;
        lr.alignment =LineAlignment.TransformZ;
        const int seg =48;

        const float r=1.15f;
        lr.positionCount=seg;
        for(int i = 0; i < seg; i++)
        {
            float a= (float)i / seg * Mathf.PI * 2f;
            lr.SetPosition(i,new Vector3(Mathf.Cos(a) * r,Mathf.Sin(a) * r, 0f));
        }
        lr.widthMultiplier   = 0.14f;
        lr.numCapVertices=4;
        lr.numCornerVertices= 2;
        lr.textureMode =LineTextureMode.Stretch;
        lr.shadowCastingMode =UnityEngine.Rendering.ShadowCastingMode.Off;
        lr.receiveShadows    = false;

        var sh =Shader.Find("Sprites/Default");
        if(sh != null)lr.material = new Material(sh);



        m_Ring= lr;
        m_Ring.enabled = false;
    }

    //exposed so ShowdownManager can poll the gamepad "switch player" button (L1 / LB, FIFA)
    public static bool GamepadSwitch(int pad) => GamepadReader.ReadButton(pad, "leftShoulder");

    //ball-action state
    bool m_IsHoldingBall;
    public bool IsHoldingBall => m_IsHoldingBall;
    float m_BallRollRadius; // cached ball radius for the dribble roll, filled on first use

    //--- animation hooks (read by PlayerAnimatorDriver; set in MoveAgent) ---
    [HideInInspector]public int  animForward;// 0 none, 1 forward, 2 backward
    [HideInInspector] public int  animRight; // 0 none, 1 strafe +Z, 2 strafe -Z
    [HideInInspector] public int  animBall; // 0 none, 1 hold, 2 shoot, 3 pass, 4 intercept
    [HideInInspector] public int  animBallStamp; // step counter when a ball action fired

    int m_InterceptCooldown;
    int m_HoldCooldown;
    int m_TackledCooldown;// set when dispossessed by a tackle: blocks instant tackle-back
    int m_PossessionProtect;// set when this agent wins the ball: immune to tackles briefly
    int m_GoalieHoldTimer; // ticks while goalie holds, auto-shoots at limit

    float m_PrevAttackingBallX;
    bool  m_PrevAttackingBallXValid;

    const float k_ShootPower= 6000f;
    const float k_PassPower =4000f;

    const float k_HoldOffset = 0.8f;//ball offset ahead of holder
    const int   k_HoldCooldownSteps=15;

    //lead-pass physics
    const float k_EstimatedBallSpeed = 40f;
    const float k_PassMinForceFactor = 0.35f;
    const float k_PassMaxForceFactor=1.6f;
    //ball keeps this much of the carrier's run speed on release so a pass on the move doesn't stall
    const float k_PassCarryFactor = 0.8f;

    //per-role intercept cooldowns (physics steps, ~50 Hz)
    const int k_InterceptCooldown_Defender =30;
    const int k_InterceptCooldown_Midfielder =60;
    const int k_InterceptCooldown_Striker = 120;

    // full-obs mode
    const int   k_FullObsBase=26;// 7+6+5+4+4
    const float k_VelNorm = 1f / 20f;

    // compact (PO) obs: self(7) + game-state(5) + goals(4) + cooldowns(4).
    //Ball & other agents are deliberately omitted -> sensed via ray sensors.
    const int   k_CompactObs= 20;

    // reusable buffer, avoids per-frame GC
    readonly System.Collections.Generic.List<AgentSoccer> m_SortBuffer=
        new System.Collections.Generic.List<AgentSoccer>(5);

    //showdown analytics events. (shooter, ball pos, goal pos, dist), (passer, target), etc.
    public System.Action<AgentSoccer,Vector3, Vector3,float> OnShot;
    public System.Action<AgentSoccer, AgentSoccer> OnPassAttempt;
    public System.Action<AgentSoccer,AgentSoccer> OnIntercept;
    public System.Action<AgentSoccer> OnSave;

    protected new void Awake()
    {
        var bp = GetComponent<BehaviorParameters>();

        if(bp != null)
        {

            bp.BrainParameters.ActionSpec = ActionSpec.MakeDiscrete(3, 3, 5);

            //full-obs mode: kill the ray sensor components only.
            // don't deactivate the GameObject or the agent mesh disappears.
            if (bp.BrainParameters.VectorObservationSize >= k_FullObsBase + 8)
            {
                foreach (var ray in GetComponentsInChildren<RayPerceptionSensorComponent3D>(true))
                    ray.enabled = false;
            }
        }
        base.Awake();
    }

    public override void Initialize()
    {
        m_EnvController= GetComponentInParent<SoccerEnvController>();
        m_Existential=m_EnvController != null
            ? 1f / m_EnvController.MaxEnvironmentSteps
            : 1f / MaxStep;

        m_BehaviorParameters = gameObject.GetComponent<BehaviorParameters>();
        if (m_BehaviorParameters.TeamId == (int)Team.Blue)
        {
            team    = Team.Blue;
            rotSign =1f;
        }
        else
        {
            team = Team.Purple;
            rotSign = -1f;
        }

        // each role spawns at its tactical line. offset is "defending" direction
        //(negative for blue, positive for purple)
        float depthOffset;

        switch (position)
        {
            case Position.Goalie:   depthOffset =-11f;break;
            case Position.Defender: depthOffset=-6f;break;
            case Position.Midfielder: depthOffset =0f;break;
            default: depthOffset =4f; break;// striker
        }


        float xOffset= rotSign * depthOffset;
        initialPos=new Vector3(transform.position.x + xOffset, 1.5f, transform.position.z);

        // movement is world-aligned (no rotation) so forward = lateral speed.
        //strafing is the only way to move sideways.
        // all roles same speed for now, kept the switch so i can tune per-role later
        switch (position)
        {
            case Position.Goalie:
                m_LateralSpeed=1.0f;
                m_ForwardSpeed=1.0f;
                break;
            case Position.Striker:
                m_LateralSpeed=1.0f;
                m_ForwardSpeed=1.0f;
                break;
            case Position.Midfielder:
                m_LateralSpeed= 1.0f;
                m_ForwardSpeed =1.0f;
                break;
            case Position.Defender:
                m_LateralSpeed = 1.0f;
                m_ForwardSpeed=1.0f;
                break;
        }

        m_SoccerSettings =FindFirstObjectByType<SoccerSettings>();
        agentRb=GetComponent<Rigidbody>();
        agentRb.maxAngularVelocity =500;
        agentRb.collisionDetectionMode = CollisionDetectionMode.ContinuousDynamic;
        agentRb.interpolation = RigidbodyInterpolation.Interpolate; // physics runs at 50Hz, camera glides every frame, so smooth the gap
        m_ResetParams= Academy.Instance.EnvironmentParameters;

        if(m_EnvController != null)
        {
            var agentColliders = GetComponents<Collider>();
            var ballColliders =m_EnvController.ball.GetComponents<Collider>();
            foreach (var ac in agentColliders)
                foreach(var bc in ballColliders)
                    Physics.IgnoreCollision(ac,bc,true);

            //player-player collisions stay enabled so they can't stack on the ball
        }


        ApplyHeadbandColor();
    }

    void ApplyHeadbandColor()
    {
        if (headbandRenderer == null)
        {
            var t= transform.Find("Headband")?? FindChildRecursive(transform,"Headband");

            if(t != null) headbandRenderer=t.GetComponent<Renderer>();
        }


        if (headbandRenderer == null) return;
        Color c= position switch
        {
            Position.Striker    => k_HeadbandStriker,
            Position.Midfielder => k_HeadbandMidfielder,
            Position.Defender   => k_HeadbandDefender,
            Position.Goalie     => k_HeadbandGoalie,
            _                   => Color.white
        };
        //Use MaterialPropertyBlock to avoid creating extra material instances
        var block = new MaterialPropertyBlock();


        headbandRenderer.GetPropertyBlock(block);
        block.SetColor("_Color",c);
        headbandRenderer.SetPropertyBlock(block);
    }

    void FixedUpdate()
    {
        if(m_InterceptCooldown > 0) m_InterceptCooldown--;
        if(m_HoldCooldown > 0) m_HoldCooldown--;
        if(m_TackledCooldown > 0)m_TackledCooldown--;
        if (m_PossessionProtect > 0) m_PossessionProtect--;
        //if (m_IsHoldingBall) Debug.Log($"{name} holding, gkTimer={m_GoalieHoldTimer}");

        // While holding: pin the ball in front of the agent as a KINEMATIC body.
        // kinematic means no gravity and no ground contact to fight, which is what
        // used to make it shiver in place. y just stays put once physics is off it.
        if (m_IsHoldingBall && m_EnvController != null)
        {
            var ballRb =m_EnvController.ballRb;
            if (!ballRb.isKinematic) ballRb.isKinematic = true;

            var targetPos=transform.position + transform.forward * k_HoldOffset;
            targetPos.y =ballRb.position.y;
            ballRb.position =targetPos;
        }

        // Auto-pickup: if the ball is free and within hold radius, grab it automatically
        if(!m_IsHoldingBall && m_HoldCooldown <= 0 && m_EnvController != null &&
            m_EnvController.ballHolder == null && m_EnvController.ballFreeCooldown <= 0)
        {
            var ballDist = Vector3.Distance(transform.position,
                                            m_EnvController.ball.transform.position);
            if (ballDist <= m_SoccerSettings.holdRadius)
                TryHoldBall();
        }

        if (position == Position.Goalie && m_EnvController != null && m_SoccerSettings != null)
        {
            EnforceGoalieZone();
            TickGoalieHoldTimer();
        }
    }

    // Re-pin the held ball to the dribbler's INTERPOLATED position for rendering.
    // FixedUpdate locks it to the physics (stepped) position; since the agents are
    // interpolated, that would make the ball jitter relative to the carrier. In
    //LateUpdate transform.position is the interpolated value, so the ball tracks
    // the carrier smoothly. Physics/possession logic is untouched.
    void LateUpdate()
    {
        if(!m_IsHoldingBall || m_EnvController == null)return;
        var ballRb = m_EnvController.ballRb;
        if (ballRb == null)return;
        var targetPos = transform.position + transform.forward * k_HoldOffset;
        targetPos.y   = ballRb.position.y;
        RollBall(ballRb, targetPos - ballRb.position); // spin by how far it moved so the dribble rolls
        ballRb.position=targetPos;
    }

    // Cosmetic dribble roll: rotate the held ball by the distance it travels each
    // frame (roll-without-slip). It's a sphere collider so the spin changes nothing
    // physics-side, and it only runs while the ball is kinematic in our hands.
    void RollBall(Rigidbody ballRb, Vector3 move)
    {
        move.y = 0f;
        float moved = move.magnitude;
        if (moved < 1e-4f) return;

        if (m_BallRollRadius <= 0f)
        {
            var sc = m_EnvController.ball.GetComponent<SphereCollider>();
            var ls = m_EnvController.ball.transform.lossyScale;
            m_BallRollRadius = Mathf.Max(0.1f, (sc != null ? sc.radius : 0.5f) * Mathf.Max(ls.x, ls.y, ls.z));
        }

        var axis = Vector3.Cross(Vector3.up, move).normalized;
        ballRb.rotation = Quaternion.AngleAxis(moved / m_BallRollRadius * Mathf.Rad2Deg, axis) * ballRb.rotation;
    }

    void TickGoalieHoldTimer()
    {
        if (!m_IsHoldingBall){ m_GoalieHoldTimer= 0;return;}

        m_GoalieHoldTimer++;
        int limit=m_SoccerSettings.goalieMaxHoldSteps;
        if (limit > 0 && m_GoalieHoldTimer >= limit)
        {
            //auto-shoot at the opponent goal
            ForceReleaseBall();
            var goalPos=m_EnvController.GetOpponentGoalPosition(team);
            var shootDir=(new Vector3(goalPos.x,0f,goalPos.z) -
                            new Vector3(m_EnvController.ball.transform.position.x, 0f,
                                        m_EnvController.ball.transform.position.z)).normalized;
            m_EnvController.RecordTouch(this);
            m_EnvController.ballRb.linearVelocity =Vector3.zero;
            m_EnvController.ballRb.AddForce(shootDir * k_ShootPower,ForceMode.Force);
            m_GoalieHoldTimer = 0;
        }
    }

    void EnforceGoalieZone()
    {

        var goalPos=m_EnvController.GetOwnGoalPosition(team);
        var halfW   = m_SoccerSettings.goalieZoneHalfWidth;
        var depth= m_SoccerSettings.goalieZoneDepth;
        var front= m_SoccerSettings.goalieZoneFrontOffset;

        // blue defends -X (zone extends +X), purple defends +X (zone extends -X)
        float dirSign = (team == Team.Blue) ? 1f : -1f;

        if (IsInsideDZone(agentRb.position,goalPos, dirSign, front,depth, halfW))
            return;

        //hard clamp: teleport to nearest point inside the d-zone
        var clamped = NearestPointInDZone(agentRb.position,goalPos,dirSign, front,depth, halfW);
        clamped.y = agentRb.position.y;
        agentRb.position        = clamped;

        agentRb.linearVelocity = Vector3.zero;
        agentRb.angularVelocity =Vector3.zero;

        AddReward(-m_SoccerSettings.goalieOutOfZonePenaltyScale);
    }

    // d-zone geometry helpers. zone = rectangle (length totalDepth-halfWidth) + semicircle cap of radius halfWidth.
    //dirSign is +1 if the zone extends toward +X from the goal, -1 toward -X.
    static bool IsInsideDZone(Vector3 pos,Vector3 goalPos,float dirSign,
                               float frontOffset, float totalDepth,float halfWidth)
    {
        float forwardDist=dirSign *(pos.x - goalPos.x);
        float lateralDist=Mathf.Abs(pos.z - goalPos.z);

        if(forwardDist < frontOffset)return false;

        float relForward=forwardDist - frontOffset;
        float rectDepth  = Mathf.Max(0f, totalDepth - halfWidth);

        //rectangle part
        if (relForward <= rectDepth)
            return lateralDist <= halfWidth;

        // semicircle cap
        float capDx =relForward - rectDepth;
        return capDx * capDx + lateralDist * lateralDist <= halfWidth * halfWidth;
    }

    // returns the nearest point OUTSIDE the d-zone (inverse of NearestPointInDZone).
    // For a position already outside, returns the original position. For a
    // position inside, returns the closest exit point — radially outward from
    // the cap centre when in the cap region, or laterally to the nearer side-
    //wall when in the rectangle region. `margin` is a small extra push past
    //the boundary so the point is unambiguously outside.
    //
    // Used by SoccerEnvController.FixedUpdate to push enemy players out of
    // a goalie's d-zone while that goalie is holding the ball.
    public static Vector3 NearestPointOutsideDZone(Vector3 pos, Vector3 goalPos, float dirSign,
                                                    float frontOffset, float totalDepth, float halfWidth,
                                                    float margin=0.05f)
    {
        float forwardDist= dirSign * (pos.x - goalPos.x);
        float lateralOff= pos.z - goalPos.z;

        //already in front of the zone (between zone-front and goal opening)
        if(forwardDist < frontOffset)return pos;


        float rectDepth=Mathf.Max(0f,totalDepth - halfWidth);
        float relForward = forwardDist - frontOffset;

        //past the cap — already outside
        if(relForward > totalDepth) return pos;

        if (relForward <= rectDepth)
        {
            //rectangle region: must be laterally inside
            if(Mathf.Abs(lateralOff)> halfWidth)return pos;
            float side = lateralOff >= 0f ? 1f : -1f;
            return new Vector3(pos.x, pos.y, goalPos.z + side * (halfWidth + margin));
        }

        //cap region: inside the semicircle?
        float capDx  = relForward - rectDepth;
        float distSq =capDx * capDx + lateralOff * lateralOff;
        if (distSq >= halfWidth * halfWidth) return pos;

        float dist= Mathf.Sqrt(distSq);
        if(dist < 1e-4f)
        {
            //at the cap centre — push laterally (deterministic)
            return new Vector3(pos.x, pos.y, goalPos.z +(halfWidth + margin));
        }

        float scale= (halfWidth + margin) / dist;
        float exitDx   = capDx * scale;
        float exitLat  = lateralOff * scale;


        return new Vector3(
            goalPos.x + dirSign * (frontOffset + rectDepth + exitDx),
            pos.y,
            goalPos.z + exitLat);

    }

    //returns the nearest point inside the d-zone, used to hard-clamp the goalie
    static Vector3 NearestPointInDZone(Vector3 pos, Vector3 goalPos, float dirSign,
                                        float frontOffset,float totalDepth,float halfWidth)
    {
        float forwardDist = dirSign * (pos.x - goalPos.x);


        float lateralOff =pos.z - goalPos.z;

        // must be at least at frontOffset so we're in front of the goal, not in the net
        forwardDist = Mathf.Max(forwardDist,frontOffset);

        float rectDepth = Mathf.Max(0f,totalDepth - halfWidth);
        float relForward = forwardDist - frontOffset;

        if(relForward <= rectDepth)
        {
            // rectangle region, just clamp lateral
            lateralOff=Mathf.Clamp(lateralOff,-halfWidth, halfWidth);
        }
        else
        {
            // cap region: project onto semicircle if outside
            float capDx  = relForward - rectDepth;
            float distSq= capDx * capDx + lateralOff * lateralOff;

            if (distSq > halfWidth * halfWidth)
            {

                float dist= Mathf.Sqrt(distSq);
                float scale= halfWidth / Mathf.Max(dist,0.001f);
                capDx      *= scale;
                lateralOff *= scale;

                // don't project behind the cap center
                if(capDx < 0f)
                {
                    capDx = 0f;
                    lateralOff =Mathf.Clamp(lateralOff, -halfWidth,halfWidth);

                }


            }

            relForward =rectDepth + capDx;
        }

        Vector3 result;
        result.x = goalPos.x + dirSign * (frontOffset + relForward);
        result.y =pos.y;
        result.z= goalPos.z + lateralOff;
        return result;
    }

    public void MoveAgent(ActionSegment<int> act)
    {
        // action space: (3, 3, 5) = forward/back, strafe, ball-action.
        //no rotation branch, agent auto-faces the attacking direction
        var forwardAxis = act[0];

        var rightAxis = act[1];
        var ballAction= act.Length > 2 ? act[2]: 0;

        //expose movement for the animation driver. Ball-action animations are
        // NOT triggered here on the raw attempt — each fires only when it actually
        //executes: Shoot in ShootBall, Pass in PassBall, Tackle on a successful
        // steal in TryIntercept. Hold -> Dribble via IsHoldingBall.
        animForward=forwardAxis;
        animRight =rightAxis;

        //world-aligned attacking dir: blue attacks +X, purple attacks -X
        var attackDir= (team == Team.Blue)? Vector3.right : Vector3.left;
        var strafeDir = Vector3.forward;  // Z is lateral

        var dirToGo=Vector3.zero;

        switch (forwardAxis)
        {
            case 1: dirToGo += attackDir  *  m_ForwardSpeed; break;
            case 2: dirToGo += attackDir  * -m_ForwardSpeed;break;
        }
        switch(rightAxis)
        {
            case 1: dirToGo += strafeDir *  m_LateralSpeed; break;
            case 2: dirToGo += strafeDir * -m_LateralSpeed;break;

        }

        agentRb.AddForce(dirToGo * m_SoccerSettings.agentRunSpeed,ForceMode.VelocityChange);

        // always face the opponent goal
        var faceDir= (team == Team.Blue)? Vector3.right : Vector3.left;
        transform.rotation= Quaternion.LookRotation(faceDir);

        switch(ballAction)
        {
            case 1: TryHoldBall();break;
            case 2: ShootBall();break;
            case 3: PassBall(); break;
            case 4: TryIntercept(); break;
        }
    }

    void TryHoldBall()
    {
        if(m_EnvController == null)return;
        if (m_IsHoldingBall)return;
        if (m_HoldCooldown > 0)return;

        var currentHolder = m_EnvController.ballHolder;
        if (currentHolder != null) return;
        if (m_EnvController.ballFreeCooldown > 0) return;

        var dist = Vector3.Distance(transform.position,
                                    m_EnvController.ball.transform.position);

        if (dist > m_SoccerSettings.holdRadius)return;

        m_IsHoldingBall            = true;
        m_EnvController.ballHolder= this;
        m_EnvController.RecordTouch(this);// pickup counts as a touch for goal attribution
        m_PossessionProtect= m_SoccerSettings != null ? m_SoccerSettings.possessionProtectSteps : 60;

        // pass-completion reward: if most recent passer is a teammate (not me)
        // and the receive window hasn't expired, give them passReward
        var passer = m_EnvController.lastPasser;


        if(passer != null && passer != this && passer.team == team &&
            m_EnvController.lastPassStep >= 0 &&
            m_EnvController.CurrentStep - m_EnvController.lastPassStep
                <= m_SoccerSettings.passReceiveWindow)
        {
            passer.AddReward(m_SoccerSettings.passReward);

            //defenders get a bonus for distributing, so they learn intercept->pass not hold
            if (m_SoccerSettings.useRoleBasedShaping &&
                passer.position == Position.Defender)
                passer.AddReward(m_SoccerSettings.defenderPassBonus);

            if(m_SoccerSettings.useRoleBasedShaping)
            {
                var recvHalfWidth= m_EnvController.FieldHalfWidth;
                if (recvHalfWidth > 0f)
                {

                    var recvLocalX=m_EnvController.transform.InverseTransformPoint(transform.position).x;
                    float receiverAttackingX = (team == Team.Blue ? recvLocalX : -recvLocalX) / recvHalfWidth;
                    if (receiverAttackingX - m_EnvController.lastPassAttackingX
                        > m_SoccerSettings.progressivePassThreshold)
                        passer.AddReward(m_SoccerSettings.progressivePassBonus);
                }
            }

        }
    }

    public void ForceReleaseBall()
    {
        if(!m_IsHoldingBall)return;
        m_IsHoldingBall = false;
        m_HoldCooldown=k_HoldCooldownSteps;
        m_GoalieHoldTimer = 0;
        // hand the ball back to the physics engine before it gets kicked
        if (m_EnvController != null && m_EnvController.ballRb != null)
            m_EnvController.ballRb.isKinematic = false;
        if(m_EnvController != null && m_EnvController.ballHolder == this)
        {
            m_EnvController.ballHolder=null;
            // block pickups for a few physics steps so same-frame grabs can't skip intercept
            m_EnvController.ballFreeCooldown = 5;
        }
    }

    void ShootBall()
    {
        if(m_EnvController == null)return;

        //need to be holding to shoot
        if (!m_IsHoldingBall)
        {
            AddReward(m_SoccerSettings.invalidActionPenalty);
            return;

        }

        // d-zone gate: must be inside the shoot zone around the opponent goal.
        // matches the visualized shoot area, zone extends back into the field.
        var goalPos =m_EnvController.GetOpponentGoalPosition(team);
        float distToGoal = Vector3.Distance(transform.position, goalPos);
        float shootDirSign =(team == Team.Blue)? -1f : 1f;

        if (!IsInsideDZone(transform.position, goalPos, shootDirSign,
                           0f, m_SoccerSettings.shootMaxDistance,
                           m_SoccerSettings.shootZoneHalfWidth))
        {

            //heavier than the normal invalid penalty so they learn fast not to try
            AddReward(m_SoccerSettings.invalidActionPenalty * 5f);
            return;
        }

        ForceReleaseBall();

        //valid shot actually fired -> play the shoot animation
        animBall=2;animBallStamp=Time.frameCount;


        //shoot at opponent goal
        var shootDir = (new Vector3(goalPos.x, 0f, goalPos.z) -
                        new Vector3(m_EnvController.ball.transform.position.x, 0f,
                                    m_EnvController.ball.transform.position.z)).normalized;

        m_EnvController.RecordTouch(this);
        m_EnvController.lastShooter=this; // for shot-goal bonus
        m_EnvController.lastShotStep =m_EnvController.CurrentStep;
        m_EnvController.ballRb.linearVelocity = Vector3.zero;
        m_EnvController.ballRb.AddForce(shootDir * k_ShootPower,ForceMode.Force);
        // Debug.Log($"{name} SHOOT dist={distToGoal:0.0}");

        AddReward(m_SoccerSettings.shootReward);

        OnShot?.Invoke(this,m_EnvController.ball.transform.position,goalPos,distToGoal);

        if (m_SoccerSettings.useRoleBasedShaping)
        {
            AddReward(m_SoccerSettings.shotQualityBonusScale / Mathf.Max(3f, distToGoal));
        }
    }



    AgentSoccer FindPassTarget()
    {
        var teammates=m_EnvController.GetTeammates(this);
        AgentSoccer bestTarget = null;

        float       bestScore=float.MinValue;

        var rayOrigin = transform.position + Vector3.up * 0.5f;
        var fieldT = m_EnvController.transform;
        var halfWidth=m_EnvController.FieldHalfWidth;

        // passer's normalized attacking-X (-1 own goal, +1 opponent goal)
        float passerAtkX = 0f;
        if(halfWidth > 0f)
        {
            var passerLocal =fieldT.InverseTransformPoint(transform.position);
            passerAtkX = (team == Team.Blue ? passerLocal.x : -passerLocal.x) / halfWidth;
        }

        foreach (var tm in teammates)
        {
            // never pass to goalie
            if(tm.position == Position.Goalie)continue;

            var toTm= tm.transform.position - transform.position;
            toTm.y= 0f;
            var dist=toTm.magnitude;

            if(dist > m_SoccerSettings.passRayRange)continue;
            if (dist < 0.5f)continue; //too close, pointless

            //line of sight check
            var rayDir =(tm.transform.position + Vector3.up * 0.5f - rayOrigin).normalized;
            var hits    = Physics.RaycastAll(rayOrigin, rayDir, dist);
            var blocked =false;

            foreach(var hit in hits)
            {
                if (hit.collider.gameObject.CompareTag("ball")) continue;
                var hitAgent = hit.collider.GetComponentInParent<AgentSoccer>();
                if(hitAgent == this || hitAgent == tm) continue;
                blocked=true;


                break;
            }
            if(blocked) continue;

            //tactical scoring: forward progress, role priority, open space, distance penalty

            // 1. how much further up the field is the target?
            float targetAtkX= 0f;
            if(halfWidth > 0f)
            {
                var targetLocal = fieldT.InverseTransformPoint(tm.transform.position);
                targetAtkX=(team == Team.Blue ? targetLocal.x : -targetLocal.x)/ halfWidth;
            }
            float forwardProg = targetAtkX - passerAtkX;

            // 2. role: striker 1.0, mid 0.5, defender 0
            float rolePriority=0f;
            if (tm.position == Position.Striker)rolePriority=1f;
            else if (tm.position == Position.Midfielder)rolePriority = 0.5f;

            // 3. open space, distance to nearest opp normalized
            float minOppDist= float.MaxValue;
            foreach (var item in m_EnvController.AgentsList)
            {
                if(item.Agent.team == team) continue;
                float d =Vector3.Distance(tm.transform.position, item.Agent.transform.position);
                if (d < minOppDist) minOppDist= d;
            }
            float openSpace= Mathf.Clamp01(minOppDist / m_SoccerSettings.passOpenSpaceMaxDist);

            // 4. distance penalty, slight bias for shorter = safer
            float distNorm =dist / m_SoccerSettings.passRayRange;

            float score= m_SoccerSettings.passForwardWeight   * forwardProg
                        + m_SoccerSettings.passRoleWeight      * rolePriority
                        + m_SoccerSettings.passOpenSpaceWeight  * openSpace
                        - m_SoccerSettings.passDistanceWeight   * distNorm;

            if(score > bestScore) { bestScore= score;bestTarget=tm; }

        }
        // if (bestTarget != null) Debug.Log($"pass -> {bestTarget.name} score {bestScore:0.0}");
        return bestTarget;
    }

    void PassBall()
    {
        if (m_EnvController == null) return;

        if (!m_IsHoldingBall)
        {
            AddReward(m_SoccerSettings.invalidActionPenalty);
            return;
        }

        var target =FindPassTarget();

        if(target == null)
        {
            AddReward(m_SoccerSettings.invalidActionPenalty);
            return;
        }

        ForceReleaseBall();


        //valid pass actually fired -> play the pass animation
        animBall = 3; animBallStamp=Time.frameCount;

        var ballPos   = m_EnvController.ball.transform.position;
        var targetPos =target.transform.position;
        var toTarget=new Vector3(targetPos.x - ballPos.x, 0f, targetPos.z - ballPos.z);
        float dist = toTarget.magnitude;

        //lead pass: aim ahead of the receiver's velocity. agents don't rotate
        //so their velocity is their actual movement direction.
        var targetVel = target.agentRb.linearVelocity;
        targetVel.y=0f;
        float leadTime=dist / Mathf.Max(k_EstimatedBallSpeed,1f);
        Vector3 leadPos= targetPos + targetVel * leadTime * m_SoccerSettings.passLeadFactor;
        var delta= new Vector3(leadPos.x - ballPos.x,0f,leadPos.z - ballPos.z);
        float aimDist = delta.magnitude;
        var passDir=aimDist > 0.01f ? delta / aimDist : transform.forward;

        //distance-scaled force, short passes softer, long passes harder
        float distFactor=Mathf.Clamp(dist / Mathf.Max(m_SoccerSettings.passNormalDist, 1f),
                                        k_PassMinForceFactor,k_PassMaxForceFactor);
        float speed = k_PassPower * distFactor;

        m_EnvController.RecordTouch(this);
        // don't dead-stop the ball, let it keep some of the carrier's run so a
        // pass on the move leads with the player instead of lagging behind
        var carry = agentRb.linearVelocity;
        carry.y = 0f;
        m_EnvController.ballRb.linearVelocity = carry * k_PassCarryFactor;
        m_EnvController.ballRb.AddForce(passDir * speed, ForceMode.Force);

        m_EnvController.lastPasser       = this;
        m_EnvController.lastPassStep=m_EnvController.CurrentStep;

        m_EnvController.pendingPassPasser =this;
        m_EnvController.pendingPassTarget= target;

        if(m_SoccerSettings.useRoleBasedShaping)
        {
            var passHalfWidth = m_EnvController.FieldHalfWidth;
            if (passHalfWidth > 0f)
            {
                var passerLocalX = m_EnvController.transform.InverseTransformPoint(transform.position).x;
                m_EnvController.lastPassAttackingX =
                    (team == Team.Blue ? passerLocalX : -passerLocalX) / passHalfWidth;
            }
        }

        OnPassAttempt?.Invoke(this, target);
    }

    void TryIntercept()
    {
        if(m_EnvController == null)return;
        if(m_InterceptCooldown > 0)
        {
            AddReward(m_SoccerSettings.invalidActionPenalty);
            return;
        }
        //just got dispossessed by a tackle — can't immediately tackle back
        if(m_TackledCooldown > 0)
        {
            AddReward(m_SoccerSettings.invalidActionPenalty);
            return;
        }

        var holder = m_EnvController.ballHolder;

        // case 1: opponent holds the ball, tackle them
        if(holder != null && holder.team != team)
        {
            //can't steal from goalie
            if(holder.position == Position.Goalie)
            {
                AddReward(m_SoccerSettings.invalidActionPenalty);
                return;
            }


            //can't tackle a player who just won the ball (brief possession protection)
            if(holder.m_PossessionProtect > 0)
            {
                AddReward(m_SoccerSettings.invalidActionPenalty);
                return;
            }

            // distance check to the ball, not the holder
            var distToBall=Vector3.Distance(transform.position,
                                              m_EnvController.ball.transform.position);

            if(distToBall > m_SoccerSettings.interceptRadius)
            {
                AddReward(m_SoccerSettings.invalidActionPenalty);
                return;
            }

            holder.ForceReleaseBall();
            //the dispossessed player can't instantly tackle back
            holder.m_TackledCooldown = m_SoccerSettings != null ? m_SoccerSettings.tackleBackCooldownSteps : 90;

            //take possession right away. ForceReleaseBall sets cooldown=5
            //but we just proved proximity, so skip it (ball would sit there otherwise)
            m_EnvController.ballFreeCooldown = 0;
            m_IsHoldingBall            = true;
            m_EnvController.ballHolder=this;
            m_EnvController.RecordTouch(this); //tackle/intercept counts as a touch
            m_PossessionProtect= m_SoccerSettings != null ? m_SoccerSettings.possessionProtectSteps : 60;

            m_InterceptCooldown = InterceptCooldownForRole();

            // successful steal -> play the tackle/intercept animation
            animBall= 4; animBallStamp=Time.frameCount;

            AddReward(m_SoccerSettings.interceptReward * InterceptMultiplierForRole());
            OnIntercept?.Invoke(this, holder);

            if (m_SoccerSettings.useRoleBasedShaping)
            {
                holder.AddReward(m_SoccerSettings.turnoverPenalty);


                if (position == Position.Defender)
                {
                    var fieldT= m_EnvController.transform;
                    var halfWidth = m_EnvController.FieldHalfWidth;
                    if(halfWidth > 0f)
                    {

                        var localX=fieldT.InverseTransformPoint(transform.position).x;
                        float atkX =(team == Team.Blue ? localX : -localX)/ halfWidth;
                        if (atkX < 0f)
                            AddReward(m_SoccerSettings.defenderInterceptZoneBonus);
                    }
                }
            }

            //goalie save: intercept while ball is in own third
            if(position == Position.Goalie)
            {
                var fieldT=m_EnvController.transform;
                var halfWidth =m_EnvController.FieldHalfWidth;
                if(halfWidth > 0f)
                {
                    var localBallX=fieldT.InverseTransformPoint(
                                             m_EnvController.ball.transform.position).x;
                    var attackingBallX= (team == Team.Blue ? localBallX : -localBallX) / halfWidth;
                    if (attackingBallX < -m_SoccerSettings.attackingThirdX)
                    {
                        AddReward(m_SoccerSettings.saveReward);
                        OnSave?.Invoke(this);
                        var shootingTeam = team == Team.Blue ? Team.Purple : Team.Blue;
                        m_EnvController.AddTeamGroupReward(shootingTeam,
                                                           m_SoccerSettings.shotOnGoalReward);
                    }
                }

            }
            return;
        }

        // no target (ball is free -> auto-pickup handles it, or teammate has it)
        AddReward(m_SoccerSettings.invalidActionPenalty);

    }


    int InterceptCooldownForRole()
    {
        switch (position)
        {
            case Position.Defender:   return k_InterceptCooldown_Defender;
            case Position.Striker:    return k_InterceptCooldown_Striker;
            default:                  return k_InterceptCooldown_Midfielder;
        }


    }

    float InterceptMultiplierForRole()
    {


        switch (position)
        {
            case Position.Defender:   return m_SoccerSettings.defenderInterceptMultiplier;
            case Position.Goalie:     return m_SoccerSettings.goalieInterceptMultiplier;
            case Position.Striker:    return m_SoccerSettings.strikerInterceptMultiplier;
            case Position.Midfielder: return m_SoccerSettings.midfielderInterceptMultiplier;
            default:                  return 1.0f;
        }
    }

    // role shaping

    void ApplyRoleShaping()
    {

        if (m_EnvController == null || m_SoccerSettings == null) return;

        var fieldT= m_EnvController.transform;
        var halfWidth =m_EnvController.FieldHalfWidth;
        if(halfWidth <= 0f)return;

        var localPos= fieldT.InverseTransformPoint(transform.position);
        var ballLocalPos=fieldT.InverseTransformPoint(m_EnvController.ball.transform.position);
        float attackingX=(team == Team.Blue ? localPos.x : -localPos.x)/ halfWidth;
        float ballAttackingX= (team == Team.Blue ? ballLocalPos.x : -ballLocalPos.x) / halfWidth;

        var   ballHolder=m_EnvController.ballHolder;
        bool  hasBall= ballHolder == this;
        bool  teamHasBall =ballHolder != null && ballHolder.team == team;
        bool  oppHasBall=ballHolder != null && ballHolder.team != team;


        float ballDist= Vector3.Distance(transform.position,
                                             m_EnvController.ball.transform.position);
        float k = Mathf.Max(0f,m_SoccerSettings.shapingMultiplier);

        switch(position)
        {
            case Position.Striker:
            case Position.Midfielder:
                ApplyStrikerShaping(k,attackingX, ballAttackingX, ballDist,
                                    hasBall,teamHasBall,oppHasBall);
                break;
            case Position.Defender:
                ApplyDefenderShaping(k,attackingX, ballAttackingX,ballDist,
                                     hasBall, teamHasBall);
                break;
            case Position.Goalie:
                ApplyGoalieShaping(k, ballAttackingX);
                break;

        }

        ApplyCarrierShaping(k,ballAttackingX,hasBall, ballLocalPos,halfWidth);
        ApplyTeamShaping(k, ballAttackingX, teamHasBall);
        ApplyWallHugPenalty(k,halfWidth, m_EnvController.FieldHalfLength);
        ApplyWallStuckPenalty(k,halfWidth,m_EnvController.FieldHalfLength,ballDist);
    }

    // striker

    void ApplyStrikerShaping(float k,float attackingX,float ballAttackingX,
                              float ballDist,bool hasBall,bool teamHasBall,bool oppHasBall)
    {
        // Ball approach: chase free/opponent ball ONLY when it's in our
        // attacking half (or right at midfield). Strikers must NEVER be
        // pulled into deep own half to chase a ball — that's the defenders'
        // job. Previously this was gated by `useRoleBasedShaping ||
        // ballAttackingX > 0` which short-circuited to "always" and was the
        //single biggest reason strikers ended up crowding the ball in own
        //half.
        bool strikerApproachZone=ballAttackingX > -0.2f;
        if (!hasBall && !teamHasBall && strikerApproachZone)
            AddReward(k * m_SoccerSettings.ballApproachScale / Mathf.Max(1f, ballDist));

        if(!m_SoccerSettings.useRoleBasedShaping) return;

        //Off-ball run: reward being ahead of ball when teammate has it
        if(!hasBall && teamHasBall && attackingX > ballAttackingX && attackingX > 0f)
            AddReward(k * m_SoccerSettings.strikerOffBallRunScale);

        // Pressing: close distance to opponent ball carrier in their half
        if (!hasBall && oppHasBall && ballAttackingX > 0f)
            AddReward(k * m_SoccerSettings.strikerPressingScale / Mathf.Max(1f,ballDist));

        // Striker retreat penalty: mirror of defenderAdvancePenaltyScale.
        // Strikers in deep own half (attackingX < -0.3) are out of position
        //and should be punished for retreating to chase the ball.
        if (attackingX < -0.3f)
            AddReward(-k * m_SoccerSettings.strikerRetreatPenaltyScale * 3f);
        else if(attackingX < 0f)
            AddReward(-k * m_SoccerSettings.strikerRetreatPenaltyScale);

        // Striker spread: GRADED triangular peak at strikerSpreadMinDist
        // (treated as the IDEAL Z-separation, not a binary threshold).
        //Zero at zDist=0 and at zDist >= 2*ideal — stops strikers drifting
        // to opposite Z walls under a flat-topped binary spread reward.
        float idealZ = m_SoccerSettings.strikerSpreadMinDist;
        foreach (var item in m_EnvController.AgentsList)
        {
            if(item.Agent == this || item.Agent.team != team) continue;
            if (item.Agent.position != Position.Striker)continue;
            if (GetInstanceID()> item.Agent.GetInstanceID()) continue;

            float zDist = Mathf.Abs(transform.position.z - item.Agent.transform.position.z);
            float proximity =Mathf.Max(0f, 1f - Mathf.Abs(zDist - idealZ)/ Mathf.Max(idealZ, 1f));
            AddReward(k * m_SoccerSettings.strikerSpreadScale * proximity);
        }

        //attacking-formation anchor: reward the striker for being on / near
        // its home point whenever there is no reason to chase (team has ball
        // OR opp/free ball is in OUR half — striker is not the one who should
        //collect it). Graded 1/dHome so there is a gradient from anywhere.
        //Critically, this now ALSO fires when opp has the ball in our half:
        //gives strikers a positive pull to stay upfield instead of dropping
        // back to chase what should be the defender's problem.
        bool strikerHoldHome = !hasBall &&(teamHasBall || ballAttackingX < 0f);
        if (strikerHoldHome)
        {
            Vector3 home=GetFormationHomeWorld();
            float dHome =Vector3.Distance(transform.position,home);
            AddReward(k * m_SoccerSettings.strikerHomePositionScale / Mathf.Max(1f, dHome));
        }
    }

    // defender

    void ApplyDefenderShaping(float k, float attackingX,float ballAttackingX,
                               float ballDist,bool hasBall, bool teamHasBall)
    {
        //Ball approach in own half - always active, aggressive
        if(!hasBall && ballAttackingX < 0f)
            AddReward(k * m_SoccerSettings.defenderApproachScale / Mathf.Max(1f, ballDist));

        if (!m_SoccerSettings.useRoleBasedShaping) return;

        //Stay-back / advance: tiered both ways so the penalty for being in
        // opp half is no longer a flat −0.00030 (which other rewards could
        //cancel out — the main reason defenders crowded the ball in opp
        //half). The deeper into opp half, the harder the punishment.
        if (attackingX < -0.3f)
            AddReward(k * m_SoccerSettings.defenderStayBackScale * 3f);

        else if (attackingX < 0f)
            AddReward(k * m_SoccerSettings.defenderStayBackScale);
        else if(attackingX < 0.3f)
            AddReward(-k * m_SoccerSettings.defenderAdvancePenaltyScale);
        else
            AddReward(-k * m_SoccerSettings.defenderAdvancePenaltyScale * 3f);

        //be between ball and own goal
        if (attackingX < ballAttackingX && attackingX < 0f)
            AddReward(k * m_SoccerSettings.defenderGoalsideScale);

        // close down opp carrier in our half
        if (!hasBall && ballAttackingX < 0f &&
            m_EnvController.ballHolder != null && m_EnvController.ballHolder.team != team)
        {
            AddReward(k * m_SoccerSettings.defenderCloseDownScale / Mathf.Max(1f, ballDist));
        }

        // mark nearest opp striker - only when defender is in our own half.
        //Previously this fired anywhere, which gave defenders a +0.00025/step
        //pull to follow opp strikers into opp territory and was the main
        // reason defenders crowded the ball on the opp half.
        if (!hasBall && attackingX < 0f)
        {
            float closestStrikerDist = float.MaxValue;
            foreach(var item in m_EnvController.AgentsList)
            {
                if (item.Agent.team == team) continue;
                if(item.Agent.position != Position.Striker)continue;
                float d=Vector3.Distance(transform.position, item.Agent.transform.position);
                if(d < closestStrikerDist) closestStrikerDist=d;
            }
            if (closestStrikerDist <= m_SoccerSettings.defenderMarkingRadius)
                AddReward(k * m_SoccerSettings.defenderMarkingScale);
        }

        // defenders should intercept and pass, not hold
        if (hasBall)
            AddReward(-k * m_SoccerSettings.defenderCarryDangerScale);


        // stay aligned with the other defender (back line)
        foreach(var item in m_EnvController.AgentsList)
        {
            if (item.Agent == this || item.Agent.team != team) continue;
            if (item.Agent.position != Position.Defender)continue;
            if (GetInstanceID() > item.Agent.GetInstanceID()) continue;

            float xDiff =Mathf.Abs(transform.position.x - item.Agent.transform.position.x);

            if (xDiff <= m_SoccerSettings.defenderLineMaxDiff)
                AddReward(k * m_SoccerSettings.defenderLineScale);
        }

        // stay near our goalie so they can pass out when ball is in our half
        if(!hasBall && ballAttackingX < 0f)
        {
            foreach (var item in m_EnvController.AgentsList)
            {
                if(item.Agent.team != team || item.Agent.position != Position.Goalie)continue;
                float distToGoalie=Vector3.Distance(transform.position,item.Agent.transform.position);

                if (distToGoalie <= m_SoccerSettings.defenderGoalieProximityRadius)
                    AddReward(k * m_SoccerSettings.defenderGoalieProximityScale);
                break;
            }
        }

        //formation anchor: reward staying on / near the defender's home
        // point whenever there's no immediate threat to defend, i.e. ball is
        // in opp half OR our team has possession (the defender shouldn't
        //drift forward to follow the carrier). Graded scale/dist so there
        // is a gradient from anywhere — stops the corner drift under marking
        //and the "follow the carrier into opp half" drift under possession.
        if (!hasBall && (ballAttackingX > 0f || teamHasBall))
        {
            Vector3 home=GetFormationHomeWorld();
            float dHome=Vector3.Distance(transform.position, home);
            AddReward(k * m_SoccerSettings.defenderHoldPositionScale / Mathf.Max(1f,dHome));
        }

        // bidirectional support while OUR goalie holds the ball — the defender
        //is rewarded for being close to BOTH the goalie AND the own goal
        //(reward = scale * (1/distToGoalie + 1/distToOwnGoal)). Pulls
        //defenders into their own box to provide a passing outlet + cover.
        if(!hasBall && m_EnvController.ballHolder != null
            && m_EnvController.ballHolder.team == team
            && m_EnvController.ballHolder.position == Position.Goalie)
        {
            float dGk=Vector3.Distance(transform.position,
                                         m_EnvController.ballHolder.transform.position);
            Vector3 ownGoal=m_EnvController.GetOwnGoalPosition(team);
            float dGoal =Vector3.Distance(transform.position,ownGoal);
            AddReward(k * m_SoccerSettings.defenderWithGkWhenHeldScale *
                      (1f / Mathf.Max(1f, dGk) + 1f / Mathf.Max(1f,dGoal)));
        }
    }

    //formation home

    // Public so SoccerEnvController.ResetScene can spawn agents directly at
    //the same anchor point the reward shaping targets — no more "spawn
    // somewhere, then teleport the kickoff striker on top of the ball" snap.
    public Vector3 FormationHomeWorld => GetFormationHomeWorld();

    //World-space formation home point for this agent.
    //
    //X axis (depth toward goal): interpolated between the agent's OWN goal
    // and the OPP goal. xFrac=0 sits at own goal, xFrac=1 at opp goal.
    //Defenders at xFrac=0.20 are 20% from own goal (back line); strikers at
    //xFrac=0.80 are 80% downfield, just outside the shoot D-zone.
    //
    // CRITICAL: the goal-to-goal distance is the ACTUAL playable width,
    // NOT the agentSpawnXBounds (which is narrower than goal-to-goal — e.g.
    // ±12.5 spawn vs ±16.5 goals). Using spawn bounds would silently place
    // striker anchors at only ~45% of the way to the opp goal instead of 80%.
    // This matches marl_football's _compute_striker_homes() which uses
    // field_width (= goal-to-goal distance) directly.
    //
    // Z axis (lateral spread): defenders zFracs 0.15/0.85 (~70% lateral
    //spread), strikers 0.20/0.80 (~60%). The lateral bounds use
    //FieldHalfLength (= agentSpawnZBounds), which DOES match the field
    // walls in the standard ml-agents soccer prefabs.
    //
    // The FormationAnchorVisualizer places its markers at the same points so
    // the on-screen anchors match the actual reward gradient.
    Vector3 GetFormationHomeWorld()
    {
        if(m_EnvController == null)return transform.position;
        float halfLength=m_EnvController.FieldHalfLength;

        float xFrac = 0.5f;
        float zFracBase =0.5f;
        float zSpacing= 0f;
        if (position == Position.Defender) { xFrac = 0.20f; zFracBase = 0.15f; zSpacing = 0.70f; }
        else if(position == Position.Striker) {xFrac=0.80f;zFracBase =0.20f;zSpacing = 0.60f;}
        else return transform.position;   //goalies do not use a formation anchor



        int idx = SameRoleTeammateIndex();
        Vector3 ownGoal = m_EnvController.GetOwnGoalPosition(team);
        Vector3 oppGoal=m_EnvController.GetOpponentGoalPosition(team);

        // X = lerp from own goal to opp goal in world space
        float worldX = Mathf.Lerp(ownGoal.x, oppGoal.x, xFrac);

        //Z = lateral offset in the controller's local frame so the spread
        // is relative to the pitch centre regardless of where the prefab
        // sits in the world.
        float zFrac =Mathf.Min(0.93f,zFracBase + zSpacing * idx);
        float zLocal=-halfLength + zFrac * 2f * halfLength;
        float worldZ = m_EnvController.transform.TransformPoint(
                            new Vector3(0f,0f, zLocal)).z;

        // Y from the controller's transform, NOT the goal's — the goal posts
        // sit slightly below the floor (y ≈ -0.25) which would distort the
        // dHome distance the reward uses.
        return new Vector3(worldX, m_EnvController.transform.position.y, worldZ);
    }

    // Stable per-agent index among same-role-same-team teammates, ordered by
    //InstanceID. 2 defenders -> {0, 1}; 2 strikers -> {0, 1}.
    int SameRoleTeammateIndex()
    {
        int idx= 0;
        if(m_EnvController == null)return 0;
        foreach(var item in m_EnvController.AgentsList)
        {
            if (item.Agent == null || item.Agent == this)continue;
            if(item.Agent.team != team) continue;
            if (item.Agent.position != position) continue;
            if(item.Agent.GetInstanceID() < GetInstanceID())idx++;

        }
        return idx;
    }

    // goalie

    void ApplyGoalieShaping(float k, float ballAttackingX)
    {
        // align with ball when it's in our third
        if(ballAttackingX < -m_SoccerSettings.attackingThirdX &&
            Mathf.Abs(transform.position.z - m_EnvController.ball.transform.position.z) <= 2f)
            AddReward(k * m_SoccerSettings.goalieAlignScale);

        if(!m_SoccerSettings.useRoleBasedShaping)return;

        //penalize holding so goalie distributes quickly
        if (m_IsHoldingBall)
            AddReward(-k * m_SoccerSettings.goalieHoldPenaltyScale);

    }

    //carrier (any role with ball)

    void ApplyCarrierShaping(float k, float ballAttackingX,bool hasBall,
                              Vector3 ballLocalPos, float halfWidth)
    {
        if (hasBall && m_PrevAttackingBallXValid)
        {
            float forwardDelta= ballAttackingX - m_PrevAttackingBallX;
            if (forwardDelta > 0f)
            {
                float dribble = m_SoccerSettings.dribbleForwardScale * forwardDelta;
                float cap = m_SoccerSettings.dribbleForwardScale * 2f;
                AddReward(k * Mathf.Min(dribble,cap));

            }
            else if(forwardDelta < 0f &&
                     (position == Position.Striker || position == Position.Midfielder))
            {
                // strikers get 3x penalty for retreat vs forward reward, so it's never worth it
                float retreat=m_SoccerSettings.dribbleForwardScale * 3f *(-forwardDelta);
                float cap     = m_SoccerSettings.dribbleForwardScale * 6f;

                AddReward(-k * Mathf.Min(retreat,cap));
            }
        }
        m_PrevAttackingBallX      = ballAttackingX;
        m_PrevAttackingBallXValid = true;

        // possession is good
        if (hasBall)
            AddReward(k * m_SoccerSettings.ballCarryRewardScale);

        // closer to goal while carrying = more reward (striker/mid only), but only
        //DOWN TO shooting range. Clamping the denominator at shootMaxDistance means
        //dribbling deeper than shoot range earns nothing extra, so the agent shoots
        // instead of walking the ball into the net.
        if(hasBall && (position == Position.Striker || position == Position.Midfielder)
            && m_EnvController != null)
        {
            float distToGoal =Vector3.Distance(transform.position,
                                                m_EnvController.GetOpponentGoalPosition(team));
            float approachDen=Mathf.Max(m_SoccerSettings.shootMaxDistance,distToGoal);
            AddReward(k * m_SoccerSettings.carrierGoalApproachScale / approachDen);
        }

        if(hasBall)
        {
            var halfLength=m_EnvController.FieldHalfLength;
            if(halfLength > 0f)
            {
                float normBallX= Mathf.Abs(ballLocalPos.x)/ halfWidth;
                float normBallZ = Mathf.Abs(ballLocalPos.z) / halfLength;
                if(normBallX > m_SoccerSettings.cornerXThreshold &&
                    normBallZ > m_SoccerSettings.cornerZThreshold)
                {
                    AddReward(-m_SoccerSettings.cornerHoldPenaltyScale);
                }
            }
        }
    }

    // team-wide

    void ApplyTeamShaping(float k,float ballAttackingX, bool teamHasBall)
    {
        foreach(var item in m_EnvController.AgentsList)
        {
            if(item.Agent == this || item.Agent.team != team) continue;
            if (GetInstanceID() > item.Agent.GetInstanceID()) continue;

            float d =Vector3.Distance(transform.position, item.Agent.transform.position);
            if (d >= m_SoccerSettings.formationMinDist && d <= m_SoccerSettings.formationMaxDist)
                AddReward(k * m_SoccerSettings.formationSpacingRewardScale);
        }

        if (teamHasBall && ballAttackingX > m_SoccerSettings.attackingThirdX)
            AddReward(k * m_SoccerSettings.territorialPossessionScale);


    }

    //wall-hug penalty (agent too close to any field boundary)

    void ApplyWallHugPenalty(float k, float halfWidth,float halfLength)
    {
        // goalies exempt, they play near the back wall in their d-zone
        if (position == Position.Goalie) return;
        if(halfWidth <= 0f || halfLength <= 0f) return;

        var localPos = m_EnvController.transform.InverseTransformPoint(transform.position);

        float distToWallX=halfWidth  - Mathf.Abs(localPos.x);
        float distToWallZ= halfLength - Mathf.Abs(localPos.z);
        float distToNearestWall = Mathf.Min(distToWallX,distToWallZ);

        float radius=m_SoccerSettings.wallHugRadius;
        if (distToNearestWall >= radius)return;

        // 1.0 at the wall, 0.0 at radius edge
        float proximity=1f - Mathf.Clamp01(distToNearestWall / radius);
        AddReward(-k * m_SoccerSettings.wallHugPenaltyScale * proximity);
    }

    //wall-stuck ball penalty

    void ApplyWallStuckPenalty(float k,float halfWidth,float halfLength, float ballDist)
    {
        //is ball near any wall?
        var fieldT    = m_EnvController.transform;
        var ballLocal=fieldT.InverseTransformPoint(m_EnvController.ball.transform.position);
        float normBallX =Mathf.Abs(ballLocal.x)/ Mathf.Max(halfWidth,0.1f);
        float normBallZ = Mathf.Abs(ballLocal.z) / Mathf.Max(halfLength, 0.1f);

        bool nearWall= normBallX > m_SoccerSettings.wallProximityThreshold ||
                        normBallZ > m_SoccerSettings.wallProximityThreshold;
        if(!nearWall) return;

        //holding ball against wall = exploit, heavier penalty
        if(m_IsHoldingBall)
        {
            AddReward(-k * m_SoccerSettings.ballNearWallPenaltyScale * 2f);
            return;
        }

        //ball free + slow + I'm near it = I'm causing the stall
        if(m_EnvController.ballHolder != null) return;

        float ballSpeed =m_EnvController.ballRb.linearVelocity.magnitude;
        if (ballSpeed > m_SoccerSettings.wallStuckSpeedThreshold)return;

        if(ballDist > m_SoccerSettings.holdRadius * 3f)return;



        AddReward(-k * m_SoccerSettings.ballNearWallPenaltyScale);
    }

    //ml-agents callbacks

    public override void CollectObservations(VectorSensor sensor)
    {
        // pick obs mode from VectorObservationSize:
        //  >=34 -> full state vector (rays off)
        //   else -> compact egocentric obs (rays on)
        if (m_BehaviorParameters != null &&
            m_BehaviorParameters.BrainParameters.VectorObservationSize >= k_FullObsBase + 8)
        {
            CollectFullObservations(sensor);
            return;


        }

        //compact PO obs (20): self(7) + game-state(5) + goals(4) + cooldowns(4).
        //Ball position/velocity and ALL other agents are intentionally left to
        // the ray sensors; only self-localisation, possession flags, goal
        // bearings and internal timers go in the vector. These blocks mirror
        // CollectFullObservations exactly so FO and PO share the same layout.
        if (m_EnvController == null || m_SoccerSettings == null)
        {
            for(int i=0;i < k_CompactObs; i++)sensor.AddObservation(0f);
            return;
        }

        var fieldT=m_EnvController.transform;
        float halfW =Mathf.Max(m_EnvController.FieldHalfWidth,1f);
        float halfL=Mathf.Max(m_EnvController.FieldHalfLength, 1f);
        float sign=(team == Team.Blue) ? 1f : -1f;

        // self (7)
        var myLocal= fieldT.InverseTransformPoint(transform.position);
        float myAtk= sign * myLocal.x / halfW;
        float myLat =myLocal.z / halfL;
        sensor.AddObservation(myAtk);
        sensor.AddObservation(myLat);
        sensor.AddObservation(sign * agentRb.linearVelocity.x * k_VelNorm);
        sensor.AddObservation(agentRb.linearVelocity.z * k_VelNorm);
        sensor.AddObservation(position == Position.Striker  ? 1f : 0f);
        sensor.AddObservation(position == Position.Defender ? 1f : 0f);
        sensor.AddObservation(position == Position.Goalie   ? 1f : 0f);

        // game state (5)
        var  holder=m_EnvController.ballHolder;
        bool hasBall =holder == this;
        var  oppGoalPos=m_EnvController.GetOpponentGoalPosition(team);
        float shootDirSign = (team == Team.Blue) ? -1f : 1f;
        bool canShoot= hasBall && IsInsideDZone(
                            transform.position,oppGoalPos,shootDirSign,
                            0f,m_SoccerSettings.shootMaxDistance,
                            m_SoccerSettings.shootZoneHalfWidth);
        sensor.AddObservation(hasBall ? 1f : 0f);
        sensor.AddObservation(holder != null && holder.team == team ? 1f : 0f);
        sensor.AddObservation(canShoot ? 1f : 0f);
        sensor.AddObservation(holder == null ? 1f : 0f);
        sensor.AddObservation(holder != null && holder.team != team ? 1f : 0f);

        // goals (4) - relative bearings
        var ownGoalPos= m_EnvController.GetOwnGoalPosition(team);
        var ownGL= fieldT.InverseTransformPoint(ownGoalPos);
        var oppGL =fieldT.InverseTransformPoint(oppGoalPos);
        sensor.AddObservation(sign * ownGL.x / halfW - myAtk);
        sensor.AddObservation(ownGL.z / halfL - myLat);
        sensor.AddObservation(sign * oppGL.x / halfW - myAtk);
        sensor.AddObservation(oppGL.z / halfL - myLat);

        // cooldowns & time (4)
        sensor.AddObservation(Mathf.Clamp01(
            m_InterceptCooldown / (float)k_InterceptCooldown_Striker));
        sensor.AddObservation(Mathf.Clamp01(
            m_HoldCooldown /(float)k_HoldCooldownSteps));
        sensor.AddObservation(
            position == Position.Goalie && m_IsHoldingBall
                ? Mathf.Clamp01(m_GoalieHoldTimer /
                      Mathf.Max(m_SoccerSettings.goalieMaxHoldSteps,1f))
                : 0f);
        sensor.AddObservation(
            m_EnvController.MaxEnvironmentSteps > 0
                ? 1f -(float)m_EnvController.CurrentStep /
                        m_EnvController.MaxEnvironmentSteps
                : 0f);
    }

    //full-obs vector. size = 26 + (2*teamSize - 1)*8.  2v2 -> 50, 5v5 -> 98.
    // all positions are team-oriented so the same net works for blue+purple via self-play.
    // atkX: -1 own goal, +1 opp goal,  latZ: -1/+1 side walls
    // teammates/opps are sorted by role (goalie, defender, mid, striker) then by instanceID.
    // layout: self 7, ball 6, game 5, goals 4, cooldowns 4, then (team-1) + team agents x 8.
    void CollectFullObservations(VectorSensor sensor)
    {
        int obsSize = m_BehaviorParameters.BrainParameters.VectorObservationSize;
        if(m_EnvController == null || m_SoccerSettings == null)
        {
            for (int i= 0; i < obsSize; i++) sensor.AddObservation(0f);
            return;
        }

        // figure out per-team slots from obs size: obsSize = 26 + (teamSlots*2 - 1) * 8
        int totalAgentSlots =(obsSize - k_FullObsBase)/ 8;
        int perTeam = (totalAgentSlots + 1) / 2;
        int teammateSlots= perTeam - 1;
        int opponentSlots =perTeam;



        var fieldT =m_EnvController.transform;
        float halfW = Mathf.Max(m_EnvController.FieldHalfWidth, 1f);


        float halfL=Mathf.Max(m_EnvController.FieldHalfLength,1f);


        float sign = (team == Team.Blue) ? 1f : -1f;

        //self (7)
        var myLocal=fieldT.InverseTransformPoint(transform.position);
        float myAtk=sign * myLocal.x / halfW;
        float myLat =myLocal.z / halfL;

        sensor.AddObservation(myAtk);
        sensor.AddObservation(myLat);
        sensor.AddObservation(sign * agentRb.linearVelocity.x * k_VelNorm);
        sensor.AddObservation(agentRb.linearVelocity.z * k_VelNorm);
        sensor.AddObservation(position == Position.Striker  ? 1f : 0f);
        sensor.AddObservation(position == Position.Defender ? 1f : 0f);
        sensor.AddObservation(position == Position.Goalie   ? 1f : 0f);

        // ball (6)
        var ballLocal =fieldT.InverseTransformPoint(
                            m_EnvController.ball.transform.position);
        float ballAtk =sign * ballLocal.x / halfW;
        float ballLat=ballLocal.z / halfL;
        var ballVel =m_EnvController.ballRb.linearVelocity;


        sensor.AddObservation(ballAtk - myAtk);//relative
        sensor.AddObservation(ballLat - myLat);
        sensor.AddObservation(sign * ballVel.x * k_VelNorm); //velocity
        sensor.AddObservation(ballVel.z * k_VelNorm);
        sensor.AddObservation(ballAtk); //absolute
        sensor.AddObservation(ballLat);

        // game state (5)
        var  holder  = m_EnvController.ballHolder;
        bool hasBall = holder == this;

        sensor.AddObservation(hasBall ? 1f : 0f);
        sensor.AddObservation(holder != null && holder.team == team ? 1f : 0f);

        var   oppGoalPos =m_EnvController.GetOpponentGoalPosition(team);
        float shootDirSign= (team == Team.Blue)? -1f : 1f;

        bool  canShoot = hasBall && IsInsideDZone(
                                 transform.position,oppGoalPos,shootDirSign,
                                 0f,m_SoccerSettings.shootMaxDistance,
                                 m_SoccerSettings.shootZoneHalfWidth);
        sensor.AddObservation(canShoot ? 1f : 0f);
        sensor.AddObservation(holder == null ? 1f : 0f);
        sensor.AddObservation(holder != null && holder.team != team ? 1f : 0f);

        //goals (4)
        var ownGoalPos=m_EnvController.GetOwnGoalPosition(team);
        var ownGL = fieldT.InverseTransformPoint(ownGoalPos);
        var oppGL=fieldT.InverseTransformPoint(oppGoalPos);
        sensor.AddObservation(sign * ownGL.x / halfW - myAtk);
        sensor.AddObservation(ownGL.z / halfL - myLat);
        sensor.AddObservation(sign * oppGL.x / halfW - myAtk);
        sensor.AddObservation(oppGL.z / halfL - myLat);

        // cooldowns & time (4)
        sensor.AddObservation(Mathf.Clamp01(
            m_InterceptCooldown / (float)k_InterceptCooldown_Striker));
        sensor.AddObservation(Mathf.Clamp01(
            m_HoldCooldown /(float)k_HoldCooldownSteps));
        sensor.AddObservation(
            position == Position.Goalie && m_IsHoldingBall
                ? Mathf.Clamp01(m_GoalieHoldTimer /
                      Mathf.Max(m_SoccerSettings.goalieMaxHoldSteps, 1f))
                : 0f);
        sensor.AddObservation(
            m_EnvController.MaxEnvironmentSteps > 0
                ? 1f -(float)m_EnvController.CurrentStep /
                        m_EnvController.MaxEnvironmentSteps
                : 0f);

        // teammates
        PopulateSortBuffer(team,excludeSelf: true);
        for(int i = 0;i < teammateSlots;i++)
        {
            if(i < m_SortBuffer.Count)
                EmitAgentObs(sensor, m_SortBuffer[i],fieldT, halfW, halfL,
                             sign, myAtk, myLat);
            else
                EmitZeroAgentObs(sensor);
        }

        // opponents
        var oppTeam = (team == Team.Blue) ? Team.Purple : Team.Blue;

        PopulateSortBuffer(oppTeam,excludeSelf: false);
        for(int i =0; i < opponentSlots;i++)
        {
            if(i < m_SortBuffer.Count)
                EmitAgentObs(sensor, m_SortBuffer[i], fieldT, halfW, halfL,
                             sign,myAtk,myLat);
            else
                EmitZeroAgentObs(sensor);
        }

    }

    void EmitAgentObs(VectorSensor sensor, AgentSoccer agent,Transform fieldT,
                       float halfW, float halfL, float sign,
                       float myAtk,float myLat)
    {
        var lp=fieldT.InverseTransformPoint(agent.transform.position);
        sensor.AddObservation(sign * lp.x / halfW - myAtk);// relative atkX
        sensor.AddObservation(lp.z / halfL - myLat); // relative latZ

        var vel= agent.agentRb != null ? agent.agentRb.linearVelocity : Vector3.zero;
        sensor.AddObservation(sign * vel.x * k_VelNorm);
        sensor.AddObservation(vel.z * k_VelNorm);
        sensor.AddObservation(agent.position == Position.Striker  ? 1f : 0f);


        sensor.AddObservation(agent.position == Position.Defender ? 1f : 0f);
        sensor.AddObservation(agent.position == Position.Goalie   ? 1f : 0f);
        sensor.AddObservation(m_EnvController.ballHolder == agent ? 1f : 0f);
    }

    static void EmitZeroAgentObs(VectorSensor sensor)
    {


        for(int i= 0; i < 8;i++)sensor.AddObservation(0f);
    }

    void PopulateSortBuffer(Team t, bool excludeSelf)
    {
        m_SortBuffer.Clear();
        foreach(var item in m_EnvController.AgentsList)
        {
            if (item.Agent.team != t) continue;
            if (excludeSelf && item.Agent == this)continue;
            m_SortBuffer.Add(item.Agent);
        }
        m_SortBuffer.Sort((a,b) =>
        {
            int ra= RoleSortKey(a.position);
            int rb=RoleSortKey(b.position);
            if(ra != rb)return ra.CompareTo(rb);
            return a.GetInstanceID().CompareTo(b.GetInstanceID());
        });
    }

    static int RoleSortKey(Position p)=> p switch
    {
        Position.Goalie     => 0,
        Position.Defender   => 1,
        Position.Midfielder => 2,
        Position.Striker    => 3,
        _                   => 4
    };

    //action mask for goalie so the network never picks moves that leave the d-zone.
    // saves burning steps on the hard-clamp penalty during training.
    public override void WriteDiscreteActionMask(IDiscreteActionMask actionMask)
    {
        if (position != Position.Goalie || m_EnvController == null || m_SoccerSettings == null)
            return;

        var goalPos=m_EnvController.GetOwnGoalPosition(team);
        var halfW =m_SoccerSettings.goalieZoneHalfWidth;
        var depth =m_SoccerSettings.goalieZoneDepth;
        var front   = m_SoccerSettings.goalieZoneFrontOffset;
        float dirSign = (team == Team.Blue) ? 1f : -1f;

        var pos = agentRb.position;
        float probe = 1.5f; //metres ahead to test

        //Blue attacks +X, Purple attacks −X
        var attackDir=(team == Team.Blue)? Vector3.right : Vector3.left;
        var strafeDir=Vector3.forward;

        //branch 0 act 1 = forward
        if(!IsInsideDZone(pos + attackDir * probe,goalPos,dirSign,front,depth,halfW))
            actionMask.SetActionEnabled(0,1,false);
        // branch 0 act 2 = backward
        if(!IsInsideDZone(pos - attackDir * probe,goalPos,dirSign,front,depth,halfW))
            actionMask.SetActionEnabled(0, 2, false);
        //branch 1 act 1 = strafe +Z
        if(!IsInsideDZone(pos + strafeDir * probe, goalPos, dirSign,front, depth,halfW))
            actionMask.SetActionEnabled(1, 1,false);
        // branch 1 act 2 = strafe -Z
        if(!IsInsideDZone(pos - strafeDir * probe,goalPos,dirSign,front,depth,halfW))
            actionMask.SetActionEnabled(1,2, false);

    }

    public override void OnActionReceived(ActionBuffers actionBuffers)
    {
        // AddReward(-m_Existential);   // had a small per-step time penalty, dropped it
        ApplyRoleShaping();
        MoveAgent(actionBuffers.DiscreteActions);
    }

    public override void Heuristic(in ActionBuffers actionsOut)
    {
        var d= actionsOut.DiscreteActions;
        d[0] = 0;d[1] =0;
        if (d.Length > 2)d[2]= 0;

        if(humanControlled)ReadHuman(d,humanDevice);
        else if (!MatchConfig.playYourself) ReadDefaultKeyboard(d); // editor/training testing only
        //In Play-Yourself, a non-human agent that lands on heuristic (e.g. missing model)
        //stays idle — it must never mirror the human's keys ("control all players").
    }

    // legacy WASD + Space/F/G/H — used when an agent runs heuristic outside Play-Yourself
    void ReadDefaultKeyboard(ActionSegment<int> d)
    {
        if(Input.GetKey(KeyCode.W))d[0]=1;
        if(Input.GetKey(KeyCode.S)) d[0] = 2;
        if(Input.GetKey(KeyCode.A))d[1] =1;
        if(Input.GetKey(KeyCode.D))d[1]=2;
        if (d.Length > 2)
        {
            if(Input.GetKey(KeyCode.Space))d[2]=1;
            else if (Input.GetKey(KeyCode.F))     d[2] = 2;
            else if(Input.GetKey(KeyCode.G))d[2]=3;
            else if (Input.GetKey(KeyCode.H))     d[2] = 4;
        }
    }

    //Play-Yourself control. Branch 2 mapping: 1=hold, 2=shoot, 3=pass, 4=tackle.
    void ReadHuman(ActionSegment<int> d, MatchConfig.HumanDevice dev)
    {
        Vector2 move = Vector2.zero;
        bool shoot=false, pass=false, tackle= false,hold=false;

        switch(dev)
        {
            case MatchConfig.HumanDevice.KeyboardWASD:
                move =new Vector2(K(KeyCode.D)- K(KeyCode.A), K(KeyCode.W)- K(KeyCode.S));
                shoot= Input.GetKey(KeyCode.Space);

                pass=Input.GetKey(KeyCode.E);
                tackle=Input.GetKey(KeyCode.Q);
                hold= Input.GetKey(KeyCode.LeftShift);
                break;
            case MatchConfig.HumanDevice.KeyboardArrows:
                move   = new Vector2(K(KeyCode.RightArrow) - K(KeyCode.LeftArrow), K(KeyCode.UpArrow) - K(KeyCode.DownArrow));
                shoot =Input.GetKey(KeyCode.RightShift);
                pass   = Input.GetKey(KeyCode.RightControl);

                tackle= Input.GetKey(KeyCode.Slash);
                hold   = Input.GetKey(KeyCode.Period);
                break;
            default: // Gamepad1..4
                int pad = (int)dev -(int)MatchConfig.HumanDevice.Gamepad1;
                GamepadReader.Read(pad,out move,out shoot, out pass, out tackle, out hold);
                break;
        }

        // Purple attacks -X so its first-person view is mirrored vs Blue — flip strafe to match
        if(team == Team.Purple)move.x= -move.x;



        if(move.y >  0.5f)d[0]=1;
        else if (move.y < -0.5f)d[0]=2;
        if(move.x < -0.5f) d[1]= 1;
        else if(move.x >  0.5f) d[1] =2;

        if(d.Length > 2)
        {
            if(shoot) d[2] =2;
            else if(pass) d[2]= 3;

            else if (tackle) d[2] = 4;
            else if (hold)d[2] =1;
        }
    }

    static float K(KeyCode k) => Input.GetKey(k) ? 1f : 0f;

    //Reads an Input System Gamepad by index via reflection so AgentSoccer keeps
    //no hard dependency on the Unity.InputSystem assembly. Buttons follow the
    // cheat-sheet: Shoot=A (south), Pass=X (west), Tackle=B (east), Hold=RT.
    static class GamepadReader
    {
        static System.Reflection.PropertyInfo s_All;
        static bool s_Init;

        static void Init()
        {
            if(s_Init) return;
            s_Init=true;
            var t =System.Type.GetType("UnityEngine.InputSystem.Gamepad, Unity.InputSystem");
            s_All = t?.GetProperty("all", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static);
        }

        public static void Read(int index,out Vector2 move, out bool shoot, out bool pass,out bool tackle,out bool hold)
        {
            move=Vector2.zero; shoot = pass =tackle= hold=false;
            try
            {
                var pad =Pad(index);
                if(pad == null)return;


                // FIFA-style layout: Pass=Cross/A, Shoot=Circle/B, Tackle=Square/X,
                // Hold/shield=L2, Switch=L1 (read separately in GamepadSwitch).
                move= Stick(pad,"leftStick");
                pass=Button(pad,"buttonSouth");
                shoot =Button(pad,"buttonEast");


                tackle = Button(pad, "buttonWest");
                hold=Axis(pad,"leftTrigger")> 0.5f;
            }
            catch{/* gamepad is optional — never break the match over input */ }
        }

        public static bool ReadButton(int index, string name)
        {
            try
            {
                var pad= Pad(index);
                return pad != null && Button(pad,name);
            }
            catch {return false;}
        }

        static object Pad(int index)
        {
            Init();
            if(s_All == null)return null;
            var all=s_All.GetValue(null)as System.Collections.IEnumerable;
            if(all == null)return null;

            int i = 0;
            foreach (var g in all) {if (i == index)return g; i++; }
            return null;
        }

        static object Ctrl(object pad, string name)=> pad.GetType().GetProperty(name)?.GetValue(pad);

        static Vector2 Stick(object pad, string name)
        {
            var c = Ctrl(pad, name); if (c == null) return Vector2.zero;
            var v=c.GetType().GetMethod("ReadValue",System.Type.EmptyTypes)?.Invoke(c, null);
            return v is Vector2 vec ? vec : Vector2.zero;
        }
        static bool Button(object pad, string name)
        {
            var c = Ctrl(pad, name);if(c == null) return false;
            var p= c.GetType().GetProperty("isPressed");
            return p != null && (bool)p.GetValue(c);
        }
        static float Axis(object pad, string name)
        {
            var c = Ctrl(pad,name); if(c == null)return 0f;
            var v=c.GetType().GetMethod("ReadValue",System.Type.EmptyTypes)?.Invoke(c,null);
            return v is float f ? f : 0f;
        }
    }

    //physics callbacks

    void OnCollisionEnter(Collision c)
    {

        if (c.gameObject.CompareTag("wall"))
            AddReward(m_SoccerSettings.wallCollisionPenalty);
    }

    public override void OnEpisodeBegin()
    {
        ForceReleaseBall();
        m_InterceptCooldown = 0;
        m_HoldCooldown = 0;
        m_TackledCooldown =0;
        m_PossessionProtect = 0;
        m_PrevAttackingBallXValid = false;
    }

    static Transform FindChildRecursive(Transform parent, string name)
    {
        foreach (Transform child in parent)
        {
            if (child.name == name)return child;
            var found = FindChildRecursive(child,name);
            if (found != null) return found;
        }
        return null;
    }
}
