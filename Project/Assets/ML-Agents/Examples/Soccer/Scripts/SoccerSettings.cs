using UnityEngine;
using Unity.InferenceEngine;

public class SoccerSettings : MonoBehaviour
{
    [Header("Team Models (optional)")]
    [Tooltip("Trained model to use for all Blue agents. " +
             "Leave empty to use whatever model is already set on each agent's BehaviorParameters.")]
    public ModelAsset blueTeamModel;


    [Tooltip("Trained model to use for all Purple agents. " +
             "Leave empty to use whatever model is already set on each agent's BehaviorParameters.")]
    public ModelAsset purpleTeamModel;

    [Header("Blue Per-Role Models (optional - override blue team model)")]
    [Tooltip("Model for Blue Goalie. Overrides blueTeamModel when set.")]
    public ModelAsset blueGoalieModel;
    [Tooltip("Model for Blue Defenders. Overrides blueTeamModel when set.")]
    public ModelAsset blueDefenderModel;

    [Tooltip("Model for Blue Strikers. Overrides blueTeamModel when set.")]
    public ModelAsset blueStrikerModel;

    [Header("Purple Per-Role Models (optional - override purple team model)")]
    [Tooltip("Model for Purple Goalie. Overrides purpleTeamModel when set.")]
    public ModelAsset purpleGoalieModel;

    [Tooltip("Model for Purple Defenders. Overrides purpleTeamModel when set.")]
    public ModelAsset purpleDefenderModel;
    [Tooltip("Model for Purple Strikers. Overrides purpleTeamModel when set.")]
    public ModelAsset purpleStrikerModel;

    public Material purpleMaterial;
    public Material blueMaterial;
    public bool randomizePlayersTeamForTraining = true;

    public float agentRunSpeed;

    // CURRICULUM
    [Header("Curriculum")]
    [Tooltip("Single multiplier applied to ALL continuous shaping signals " +
             "(approach gradients, formation reward, territorial possession, dribble, goalie alignment). " +
             "Sparse events (assist, intercept, shoot, pass, save) and terminal goal/concede are NOT scaled. " +
             "Recommended schedule: 1.0 → 0.5 (after ~500K) → 0.0 (after ~2M).")]
    public float shapingMultiplier=1.0f;


    [Tooltip("Enable role-based reward shaping (striker spread, defender marking, " +
             "goalie hold penalty, shot quality, progressive pass, defender concede penalty). " +
             "Leave OFF for the legacy SoccerTwos environment.")]
    public bool useRoleBasedShaping=false;

    //TERMINAL
    [Header("Terminal Rewards (group)")]
    [Tooltip("Base team reward for scoring a goal. AddGroupReward gives the FULL value to every teammate.")]
    public float goalReward=10.0f;

    [Tooltip("Team penalty when conceding a goal.")]
    public float concedePenalty =-10.0f;

    [Tooltip("Extra group reward for fast goals: scaled by remaining-time fraction.")]
    public float fastGoalBonusScale =2.0f;

    [Tooltip("Group penalty applied to BOTH teams when the episode times out without a goal.")]
    public float timeoutPenalty =-0.25f;

    // SPARSE INDIVIDUAL EVENTS
    [Header("Sparse Event Rewards")]
    [Tooltip("Individual reward to the passer when their teammate scores within assistStepWindow.")]
    public float assistReward= 2.0f;

    [Tooltip("Max physics steps between pass and goal for it to count as an assist.")]
    public int assistStepWindow=300;

    [Tooltip("Individual reward to the goalie for a save (intercept while ball is in own zone). " +
             "High value so saves are the goalie's most rewarding personal action.")]
    public float saveReward=3.0f;

    [Tooltip("Individual penalty to the goalie each time their team concedes. " +
             "Amplified so the goalie has a strong personal signal to prevent goals.")]
    public float goaliePersonalConcedePenalty = -2.0f;

    [Tooltip("Group reward given to the SHOOTING team when the goalie saves their shot " +
             "(intercepts in own third). Must be less than goalReward (10).")]
    public float shotOnGoalReward=1.0f;

    [Tooltip("Physics steps the goalie may hold the ball before it is auto-shot toward the opponent goal. " +
             "At 50 Hz fixed timestep: 150 = 3 s, 100 = 2 s.")]
    public int goalieMaxHoldSteps =150;

    [Tooltip("Base reward for a successful Intercept. Multiplied per-role below.")]
    public float interceptReward = 0.15f;

    [Tooltip("Intercept reward multiplier for Strikers.")]
    public float strikerInterceptMultiplier=0.5f;

    [Tooltip("Intercept reward multiplier for Midfielders.")]
    public float midfielderInterceptMultiplier = 1.0f;

    [Tooltip("Intercept reward multiplier for Defenders.")]
    public float defenderInterceptMultiplier = 2.5f;

    [Tooltip("Extra one-shot reward when a Defender intercepts in their own half.")]
    public float defenderInterceptZoneBonus = 0.15f;

    [Tooltip("Intercept reward multiplier for Goalies. High because every goalie intercept " +
             "is effectively a save - the most important defensive action.")]
    public float goalieInterceptMultiplier =3.0f;

    [Tooltip("Reward to the passer when a teammate receives the pass within passReceiveWindow.")]
    public float passReward = 0.10f;

    [Tooltip("Max physics steps after a pass for a teammate touching the ball to count as 'received'.")]
    public int passReceiveWindow =60;

    [Tooltip("Penalty to the passer when the pass receive window expires without a teammate collecting.")]
    public float passFailPenalty=-0.08f;

    [Tooltip("Reward for a valid Shoot action (must be holding ball and within shootMaxDistance of goal).")]
    public float shootReward = 0.15f;

    [Tooltip("Individual reward to the shooter when a goal is scored from their shot (within shotGoalWindow). " +
             "Makes shooting strictly better than dribbling the ball over the line.")]
    public float shotGoalReward = 3.0f;

    [Tooltip("Group reward to the scoring team when the goal came from a shot (not a dribble-in).")]
    public float shotGoalTeamBonus = 2.0f;


    [Tooltip("Max physics steps between a Shoot and the goal for it to count as a 'shot goal'. 50 Hz: 90 = 1.8 s.")]
    public int shotGoalWindow=90;

    [Tooltip("Maximum forward depth from opponent goal for a Shoot to be allowed (D-zone total depth). " +
             "The shoot zone is a rectangle + semi-circle cap matching the visualized area.")]
    public float shootMaxDistance = 15f;

    [Tooltip("Half-width (Z) of the D-shaped shoot zone around the opponent goal. " +
             "Should match goalHalfWidth in GoalZoneVisualizer (the goal post width).")]
    public float shootZoneHalfWidth= 9f;

    [Tooltip("One-shot penalty for invalid Shoot/Pass (no possession) or Intercept-on-cooldown.")]
    public float invalidActionPenalty= -0.001f;

    [Tooltip("One-shot penalty to the ball carrier when their ball gets intercepted (turnover).")]
    public float turnoverPenalty =-0.05f;

    [Tooltip("Additional shoot reward scaled by proximity to goal: scale / max(3, distToGoal).")]
    public float shotQualityBonusScale=0.1f;

    [Tooltip("Bonus to the passer when the receiver is significantly further forward (progressive pass).")]
    public float progressivePassBonus = 0.05f;



    [Tooltip("Normalised forward distance the receiver must be ahead of passer for a progressive pass.")]
    [Range(0f,1f)]
    public float progressivePassThreshold =0.15f;

    [Tooltip("Individual penalty to each Defender when their team concedes a goal. " +
             "Keep small - group concedePenalty (-10) is the main punishment.")]
    public float defenderPersonalConcedePenalty=-0.5f;

    // CONTINUOUS SHAPING (per-step, scaled by shapingMultiplier)
    [Header("Continuous Shaping - per-step")]
    [Tooltip("Striker/Midfielder ball-approach gradient: scale / max(1, dist) per step. " +
             "Active when ball is in attacking half AND own team does not hold.")]
    public float ballApproachScale=0.00030f;

    [Tooltip("Defender ball-approach gradient. Active only when ball is in own half.")]
    public float defenderApproachScale=0.00050f;

    [Tooltip("Goalie alignment reward when z-aligned (±2m) with ball AND ball in own third. " +
             "Increased so goalie gets meaningful positive reward for correct positioning.")]
    public float goalieAlignScale = 0.00015f;


    [Tooltip("Carrier dribble-forward reward: scale × forwardDelta, capped at 2× scale per step. " +
             "Primary signal teaching agents that carrying the ball toward the goal is the play.")]
    public float dribbleForwardScale=0.00020f;


    [Tooltip("Per-step reward per teammate pair with 4m ≤ distance ≤ 10m. Replaces spacing penalty.")]
    public float formationSpacingRewardScale = 0.00002f;

    [Tooltip("Per-step reward to the ball carrier simply for having possession. " +
             "Teaches agents that holding the ball is valuable.")]
    public float ballCarryRewardScale=0.00005f;

    [Tooltip("Per-step goal-approach gradient for striker/midfielder carriers: " +
             "scale / max(1, distToGoal). Drives ball carriers toward the goal.")]
    public float carrierGoalApproachScale =0.00025f;

    [Tooltip("Per-step team reward when own team holds ball AND ball is in attacking third.")]
    public float territorialPossessionScale = 0.00006f;


    // CONTINUOUS SHAPING - STRIKER
    [Header("Continuous Shaping - Striker")]
    [Tooltip("Per-step reward for striker making an off-ball run ahead of the ball " +
             "when a teammate has possession.")]
    public float strikerOffBallRunScale =0.00003f;

    [Tooltip("Per-step reward when partner strikers are laterally spread (width).")]
    public float strikerSpreadScale =0.00002f;

    [Tooltip("Minimum lateral (Z) distance between strikers for the spread reward.")]
    public float strikerSpreadMinDist=6.0f;

    [Tooltip("Per-step reward for striker pressing the opponent ball carrier " +
             "in their defensive half.")]
    public float strikerPressingScale =0.00003f;

    [Tooltip("Per-step reward for the Striker being on / near its attacking-formation " +
             "home point while our team has the ball (reward = scale / max(1, distToHome)). " +
             "Graded gradient so strikers go to an IDEAL attacking position instead of " +
             "drifting into the opp corners under the otherwise-binary off-ball-run + spread.")]
    public float strikerHomePositionScale=0.00100f;

    [Tooltip("Per-step penalty for the Striker being in our OWN half. " +
             "Mirror of defenderAdvancePenaltyScale — strikers should be upfield, " +
             "not chasing the ball back in own territory. Tiered: 1x in shallow own " +
             "half (-0.3 < attackingX < 0), 3x in deep own half (attackingX < -0.3).")]
    public float strikerRetreatPenaltyScale = 0.00040f;

    // CONTINUOUS SHAPING - DEFENDER
    [Header("Continuous Shaping - Defender")]
    [Tooltip("Per-step reward when defender is goalside (between ball and own goal). " +
             "Strongest defender signal - drives correct positioning.")]
    public float defenderGoalsideScale= 0.00050f;

    [Tooltip("Per-step reward for defender marking nearest opponent striker.")]
    public float defenderMarkingScale = 0.00025f;

    [Tooltip("Max distance to opponent striker for the marking reward to activate.")]
    public float defenderMarkingRadius =4.0f;

    [Tooltip("Per-step reward when partner defenders maintain similar X-depth (defensive line).")]
    public float defenderLineScale=0.00005f;

    [Tooltip("Max world-space X difference (metres) between defenders for the line reward.")]
    public float defenderLineMaxDiff= 4.0f;

    [Tooltip("Per-step reward for defender being in own half (discourages forward wandering).")]
    public float defenderStayBackScale=0.00015f;

    [Tooltip("Per-step penalty when defender crosses into the attacking half. " +
             "Tiered: 1x in shallow opp half (0 < attackingX < 0.3), 3x deep in opp " +
             "half (attackingX > 0.3). Strong base because the marking + line + " +
             "spacing rewards would otherwise cancel it out and pull defenders into " +
             "opp territory.")]
    public float defenderAdvancePenaltyScale = 0.00060f;

    [Tooltip("Per-step approach gradient when opponent carries ball in defender's half. " +
             "Stacks with base defenderApproachScale for aggressive close-downs.")]
    public float defenderCloseDownScale = 0.00040f;



    [Tooltip("Per-step penalty when defender carries ball (forces quick distribution). " +
             "Reduced from 0.00015 - was overwhelming other signals.")]
    public float defenderCarryDangerScale= 0.00005f;

    [Tooltip("Per-step reward when defender is within goalieProximityRadius of own goalie " +
             "and ball is in own half. Teaches defenders to stay in goalie's pass range.")]
    public float defenderGoalieProximityScale = 0.00010f;

    [Tooltip("Max distance (metres) from own goalie for the proximity reward.")]
    public float defenderGoalieProximityRadius = 12f;

    [Tooltip("Extra one-shot reward for defenders completing a successful pass. " +
             "Stacks with base passReward to incentivize quick distribution.")]
    public float defenderPassBonus= 0.20f;

    [Tooltip("Extra individual reward for a Defender who gets an assist (last passer before a goal). " +
             "Stacks with base assistReward to make defenders focus on creating goals, not just defending.")]
    public float defenderAssistBonus =1.5f;

    [Tooltip("Per-step reward for the Defender being on / near its formation home point " +
             "while the ball is in the opponent half (no threat). Reward = scale / max(1, distToHome). " +
             "Stops defenders drifting to the corners under marking when there is nothing to defend.")]
    public float defenderHoldPositionScale = 0.00120f;

    [Tooltip("Per-step bidirectional support reward while our Goalie is HOLDING the ball — " +
             "defender is rewarded for being close to BOTH the goalie AND the own goal " +
             "(reward = scale * (1/distToGoalie + 1/distToOwnGoal)). Strong scale so defenders " +
             "park in their own box instead of drifting forward.")]
    public float defenderWithGkWhenHeldScale = 0.00200f;

    // CONTINUOUS SHAPING - GOALIE
    [Header("Continuous Shaping - Goalie")]
    [Tooltip("Per-step penalty while goalie holds ball, encouraging quick distribution.")]
    public float goalieHoldPenaltyScale =0.00005f;

    // PENALTIES (minimal, surgical)
    [Header("Penalties")]
    [Tooltip("One-shot penalty when an agent collides with a wall.")]
    public float wallCollisionPenalty =-0.005f;

    [Tooltip("Per-step penalty for the ball carrier when the ball is in a corner zone " +
             "(both X and Z past their thresholds).")]
    public float cornerHoldPenaltyScale= 0.0001f;

    [Tooltip("Normalised X depth (0-1) past which the ball-in-corner penalty activates.")]
    [Range(0f,1f)]
    public float cornerXThreshold= 0.65f;

    [Tooltip("Normalised Z depth (0-1) past which the ball-in-corner penalty activates.")]
    [Range(0f, 1f)]
    public float cornerZThreshold = 0.65f;

    [Tooltip("Distance (local-space metres) from any field wall at which the wall-hug penalty activates. " +
             "Agents inside this radius receive a gradient penalty (max at wall, zero at edge). Goalies exempt.")]
    public float wallHugRadius=2f;

    [Tooltip("Per-step penalty scale at the wall surface. " +
             "Linearly fades to zero at wallHugRadius. Goalies are exempt.")]
    public float wallHugPenaltyScale= 0.0005f;

    [Tooltip("Per-step penalty for agents near a free ball that is stuck near a wall. " +
             "Prevents exploiting wall-pinning to avoid negative rewards.")]
    public float ballNearWallPenaltyScale= 0.0003f;


    [Tooltip("Normalised threshold (0-1) on either axis for ball to count as near-wall.")]
    [Range(0f,1f)]
    public float wallProximityThreshold = 0.85f;

    [Tooltip("Ball speed below which the near-wall penalty activates (ball is stuck, not bouncing).")]
    public float wallStuckSpeedThreshold = 2f;

    // BALL ACTION DISTANCES
    [Header("Ball Action Distances")]
    [Tooltip("Max distance from ball centre for an agent to pick up or kick the ball. " +
             "Radius-based - no direction check, just proximity.")]
    public float holdRadius =3.5f;

    [Tooltip("Max distance from the ball for the Intercept action to succeed. " +
             "Radius-based - no direction check, just proximity to ball.")]
    public float interceptRadius=4.0f;


    [Tooltip("Physics steps an agent that just LOST the ball to a tackle must wait before it " +
             "can tackle/intercept again. Stops instant tackle-backs. 50 Hz: 90 = 1.8 s.")]
    public int tackleBackCooldownSteps=90;

    [Tooltip("Physics steps a player who JUST WON the ball is protected from being tackled by " +
             "anyone. Prevents instant re-dispossession after a tackle/pickup. 50 Hz: 60 = 1.2 s.")]
    public int possessionProtectSteps= 60;

    // PASS SETTINGS
    [Header("Pass - Range & Physics")]
    [Tooltip("Max distance a ray will travel when searching for a pass target.")]
    public float passRayRange =25f;

    [Tooltip("Half-angle of the forward cone (degrees) used when searching for pass targets.")]
    [Range(10f, 180f)]
    public float passAngle =90f;

    [Tooltip("Distance (metres) at which pass force equals the base power. " +
             "Shorter passes get proportionally less force, longer passes more.")]
    public float passNormalDist=12f;

    [Tooltip("Fraction of the target's velocity used to lead passes ahead of their current position. " +
             "0 = aim at current position, 1 = aim at fully predicted future position.")]
    [Range(0f, 1f)]
    public float passLeadFactor=0.5f;

    [Header("Pass - Target Selection Weights")]
    [Tooltip("Weight for forward progression: strongly prefer targets further up the field. " +
             "This is the dominant factor - forward passes are almost always preferred.")]
    public float passForwardWeight= 10f;

    [Tooltip("Weight for role priority: strikers score 1.0, midfielders 0.5, defenders 0. " +
             "Encourages passing to attackers over other defenders.")]
    public float passRoleWeight=3f;

    [Tooltip("Weight for open space: prefer targets with more distance from the nearest opponent.")]
    public float passOpenSpaceWeight = 2f;

    [Tooltip("Weight for distance penalty: slight bias toward closer targets (safer completion).")]
    public float passDistanceWeight=1f;

    [Tooltip("Opponent distance (metres) at which a target counts as fully open (1.0 score). " +
             "A target with an opponent right on them scores 0.0.")]
    public float passOpenSpaceMaxDist = 8f;

    //GOALIE CONFINEMENT ZONE
    [Header("Goalie Confinement Zone")]
    [Tooltip("Half-width (Z) of the zone the goalie is hard-clamped to, measured from the goal-line centre. " +
             "9 = goal sides ±9 m in Z.")]
    public float goalieZoneHalfWidth= 9f;

    [Tooltip("Distance from the goal transform origin to the front face of the goal (the opening). " +
             "Increase this until the goalie no longer clips inside the net. Tune in Inspector.")]
    public float goalieZoneFrontOffset=2f;

    [Tooltip("Depth (X) the goalie may roam in front of the goal opening. " +
             "Total zone = frontOffset to frontOffset+depth from the goal origin. " +
             "Set to match or slightly exceed shootMaxDistance so the goalie can challenge shooters.")]
    public float goalieZoneDepth= 11f;

    [Tooltip("Per-step penalty when the goalie is outside their clamped zone. " +
             "The hard clamp already prevents leaving - this is a soft nudge, not a sledgehammer.")]
    public float goalieOutOfZonePenaltyScale=0.002f;

    //FORMATION / TERRITORIAL THRESHOLDS
    [Header("Formation Thresholds")]
    [Tooltip("Minimum desired distance between teammates for the formation reward.")]
    public float formationMinDist = 4f;

    [Tooltip("Maximum desired distance between teammates for the formation reward.")]
    public float formationMaxDist =10f;

    [Tooltip("Normalised X (0-1, attacking) past which the ball is considered in the attacking third.")]
    [Range(0f,1f)]
    public float attackingThirdX= 0.33f;


    //LEGACY (kept for inspector compatibility - set to neutral values)
    [Header("Legacy (unused)")]
    public float holdBallReward=0.0f;

    public float dribbleRewardScale = 0.0f;
    public float ballCrowdingRadius=3.0f;
    public float ballCrowdingPenaltyScale= 0.0f;
    public float spacingPenaltyScale = 0.0f;
    public float minTeammateSpacing = 4.0f;
    public float zoneRewardScale=0.0f;
    // public float oldZonePenalty = 0.0f;   // dropped, folded into zoneRewardScale
    public float strikerShootMultiplier = 1.0f;
    public float strikerPassMultiplier = 1.0f;
    public float midfielderPassMultiplier=1.0f;
    public float defenderPassMultiplier= 1.0f;
    public float goaliePassMultiplier =1.0f;
    public float goalieconcedePenalty = 0.0f;
    public float defenderConcedePenalty=0.0f;
    public float defensiveHoldMultiplier = 1.0f;
    public float ballOwnHalfPenaltyScale=0.0f;
    public float midfieldDeadZone =0.5f;
    public float ballWallPenalty = 0.0f;
    public float ballTouchReward =0.0f;
    public float ballProgressRewardScale=0.0f;
    [Range(-1f,0.5f)]
    public float strikerBallApproachMinX=0.0f;

    public float defensiveBallApproachScale = 0.0f;
}
