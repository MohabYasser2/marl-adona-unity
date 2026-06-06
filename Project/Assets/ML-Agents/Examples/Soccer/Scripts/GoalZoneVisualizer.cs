using UnityEngine;

//draws d-shaped indicator meshes around each goal:
//   goalie zone (orange) and shoot zone (red).
//rectangle extending from the posts into the field, capped with a semicircle.
//runs in edit mode so you can see it in the scene view without playing.
[ExecuteAlways]
public class GoalZoneVisualizer : MonoBehaviour
{
    [Header("Visibility")]
    [Tooltip("Show the orange/red goalie & shoot zone indicators. Off = hidden (default).")]
    public bool showZones =false;

    [Header("References")]
    [Tooltip("Blue team goal transform.")]
    public Transform blueGoal;

    [Tooltip("Purple team goal transform.")]
    public Transform purpleGoal;

    [Header("Zone Depths (total forward extent from goal line)")]
    [Tooltip("Goalie zone depth (matches goalieZoneDepth in SoccerSettings).")]
    public float goalieZoneRadius=11f;
    [Tooltip("Shoot zone depth (matches shootMaxDistance in SoccerSettings).")]
    public float shootZoneRadius=15f;


    [Header("Goal Dimensions")]
    [Tooltip("Half-width of the goal (Z extent from center to each post). " +
             "Set to 0 to auto-detect from SoccerEnvController.agentSpawnZBounds.")]
    public float goalHalfWidth = 9f;

    [Header("Appearance")]
    [Tooltip("Color of the goalie zone indicator.")]
    public Color goalieZoneColor=new Color(1f, 0.5f,0f,0.22f);

    [Tooltip("Color of the shoot zone indicator.")]
    public Color shootZoneColor=new Color(1f,0.15f, 0.15f,0.15f);

    [Header("Mesh Settings")]
    [Tooltip("Number of segments in the semi-circle cap.")]
    [Range(16, 64)]
    public int arcSegments= 32;

    [Tooltip("Y offset above ground for the indicator meshes.")]
    public float yOffset=0.05f;

    // runtime children
    GameObject m_BlueGoalieZone,m_BlueShootZone;
    GameObject m_PurpleGoalieZone,m_PurpleShootZone;


    //cached for change-detection
    float m_LastGoalieRadius, m_LastShootRadius, m_LastGoalHalfWidth;
    Color m_LastGoalieColor,m_LastShootColor;

    int   m_LastSegments;
    bool  m_LastShow;

    void OnEnable()
    {
        BuildZones();
    }

    void OnValidate()
    {
        m_LastGoalieRadius = -1f;
    }

    void Update()
    {
        if(!Mathf.Approximately(m_LastGoalieRadius,goalieZoneRadius) ||
            !Mathf.Approximately(m_LastShootRadius, shootZoneRadius)||
            !Mathf.Approximately(m_LastGoalHalfWidth,goalHalfWidth)||
            m_LastGoalieColor != goalieZoneColor ||
            m_LastShootColor  != shootZoneColor  ||
            m_LastSegments    != arcSegments     ||
            m_LastShow        != showZones)
        {
            BuildZones();
        }
    }

    void OnDisable()
    {
        DestroyZones();
    }

    void BuildZones()
    {
        DestroyZones();

        // remember state so Update() doesn't rebuild every frame
        m_LastShow= showZones;
        if (!showZones)return;// hidden -> leave zones destroyed

        if (blueGoal == null || purpleGoal == null)
        {
            var env =GetComponent<SoccerEnvController>();
            if(env != null)
            {

                if(blueGoal == null)blueGoal = env.blueGoal;
                if(purpleGoal == null)purpleGoal=env.purpleGoal;
            }
        }

        float hw=goalHalfWidth;
        // Debug.Log("goal half width = " + hw);
        if(hw <= 0f)
        {
            var env= GetComponent<SoccerEnvController>();


            if(env != null)
                hw = env.agentSpawnZBounds.y;
            else
                hw = 7f;
        }

        if (blueGoal != null)
        {
            m_BlueShootZone=CreateZone("BlueShootZone", blueGoal,Vector3.right,shootZoneRadius,shootZoneColor,hw);

            m_BlueGoalieZone = CreateZone("BlueGoalieZone", blueGoal,Vector3.right, goalieZoneRadius,goalieZoneColor, hw);

        }

        if(purpleGoal != null)
        {
            m_PurpleShootZone=CreateZone("PurpleShootZone",purpleGoal, Vector3.left,shootZoneRadius, shootZoneColor, hw);
            m_PurpleGoalieZone =CreateZone("PurpleGoalieZone", purpleGoal,Vector3.left, goalieZoneRadius, goalieZoneColor,hw);

        }

        m_LastGoalieRadius= goalieZoneRadius;
        m_LastShootRadius=shootZoneRadius;
        m_LastGoalHalfWidth = goalHalfWidth;
        m_LastGoalieColor   = goalieZoneColor;
        m_LastShootColor    = shootZoneColor;
        m_LastSegments=arcSegments;
    }

    void DestroyZones()
    {
        SafeDestroy(ref m_BlueGoalieZone);
        SafeDestroy(ref m_BlueShootZone);
        SafeDestroy(ref m_PurpleGoalieZone);
        SafeDestroy(ref m_PurpleShootZone);

        //sweep orphans: after a domain reload the refs above are null but the
        // generated GameObjects can persist. find & destroy them by name.
        for (int i= transform.childCount - 1;i >= 0; i--)
        {


            var c = transform.GetChild(i);
            if(c == null)continue;
            if (c.name.EndsWith("ShootZone") || c.name.EndsWith("GoalieZone"))
            {
                if(Application.isPlaying) Destroy(c.gameObject);
                else DestroyImmediate(c.gameObject);
            }
        }
    }

    void SafeDestroy(ref GameObject go)
    {
        if (go == null) return;
        if(Application.isPlaying)
            Destroy(go);
        else
            DestroyImmediate(go);
        go=null;
    }

    GameObject CreateZone(string name,Transform goal,Vector3 forward,float totalDepth,Color color,float halfWidth)
    {

        var go = new GameObject(name){ hideFlags = HideFlags.DontSave | HideFlags.NotEditable};
        go.transform.SetParent(transform, false);
        go.transform.position=new Vector3(goal.position.x,goal.position.y + yOffset, goal.position.z);

        var mesh = GenerateDShapeMesh(forward, totalDepth, halfWidth);

        var mf = go.AddComponent<MeshFilter>();
        mf.sharedMesh=mesh;

        var mr = go.AddComponent<MeshRenderer>();
        var mat= new Material(Shader.Find("Sprites/Default"))
        {
            color = color,
            renderQueue = 3000
        };
        mat.hideFlags=HideFlags.DontSave;
        mr.sharedMaterial=mat;
        mr.shadowCastingMode=UnityEngine.Rendering.ShadowCastingMode.Off;
        mr.receiveShadows=false;

        return go;
    }

    // builds the d-shape mesh. rect from the goal line forward by (totalDepth - halfWidth),
    // capped with a semicircle of radius halfWidth. rectangle collapses to 0 if totalDepth < halfWidth.
    Mesh GenerateDShapeMesh(Vector3 forward,float totalDepth,float halfWidth)
    {
        var mesh = new Mesh{name= "DShape",hideFlags= HideFlags.DontSave };

        float dir = forward.x > 0 ? 1f : -1f;
        float capRadius=Mathf.Min(halfWidth, totalDepth);
        float rectDepth =Mathf.Max(0f, totalDepth - capRadius);

        //verts: 0 = left post, 1 = right post, 2..2+arcSegments = arc perimeter.
        // arc is centered at (dir*rectDepth, 0, 0) with radius capRadius.
        int arcVertCount =arcSegments + 1;
        int vertCount =2 + arcVertCount;

        int triCount= arcSegments + 1;


        var vertices  = new Vector3[vertCount];
        var triangles= new int[triCount * 3];

        vertices[0]= new Vector3(0f,0f,-halfWidth);
        vertices[1] =new Vector3(0f, 0f, halfWidth);

        // arc sweeps -90 to +90 deg around the forward direction
        for(int i=0; i <= arcSegments; i++)
        {
            float t=(float)i / arcSegments;
            float angle = (-90f + t * 180f) * Mathf.Deg2Rad;
            float x     = dir * rectDepth + dir * Mathf.Cos(angle) * capRadius;
            float z= Mathf.Sin(angle) * capRadius;
            vertices[2 + i] = new Vector3(x, 0f, z);
        }

        //triangle fan from left post through every arc vertex
        for(int i= 0;i < arcSegments;i++)
        {
            triangles[i * 3]     = 0;
            triangles[i * 3 + 1]=2 + i;
            triangles[i * 3 + 2] = 2 + i + 1;
        }

        //closing triangle: left post -> last arc vert -> right post
        int t0=arcSegments;
        triangles[t0 * 3]= 0;
        triangles[t0 * 3 + 1]=2 + arcSegments;
        triangles[t0 * 3 + 2] = 1;


        mesh.vertices=vertices;
        mesh.triangles =triangles;
        mesh.RecalculateNormals();
        mesh.RecalculateBounds();
        return mesh;
    }


}
