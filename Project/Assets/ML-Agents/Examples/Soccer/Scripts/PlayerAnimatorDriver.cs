using UnityEngine;

//Drives the football-player Animator from an AgentSoccer's discrete actions.
// The agent exposes animForward / animRight / animBall(+stamp) and IsHoldingBall;
//we translate those into the 9 animation states authored in Blender:
//  Idle, RunForward, RunBackward, StrafeLeft, StrafeRight,
//   Dribble, Shoot, Pass, Tackle
//
// One-shot ball actions (shoot/pass/tackle) are latched for a short window so
// the whole clip plays even though the action lasts a single decision step.
[RequireComponent(typeof(Animator))]
public class PlayerAnimatorDriver : MonoBehaviour
{
    [Tooltip("Agent to read actions from. Auto-found on a parent if empty.")]
    public AgentSoccer agent;

    [Tooltip("Cross-fade time between states (seconds).")]
    public float blend= 0.12f;


    [Tooltip("How long the one-shot ball clips stay latched (seconds).")]
    public float shootHold  = 1.0f;
    public float passHold=0.7f;
    public float tackleHold=0.85f;


    Animator m_Anim;
    string m_Current="";

    int    m_LastBallStamp=int.MinValue;
    int    m_LatchedBall =0; //2 shoot, 3 pass, 4 tackle
    float  m_LatchUntil    = 0f;

    void Awake()
    {
        m_Anim=GetComponent<Animator>();

        if(agent == null) agent =GetComponentInParent<AgentSoccer>();
    }


    void Update()
    {
        if(agent == null || m_Anim == null)return;

        //catch a freshly-fired one-shot ball action and latch its clip
        if(agent.animBallStamp != m_LastBallStamp)
        {
            m_LastBallStamp= agent.animBallStamp;
            switch(agent.animBall)
            {
                case 2: m_LatchedBall=2;m_LatchUntil=Time.time + shootHold;break;
                case 3: m_LatchedBall =3;m_LatchUntil = Time.time + passHold;break;
                case 4: m_LatchedBall = 4; m_LatchUntil = Time.time + tackleHold; break;
            }
        }
        if(Time.time >= m_LatchUntil)m_LatchedBall=0;

        string want= ChooseState();
        //Debug.Log($"{name} state -> {want}");
        if(want != m_Current)
        {
            m_Current = want;
            m_Anim.CrossFadeInFixedTime(want,blend,0);
        }
    }

    string ChooseState()
    {
        if (m_LatchedBall == 2) return "Shoot";
        if(m_LatchedBall == 3)return "Pass";
        if(m_LatchedBall == 4) return "Tackle";
        if(agent.IsHoldingBall)return "Dribble";
        if (agent.animForward == 1) return "RunForward";

        if (agent.animForward == 2)return "RunBackward";
        if(agent.animRight   == 1)return "StrafeLeft";// +Z = agent's left
        if(agent.animRight   == 2)return "StrafeRight";// -Z = agent's right
        return "Idle";
    }
}
