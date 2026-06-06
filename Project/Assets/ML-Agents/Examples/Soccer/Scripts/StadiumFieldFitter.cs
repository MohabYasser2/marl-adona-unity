using UnityEngine;

//Scales the Grand Arena so the active Unity field fits INSIDE the bowl's
// opening. Measures the field's full visual extent (all its structure meshes,
//ignoring players/ball/goals) and stretches the bowl so its inner opening
//wraps that extent. Non-uniform so it wraps both axes exactly even though the
// bowl and field have different aspect ratios.
[ExecuteAlways]
[DefaultExecutionOrder(-50)]
public class StadiumFieldFitter : MonoBehaviour
{
    public ShowdownManager manager;

    [Tooltip("Bowl inner-opening half-size in the Blender model (X = long axis).")]
    public float innerHalfX=19f;

    public float innerHalfZ =10f;

    [Tooltip("How much bigger than the field the bowl opening is (1.0 = hugs the field edge).")]
    public float margin = 1.0f;

    [Tooltip("Extra overall multiplier (grandeur). 1 = opening just wraps the field.")]
    public float extraScale =1f;


    [Tooltip("Extra bowl scale applied ONLY for the smaller 2v2 field, so its goals " +
             "fit inside the opening instead of being clipped. 5v5 is unaffected.")]
    public float twosBoost=1.4f;

    [Tooltip("Vertical offset so the bowl sits on the field. Used for the 5v5 field.")]
    public float yOffset= 0f;

    [Tooltip("Vertical offset for the 2v2 field (5v5 keeps using yOffset).")]
    public float twosYOffset= 0f;


    public bool fitInEditMode=true;

    void OnEnable(){if(!Application.isPlaying) Fit();}
    void Start() {Fit();}
    void Update() {if(!Application.isPlaying && fitInEditMode) Fit(); }

    //Update() only re-fits in the editor, so in play mode the bowl fit once at Start and
    //live tweaks to yOffset / twosYOffset / scale did nothing. OnValidate fires on any
    // inspector change (play mode too), so re-fit here to pick them up.
    void OnValidate(){if(Application.isPlaying) Fit(); }

    [ContextMenu("Fit To Field Now")]
    public void Fit()
    {

        var field=ActiveField();//also resolves `manager`
        if(field == null)return;

        Bounds b = FieldBounds(field);
        if(b.size.x < 1f || b.size.z < 1f)return;
        //Debug.Log($"field extent {b.size} center {b.center}");

        // 2v2 is a smaller pitch so the bowl wraps tight and clips the goals. give it
        //an extra boost + its own Y offset, leave 5v5 alone.
        bool isTwos = manager != null && manager.fieldSize == ShowdownManager.FieldSize.TwoVsTwo;
        float boost = isTwos ? Mathf.Max(1f, twosBoost) : 1f;
        float yOff = isTwos ? twosYOffset : yOffset;

        float halfX =b.size.x * 0.5f, halfZ= b.size.z * 0.5f;
        float sx =(halfX / innerHalfX) * margin * extraScale * boost;
        float sz =(halfZ / innerHalfZ)* margin * extraScale * boost;
        float sy= (sx + sz)* 0.5f;
        //Sit the bowl on the field FLOOR (bounds bottom), not its vertical
        // centre — otherwise the bowl's ground plane floats up and hides the field.
        transform.position= new Vector3(b.center.x, b.min.y + yOff,b.center.z);
        transform.localScale = new Vector3(sx, sy, sz);
    }

    GameObject ActiveField()
    {
        if(manager == null)
#if UNITY_2023_1_OR_NEWER
            manager=FindFirstObjectByType<ShowdownManager>(FindObjectsInactive.Include);
#else
            manager= FindObjectOfType<ShowdownManager>();
#endif
        if(manager == null)return null;
        return manager.fieldSize == ShowdownManager.FieldSize.FiveVsFive ? manager.fivesField : manager.twosField;
    }

    // full visual extent of the field, ignoring players/ball/goals/our own stuff
    static Bounds FieldBounds(GameObject field)
    {
        string[]skip= { "agent","cube","ball","striker","goalie","defender","midfield","keeper",
                          "headband","eye","mouth","player","anchor","marker","light","camera","canvas",
                          "text","goal","net","customfield","grandarena"};
        bool has=false;Bounds wb=new Bounds();
        foreach(var mf in field.GetComponentsInChildren<MeshFilter>(true))
        {
            if (mf.sharedMesh == null)continue;
            string n= mf.name.ToLowerInvariant();
            bool sk=false;foreach(var s in skip)if(n.Contains(s)) {sk=true;break;}

            if(sk)continue;
            var bb=WorldBounds(mf);
            if (!has){ wb =bb;has =true;} else wb.Encapsulate(bb);
        }
        return wb;
    }

    static Bounds WorldBounds(MeshFilter mf){


        var lb=mf.sharedMesh.bounds;var M=mf.transform.localToWorldMatrix; Vector3 c=lb.center,e=lb.extents;
        Bounds wb=new Bounds(M.MultiplyPoint3x4(c),Vector3.zero);
        for(int i=0;i<8;i++){var corner=c+new Vector3(((i&1)==0?-1:1)*e.x,((i&2)==0?-1:1)*e.y,((i&4)==0?-1:1)*e.z);wb.Encapsulate(M.MultiplyPoint3x4(corner));}
        return wb;
    }

}

