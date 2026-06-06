using System.Collections.Generic;
using UnityEngine;

//Animates the imported stadium crowd so the spectators read as a living,
// rolling crowd instead of a frozen mesh.
//
//The Blender stadium splits its ~1000 spectator figures into 18 "blocks"
// (objects named "Crowd_S_blk00", "Crowd_N_blk01", ...). On import each block
//becomes a child GameObject under the Stadium root. This component collects
// every child whose name starts with "Crowd_" and bobs it vertically with a
// per-block phase offset, producing a travelling Mexican-wave ripple around
//the bowl. Cost is trivial (~18 transform writes per frame).
//
// Attach to the imported Stadium root GameObject in the Showdown scene.
public class CrowdWave : MonoBehaviour
{
    [Tooltip("Vertical bob height in metres.")]
    public float amplitude=0.12f;


    [Tooltip("Bob cycles per second.")]
    public float speed = 1.3f;

    [Tooltip("Phase added per block — higher values make the wave travel " +
             "more visibly around the stands.")]
    public float phasePerBlock =0.6f;

    [Tooltip("Extra random phase per block so they never bob in perfect lockstep.")]
    public float randomPhaseAmount=1.0f;


    [Tooltip("Optional: also sway sideways a touch for extra life.")]
    public float lateralSway=0.03f;

    [Tooltip("Random seed so the wave is reproducible across runs.")]
    public int seed=12345;


    struct Block
    {
        public Transform t;
        public Vector3 baseLocalPos;
        public float phase;
    }


    readonly List<Block> m_Blocks=new List<Block>();

    void Start()
    {

        var rng= new System.Random(seed);
        int i=0;
        foreach (var tr in GetComponentsInChildren<Transform>(true))
        {
            if(!tr.name.StartsWith("Crowd_"))continue;
            float ph=i * phasePerBlock +(float)rng.NextDouble() * randomPhaseAmount;// stagger so its not one flat pulse
            m_Blocks.Add(new Block
            {
                t =tr,
                baseLocalPos = tr.localPosition,
                phase=ph
            });
            i++;
        }
        if (m_Blocks.Count == 0)
            Debug.LogWarning("CrowdWave: no child objects named 'Crowd_*' found. " +
                             "Attach this to the imported Stadium root.");
    }

    void Update()
    {
        float w =speed * 2f * Mathf.PI * Time.time;
        //w *= 0.5f;   // tried slower, looked kinda dead
        for(int i=0; i < m_Blocks.Count;i++)
        {
            var b =m_Blocks[i];
            var p= b.baseLocalPos;
            float s=Mathf.Sin(w + b.phase);
            p.y += s * amplitude;
            if(lateralSway != 0f)
                p.x += Mathf.Cos(w + b.phase) * lateralSway;
            b.t.localPosition=p;
        }
    }
}

