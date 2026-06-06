using UnityEngine;

//Scales the Grand Arena stadium based on the ShowdownManager's selected
// field size. Both Showdown fields are physically the same size, so this is
//a purely visual choice: a grander (bigger) arena for 5v5, tighter for 2v2.
//Tune the two scale values in the Inspector.
//
//Runs just AFTER ShowdownManager (which is -100) so fieldSize is set.
[DefaultExecutionOrder(-90)]
public class ShowdownStadiumScaler : MonoBehaviour
{
    [Tooltip("ShowdownManager to read fieldSize from. Auto-found if left empty.")]
    public ShowdownManager manager;

    // NOTE: both Showdown fields are physically the SAME size (goals at +-16.5),
    // and the stadium was built to frame exactly that. So 1.0 fits both. Raise
    //fivesScale if you want a grander bowl for 5v5 (it will leave a gap around
    //the pitch, since the field itself doesn't get bigger).
    [Tooltip("Uniform stadium scale when 5v5 (FiveVsFive) is selected.")]
    public float fivesScale=1.9f;


    [Tooltip("Uniform stadium scale when 2v2 (TwoVsTwo) is selected.")]
    public float twosScale=1.15f;

    [Tooltip("World X position of the arena (re-centres the stadium on the field).")]
    public float arenaX = 6.5f;

    void Awake()
    {

        Apply();
    }


    public void Apply()
    {
        if(manager == null)
#if UNITY_2023_1_OR_NEWER
            manager=FindFirstObjectByType<ShowdownManager>();
#else
            manager= FindObjectOfType<ShowdownManager>();
#endif
        float s = twosScale;
        if(manager != null && manager.fieldSize == ShowdownManager.FieldSize.FiveVsFive)
            s =fivesScale;

        //s = Mathf.Clamp(s, 1f, 3f);  // safety clamp, turned out i didnt need it
        transform.localScale= Vector3.one * s;
        var p=transform.position;

        transform.position=new Vector3(arenaX,p.y,p.z);
    }
}
