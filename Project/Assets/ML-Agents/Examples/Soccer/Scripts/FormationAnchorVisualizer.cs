using UnityEngine;

//Spawns flat disc markers on the pitch surface at each defender's and each
// striker's formation home point. Colours by team so the on-screen anchors
//match what AgentSoccer.GetFormationHomeWorld() / ApplyDefenderShaping /
//ApplyStrikerShaping use as the reward target.
//
//Defenders get a SOLID disc (their team colour). Strikers get the same
// position but with a LIGHTER shade so the two roles are easy to tell apart
// at a glance. Markers are non-collidable and parented to the field root, so
//they move with the prefab and never interfere with physics.
[RequireComponent(typeof(SoccerEnvController))]
public class FormationAnchorVisualizer : MonoBehaviour
{
    [Tooltip("Show the formation anchor disc markers. Off = never created, so " +
             "they have no renderer and can't be seen (default).")]
    public bool showMarkers=false;

    [Tooltip("Y offset above the pitch surface so the discs are visible " +
             "without z-fighting the floor.")]
    public float markerYOffset=0.05f;


    [Tooltip("Disc marker radius (world units, scaled to the cylinder primitive).")]
    public float markerRadius= 0.7f;

    [Tooltip("Disc marker height (very thin so it looks flat on the ground).")]
    public float markerHeight=0.06f;

    [Tooltip("Solid Blue-team colour for the disc.")]
    public Color blueColor = new Color(0.30f, 0.45f,0.95f);


    [Tooltip("Solid Purple-team colour for the disc.")]
    public Color purpleColor =new Color(0.65f,0.30f,0.85f);

    [Tooltip("Striker markers use this blend of the team colour and white so " +
             "they read as a lighter shade than the defender markers.")]
    [Range(0f, 1f)]
    public float strikerLightenAmount = 0.5f;


    SoccerEnvController m_Controller;
    bool m_Built;

    void Awake()
    {
        m_Controller =GetComponent<SoccerEnvController>();
    }


    void Start()
    {
        if (m_Built)return;

        if(!showMarkers)return;//hidden: never create the discs (no renderer at all)
        if (m_Controller == null) m_Controller = GetComponent<SoccerEnvController>();
        if (m_Controller == null)return;
        BuildTeamAnchors(Team.Blue,blueColor);
        BuildTeamAnchors(Team.Purple,purpleColor);
        m_Built = true;
    }

    void BuildTeamAnchors(Team team,Color baseColor)
    {
        float halfLength =m_Controller.FieldHalfLength;

        // X is now goal-to-goal interpolated (xFrac=0 = own goal,
        // xFrac=1 = opp goal) rather than scaled against agentSpawnXBounds.
        // The spawn bounds are NARROWER than the actual goal-to-goal width
        //(e.g. ±12.5 vs ±16.5), so the old maths placed striker anchors at
        // only ~45% downfield instead of the 80% the fraction implied.
        // Matches AgentSoccer.GetFormationHomeWorld exactly.
        Vector3 ownGoal =m_Controller.GetOwnGoalPosition(team);
        Vector3 oppGoal=m_Controller.GetOpponentGoalPosition(team);

        //(xFrac from own goal toward opp goal, zFrac of field width).
        //Defenders: 20% from own goal; z = 0.15/0.85 (wide back line, ~70%).
        // Strikers : 80% downfield;     z = 0.20/0.80 (~60% lateral spread).
        var defenderPositions = new[]
        {
            new Vector2(0.20f, 0.15f),
            new Vector2(0.20f, 0.85f),
        };
        var strikerPositions=new[]
        {
            new Vector2(0.80f, 0.20f),
            new Vector2(0.80f, 0.80f),
        };

        Color strikerColor=Color.Lerp(baseColor,Color.white,strikerLightenAmount);

        foreach(var p in defenderPositions)
            SpawnMarker(ownGoal, oppGoal, p.x, p.y, halfLength,
                        baseColor, "DEF", team);

        foreach (var p in strikerPositions)
            SpawnMarker(ownGoal, oppGoal,p.x,p.y, halfLength,
                        strikerColor, "ATK", team);
    }

    void SpawnMarker(Vector3 ownGoal,Vector3 oppGoal,
                     float xFrac, float zFrac, float halfLength,
                     Color color,string roleTag, Team team)
    {
        // World-space X: lerp from own goal to opp goal.
        float worldX=Mathf.Lerp(ownGoal.x,oppGoal.x,xFrac);

        // Local-space Z: lateral spread relative to the pitch centre.
        float zLocal=-halfLength + zFrac * 2f * halfLength;
        //convert to world via the controller's transform so the marker
        // moves with the prefab if multiple fields are tiled in a scene
        float worldZ =transform.TransformPoint(new Vector3(0f,0f,zLocal)).z;


        //Y based on the controller's transform (NOT the goal's — goal posts
        // sit slightly below the floor at y ≈ -0.25; using that would sink
        // the marker into the pitch). markerYOffset lifts it just above the
        //pitch so it doesn't z-fight the floor.
        Vector3 worldPos = new Vector3(worldX,
                                       transform.position.y + markerYOffset,
                                       worldZ);
        Vector3 localPos=transform.InverseTransformPoint(worldPos);
        // Debug.DrawRay(worldPos, Vector3.up, color, 5f);   // eyeball the anchor spots

        var go= GameObject.CreatePrimitive(PrimitiveType.Cylinder);
        go.name =$"AnchorMarker_{team}_{roleTag}";
        go.transform.SetParent(transform,false);
        go.transform.localPosition=localPos;
        // Cylinder primitive: +Y axis, default 2m tall, 1m diameter. Scale Y
        // very thin and X/Z to the desired radius.
        go.transform.localScale= new Vector3(markerRadius * 2f,
                                              markerHeight * 0.5f,
                                              markerRadius * 2f);



        //strip collider — these are visual only and must not perturb physics
        var col = go.GetComponent<Collider>();
        if(col != null) Destroy(col);

        var renderer= go.GetComponent<MeshRenderer>();
        if (renderer != null)
        {
            // own material instance so we can colour each marker independently
            var mat=new Material(Shader.Find("Standard"));

            mat.color=color;

            renderer.sharedMaterial= mat;
            renderer.shadowCastingMode =UnityEngine.Rendering.ShadowCastingMode.Off;
            renderer.receiveShadows=false;
        }

    }
}
