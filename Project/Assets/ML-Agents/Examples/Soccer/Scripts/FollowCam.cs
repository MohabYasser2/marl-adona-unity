using UnityEngine;

// Smooth chase camera for Play-Yourself first-person mode. Sits behind + above
// the controlled agent, looking toward the attacking goal. ShowdownManager
//creates one per human player (split-screen for two) and updates `target` when
//the player switches.
public class FollowCam : MonoBehaviour
{
    public Transform target;// the agent we follow
    public Vector3   forward = Vector3.right; // world attacking direction (horizontal)

    public float     distance = 7f;//behind the player
    public float     height=5f; //raised above the player
    public float     lookAhead=0.4f; // look point ahead of the player (× distance)

    public float     damp=12f;// position smoothing

    void LateUpdate()
    {

        if(target == null)return;

        Vector3 f=forward;f.y= 0f;
        if(f.sqrMagnitude < 0.0001f)f=Vector3.forward;// degenerate dir, just pick something
        f.Normalize();

        Vector3 p= target.position;

        Vector3 desired=p - f * distance + Vector3.up * height;
        float t=1f - Mathf.Exp(-damp * Time.deltaTime);

        //transform.position = desired;   // no smoothing, was way too jerky
        transform.position=Vector3.Lerp(transform.position,desired,t);

        Vector3 lookAt=p + f *(distance * lookAhead) + Vector3.up *(height * 0.25f);
        transform.rotation=Quaternion.LookRotation((lookAt - transform.position).normalized, Vector3.up);
    }
}
