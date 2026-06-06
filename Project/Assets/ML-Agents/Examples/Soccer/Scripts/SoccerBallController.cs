using UnityEngine;

public class SoccerBallController : MonoBehaviour
{
    public GameObject area;
    [HideInInspector]
    public SoccerEnvController envController;

    public string purpleGoalTag;//will be used to check if collided with purple goal
    public string blueGoalTag; //will be used to check if collided with blue goal

    void Awake()
    {

        ResolveEnvController();
    }


    void Start()
    {
        //sometimes Awake runs before the parent finishes setup, try again
        if(envController == null)
            ResolveEnvController();
    }

    void ResolveEnvController()
    {
        if(area != null)
        {

            envController= area.GetComponent<SoccerEnvController>();
            if(envController == null)
                envController= area.GetComponentInChildren<SoccerEnvController>();

        }
        //fallback: search up from the ball
        if(envController == null)
            envController= GetComponentInParent<SoccerEnvController>();
    }

    void OnCollisionEnter(Collision col)
    {
        if(envController == null)ResolveEnvController();
        if(envController == null)return;

        if (col.gameObject.CompareTag(purpleGoalTag))
            envController.GoalTouched(Team.Blue);
        if(col.gameObject.CompareTag(blueGoalTag))
            envController.GoalTouched(Team.Purple);
        if(col.gameObject.CompareTag("wall"))
            ApplyWallPenalty();
    }

    // also handle trigger-volume goals
    void OnTriggerEnter(Collider col)
    {
        if(envController == null)ResolveEnvController();
        if(envController == null) return;

        if(col.gameObject.CompareTag(purpleGoalTag))
            envController.GoalTouched(Team.Blue);
        if (col.gameObject.CompareTag(blueGoalTag))
            envController.GoalTouched(Team.Purple);
    }

    void ApplyWallPenalty()
    {
        if (envController == null)return;

        var kicker=envController.lastKicker;
        if(kicker == null)return;
        //Debug.Log("wall penalty for " + kicker.name);

        var settings= FindFirstObjectByType<SoccerSettings>();
        if(settings == null)return;

        kicker.AddReward(settings.ballWallPenalty);

        envController.lastKicker=null;//one penalty per kick, not per bounce
    }
}
