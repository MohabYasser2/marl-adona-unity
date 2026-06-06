using UnityEngine;

//Builds a simple custom playfield (green pitch + white lines + borders + goals)
// at the EXACT position/size of the active Unity field, by reading the field's
//real CenterPitch bounds + goal positions at runtime/edit-time. Then hides the
//old Unity field structure visuals (keeping colliders). This guarantees an
// exact match without guessing any sizes.
//
// Put this on an empty GameObject in the Showdown scene (the Add menu does it).
[ExecuteAlways]
[DefaultExecutionOrder(-40)]
public class CustomFieldBuilder : MonoBehaviour
{
    public ShowdownManager manager;
    public Color pitchColor=new Color(0.20f,0.55f,0.20f);

    public Color stripeColor =new Color(0.16f,0.47f, 0.16f);
    public Color lineColor= Color.white;
    public Color borderColor= new Color(0.09f, 0.11f,0.17f);

    public Color borderTrim=new Color(0.95f,0.42f,0.10f);
    public Color goalColor =Color.white;

    public float borderHeight = 1.3f;
    public float borderThick =0.35f;
    public float lineWidth =0.15f;
    public float lift=0.03f;

    Material mPitch, mStripe, mLine,mBorder,mTrim, mGoal;

    GameObject m_Root;

    void OnEnable(){if(!Application.isPlaying)Build();}

    void Start(){Build();}

    [ContextMenu("Build Field Now")]
    public void Build()
    {
        var field =ActiveField();
        if(field == null)return;
        var mf = FindMeshFilter(field.transform,"CenterPitch") ?? LargestMeshFilter(field.transform);
        if (mf == null || mf.sharedMesh == null)return;

        Bounds b= WorldBounds(mf);// the real playing rectangle (robust to inactive field)
        // Debug.Log($"pitch bounds {b.size} @ {b.center}");
        float minX=b.min.x,maxX=b.max.x, minZ=b.min.z,maxZ=b.max.z,y=b.max.y + lift;
        float cx=(minX+maxX)*0.5f,cz=(minZ+maxZ)*0.5f, lenX=maxX-minX, lenZ=maxZ-minZ;
        if(lenX < 1f || lenZ < 1f)return;

        //goal size proportional to the pitch; goals placed at the pitch X-edges
        float gw = lenZ * 0.30f,gh = borderHeight * 1.8f,gd=lenX * 0.05f;

        EnsureMats();
        ClearOld();
        m_Root=new GameObject("CustomField");
        m_Root.transform.SetParent(transform, false);

        // pitch + mowing stripes
        Flat("Pitch", cx,y-0.02f, cz, lenX, 0.04f, lenZ, mPitch);
        int ns = Mathf.Max(8, Mathf.RoundToInt(lenX/2.6f));
        for(int i=0;i<ns;i++) if(i%2==1){ float sx=minX+lenX*(i+0.5f)/ns; Flat("Stripe",sx,y-0.01f,cz,lenX/ns, 0.04f,lenZ, mStripe);}

        // markings
        float ly = y;
        RectLines(minX,maxX,minZ,maxZ,ly);
        Line(cx-lineWidth/2, cx+lineWidth/2, minZ, maxZ, ly);            // halfway
        Circle(cx,cz,ly,Mathf.Min(lenX,lenZ)*0.13f,40);
        Dot(cx, cz, ly, lineWidth*0.6f);

        float boxD=lenX*0.15f,boxW=lenZ*0.55f, gboxD=lenX*0.06f, gboxW=lenZ*0.28f;
        for(int s=-1;s<=1;s+=2){float ex=s<0?minX:maxX;float inn=ex - s*boxD;RectLines(Mathf.Min(ex,inn),Mathf.Max(ex,inn),cz-boxW/2,cz+boxW/2,ly);
            float gi=ex - s*gboxD; RectLines(Mathf.Min(ex,gi),Mathf.Max(ex,gi),cz-gboxW/2,cz+gboxW/2,ly);
            Dot(ex - s*lenX*0.10f,cz,ly, lineWidth*0.6f);}

        //borders (4 walls + orange trim cap)
        Border(cx, minZ, lenX+borderThick, true);
        Border(cx,maxZ,lenX+borderThick,true);
        Border(minX,cz,lenZ+borderThick, false);


        Border(maxX,cz, lenZ+borderThick,false);

        // goals at the goal lines
        Goal(minX, cz, gw, gh, gd, +1, y);
        Goal(maxX, cz,gw,gh,gd,-1,y);

        HideField(field);
    }


    // ---- builders ----
    GameObject Flat(string name,float x,float y,float z,float sx,float sy,float sz,Material m){

        var g=GameObject.CreatePrimitive(PrimitiveType.Cube); g.name=name; DestroyImmediate(g.GetComponent<Collider>());
        g.transform.SetParent(m_Root.transform,false); g.transform.position=new Vector3(x,y,z); g.transform.localScale=new Vector3(sx,sy,sz);
        g.GetComponent<MeshRenderer>().sharedMaterial=m; return g;
    }

    void Line(float x0,float x1,float z0,float z1,float y){//axis-aligned thin strip via bounds
        float cx=(x0+x1)/2, cz=(z0+z1)/2, sx=Mathf.Max(lineWidth,x1-x0), sz=Mathf.Max(lineWidth,z1-z0);
        Flat("Line",cx,y,cz,sx,0.03f,sz,mLine);
    }
    void RectLines(float x0,float x1,float z0,float z1,float y){
        Flat("L",(x0+x1)/2,y,z0,x1-x0,0.03f,lineWidth,mLine);
        Flat("L",(x0+x1)/2,y,z1,x1-x0,0.03f,lineWidth,mLine);
        Flat("L",x0,y,(z0+z1)/2,lineWidth,0.03f,z1-z0,mLine);
        Flat("L",x1,y,(z0+z1)/2,lineWidth,0.03f,z1-z0,mLine);
    }
    void Circle(float cx,float cz,float y,float r,int n){
        for(int i=0;i<n;i++){float a0=2*Mathf.PI*i/n,a1=2*Mathf.PI*(i+1)/n;
            float x0=cx+r*Mathf.Cos(a0),z0=cz+r*Mathf.Sin(a0),x1=cx+r*Mathf.Cos(a1),z1=cz+r*Mathf.Sin(a1);
            var g=Flat("C",(x0+x1)/2,y,(z0+z1)/2,Mathf.Sqrt((x1-x0)*(x1-x0)+(z1-z0)*(z1-z0))+lineWidth*0.5f,0.03f,lineWidth,mLine);


            g.transform.rotation=Quaternion.Euler(0,-Mathf.Atan2(z1-z0,x1-x0)*Mathf.Rad2Deg,0);
        }
    }
    void Dot(float x,float z,float y,float r){Flat("Spot",x,y,z,r,0.03f,r,mLine); }
    void Border(float x,float z,float length,bool alongX){
        float sx =alongX? length:borderThick,sz= alongX? borderThick:length;
        Flat("Border",x,0+borderHeight/2,z,sx,borderHeight,sz,mBorder);
        Flat("BorderTrim",x,borderHeight+0.07f,z,sx,0.14f,sz,mTrim);
    }
    void Goal(float gx,float cz,float gw,float gh,float gd,int faceSign,float y){
        //posts + crossbar + back net plane; opening faces the pitch (faceSign toward center)
        float bx=gx - faceSign*gd; // net back x
        Flat("Post",gx,y+gh/2,cz-gw/2,0.18f,gh,0.18f,mGoal);
        Flat("Post",gx,y+gh/2,cz+gw/2,0.18f,gh,0.18f,mGoal);
        Flat("Cross",gx,y+gh,cz,0.18f,0.18f,gw,mGoal);
        var net=Flat("Net",(gx+bx)/2,y+gh/2,cz,gd,gh,0.06f,mGoal); // simple back panel

        net.transform.position=new Vector3(bx,y+gh/2,cz);net.transform.localScale=new Vector3(0.08f,gh,gw);
    }

    void EnsureMats(){
        var std=Shader.Find("Standard");

        Material M(Color c,bool emis=false){var m=new Material(std);m.SetColor("_Color",c);m.SetFloat("_Glossiness",0.1f);
            if(emis){ m.EnableKeyword("_EMISSION"); m.globalIlluminationFlags=MaterialGlobalIlluminationFlags.RealtimeEmissive; m.SetColor("_EmissionColor",c*0.6f);} return m;}
        mPitch=M(pitchColor);mStripe=M(stripeColor); mLine=M(lineColor,true); mBorder=M(borderColor);mTrim=M(borderTrim); mGoal=M(goalColor,true);
    }
    void ClearOld(){
        var t=transform.Find("CustomField");
        if(t!=null){ if(Application.isPlaying) Destroy(t.gameObject); else DestroyImmediate(t.gameObject); }
    }
    GameObject ActiveField(){
        if(manager==null)
#if UNITY_2023_1_OR_NEWER
            manager=FindFirstObjectByType<ShowdownManager>(FindObjectsInactive.Include);
#else
            manager=FindObjectOfType<ShowdownManager>();
#endif
        if(manager==null)return null;
        return manager.fieldSize==ShowdownManager.FieldSize.FiveVsFive? manager.fivesField:manager.twosField;
    }
    static Transform FindDeep(Transform r,string n){ if(r.name==n) return r;for(int i=0;i<r.childCount;i++){var x=FindDeep(r.GetChild(i),n);if(x!=null)return x;}return null;}
    static MeshFilter FindMeshFilter(Transform r,string n){ var t=FindDeep(r,n);return t? t.GetComponent<MeshFilter>():null; }
    static MeshFilter LargestMeshFilter(Transform field){ MeshFilter best=null; float a=0; foreach(var f in field.GetComponentsInChildren<MeshFilter>(true)){ if(f.sharedMesh==null)continue; string nm=f.name.ToLower(); if(nm.Contains("agent")||nm.Contains("ball"))continue; var bb=WorldBounds(f); float area=bb.size.x*bb.size.z; if(area>a){a=area;best=f;} } return best; }
    static Bounds WorldBounds(MeshFilter mf){

        var lb=mf.sharedMesh.bounds;var M=mf.transform.localToWorldMatrix;Vector3 c=lb.center,e=lb.extents;

        Bounds wb=new Bounds(M.MultiplyPoint3x4(c),Vector3.zero);
        for(int i=0;i<8;i++){var corner=c+new Vector3(((i&1)==0?-1:1)*e.x,((i&2)==0?-1:1)*e.y,((i&4)==0?-1:1)*e.z);wb.Encapsulate(M.MultiplyPoint3x4(corner));}
        return wb;
    }
    static void HideField(GameObject field){
        string[]hide={"wall","side","glass","angle","roof","goal","net","pitch","area","floor","center"};
        string[] skip={"agent","cube","ball","striker","goalie","defender","midfield","keeper","headband","eye","mouth","player","anchor","marker","light","camera","canvas","text","customfield"};
        foreach(var mr in field.GetComponentsInChildren<MeshRenderer>(true)){
            string n=mr.gameObject.name.ToLower();bool sk=false;foreach(var s in skip)if(n.Contains(s)){sk=true;break;} if(sk)continue;
            foreach(var k in hide)if(n.Contains(k)){mr.enabled=false;break;}
        }
    }
}
