using System;
using System.Collections.Generic;
using System.Text;
using UnityEngine;


// tracks match stats during a showdown and dumps json.
//subscribes to events on SoccerEnvController + each AgentSoccer.
// attach to the same GameObject as ShowdownManager.
public class ShowdownLogger : MonoBehaviour
{
    [Header("Heatmap")]
    [Tooltip("Grid resolution for position heatmaps (NxN cells).")]
    public int heatmapResolution = 20;

    [Tooltip("Record positions every N physics frames for heatmaps and distance.")]
    public int heatmapSampleInterval = 10;


    // event record structs

    [Serializable]
    public struct GoalRecord
    {
        public float matchTime;

        public string team;
        public string scorer;
        public string assister;
        public float distanceToGoal;
    }


    [Serializable]
    public struct ShotRecord
    {
        public float matchTime;

        public string shooter;
        public string team;
        public float distanceToGoal;
        public float posX,posZ;
    }

    [Serializable]
    public class PassRecord
    {
        public float matchTime;
        public string passer;
        public string target;
        public string team;
        public string result;// "completed", "failed", or "pending"
    }

    [Serializable]
    public struct InterceptRecord
    {
        public float matchTime;
        public string interceptor;
        public string victim;
        public string team;
    }

    [Serializable]
    public struct SaveRecord
    {
        public float matchTime;
        public string goalie;
        public string team;
    }


    // per-agent stat tracker

    public class AgentStats
    {
        public string agentName;
        public string team;
        public string role;
        public int goals;
        public int assists;
        public int shots;


        public int passes;
        public int passesCompleted;
        public int interceptions;
        public int saves;
        public int possessionFrames;

        public float distanceCovered;

        public Vector3 lastPosition;
        public bool lastPositionValid;
        public int[,]heatmap;
    }


    // internal state

    string m_MatchId;
    float m_MatchStartTime;
    float m_MatchDuration;// captured in StopRecording so it survives play-mode exit
    bool m_IsRecording;
    int m_FrameCounter;

    // aggregate counters
    int m_BlueGoals,m_PurpleGoals;
    int m_BluePossessionFrames, m_PurplePossessionFrames;
    int m_TotalFrames;

    // event logs
    readonly List<GoalRecord> m_Goals=new List<GoalRecord>();
    readonly List<ShotRecord> m_Shots = new List<ShotRecord>();
    readonly List<PassRecord> m_Passes = new List<PassRecord>();
    readonly List<InterceptRecord> m_Intercepts =new List<InterceptRecord>();
    readonly List<SaveRecord> m_Saves =new List<SaveRecord>();

    readonly Dictionary<string,AgentStats> m_AgentStats=new Dictionary<string, AgentStats>();



    int[,]m_BallHeatmap;

    SoccerEnvController m_Controller;
    float m_FieldHalfWidth;
    float m_FieldHalfLength;

    string m_BlueModelInfo="";
    string m_PurpleModelInfo = "";
    string m_MatchFormat = "5v5";

    //public read accessors (consumed by the in-game match-details overlay)
    public int BlueGoalsCount         => m_BlueGoals;
    public int PurpleGoalsCount       => m_PurpleGoals;
    public int BluePossessionFrames   => m_BluePossessionFrames;
    public int PurplePossessionFrames => m_PurplePossessionFrames;
    public int TotalFrames            => m_TotalFrames;
    public float MatchDuration        => m_MatchDuration > 0f ? m_MatchDuration : (Time.time - m_MatchStartTime);
    public string MatchFormat         => m_MatchFormat;
    public string BlueModelInfo       => m_BlueModelInfo;

    public string PurpleModelInfo     => m_PurpleModelInfo;
    public IReadOnlyList<GoalRecord>      Goals         => m_Goals;
    public IReadOnlyList<ShotRecord>      Shots         => m_Shots;
    public IReadOnlyList<PassRecord>      Passes        => m_Passes;

    public IReadOnlyList<InterceptRecord> Interceptions => m_Intercepts;
    public IReadOnlyList<SaveRecord>      Saves         => m_Saves;
    public IReadOnlyDictionary<string,AgentStats> AgentStatsByName => m_AgentStats;
    public int[,]BallHeatmap         => m_BallHeatmap;
    public int    HeatmapRes          => heatmapResolution;

    //public api

    //call after the controller is fully initialized
    public void StartRecording(SoccerEnvController controller,string matchFormat,
                               string blueModelInfo, string purpleModelInfo)
    {
        m_Controller=controller;
        m_MatchId =Guid.NewGuid().ToString();
        m_MatchStartTime =Time.time;
        m_MatchDuration=0f;
        m_IsRecording= true;
        m_FrameCounter    = 0;
        m_MatchFormat=matchFormat;
        m_BlueModelInfo = blueModelInfo;
        m_PurpleModelInfo=purpleModelInfo;

        m_BlueGoals=0;
        m_PurpleGoals= 0;
        m_BluePossessionFrames  = 0;

        m_PurplePossessionFrames =0;

        m_TotalFrames= 0;

        m_Goals.Clear();
        m_Shots.Clear();
        m_Passes.Clear();
        m_Intercepts.Clear();
        m_Saves.Clear();
        m_AgentStats.Clear();

        m_BallHeatmap=new int[heatmapResolution, heatmapResolution];

        m_FieldHalfWidth  = controller.FieldHalfWidth;
        m_FieldHalfLength =controller.FieldHalfLength;

        //per-agent stats
        foreach (var item in controller.AgentsList)
        {
            var agent = item.Agent;
            var stats=new AgentStats
            {
                agentName         = agent.name,
                team              = agent.team.ToString(),
                role=agent.position.ToString(),
                heatmap=new int[heatmapResolution,heatmapResolution],
                lastPosition=agent.transform.position,
                lastPositionValid=true
            };
            m_AgentStats[agent.name]=stats;
        }

        //subscribe to controller events
        controller.OnGoalScored        += HandleGoalScored;
        controller.OnPossessionChanged += HandlePossessionChanged;
        controller.OnEpisodeReset      += HandleEpisodeReset;
        controller.OnPassCompleted     += HandlePassCompleted;


        // per-agent events
        foreach (var item in controller.AgentsList)
        {
            item.Agent.OnShot        += HandleShot;
            item.Agent.OnPassAttempt += HandlePass;
            item.Agent.OnIntercept   += HandleIntercept;
            item.Agent.OnSave        += HandleSave;
        }



        Debug.Log($"[ShowdownLogger] Recording started - Match {m_MatchId} ({m_MatchFormat})");
    }

    public void StopRecording()
    {
        if (!m_IsRecording) return;
        //capture duration now, Time.time resets when play mode exits
        m_MatchDuration = Time.time - m_MatchStartTime;
        m_IsRecording =false;

        if (m_Controller != null)
        {
            m_Controller.OnGoalScored        -= HandleGoalScored;
            m_Controller.OnPossessionChanged -= HandlePossessionChanged;
            m_Controller.OnEpisodeReset      -= HandleEpisodeReset;
            m_Controller.OnPassCompleted     -= HandlePassCompleted;

            foreach (var item in m_Controller.AgentsList)
            {
                item.Agent.OnShot        -= HandleShot;
                item.Agent.OnPassAttempt -= HandlePass;
                item.Agent.OnIntercept   -= HandleIntercept;
                item.Agent.OnSave        -= HandleSave;
            }
        }

        Debug.Log($"[ShowdownLogger] Recording stopped - Match {m_MatchId}");
    }

    public string GenerateJSON()
    {
        // prefer captured duration from StopRecording, fall back if still recording
        float duration=m_MatchDuration > 0f
            ? m_MatchDuration
            : Time.time - m_MatchStartTime;
        var sb = new StringBuilder(16384);

        sb.AppendLine("{");

        //match metadata
        sb.AppendLine($"  \"matchId\": \"{m_MatchId}\",");
        sb.AppendLine($"  \"timestamp\": \"{DateTime.UtcNow:O}\",");

        sb.AppendLine($"  \"format\": \"{m_MatchFormat}\",");
        sb.AppendLine($"  \"durationSeconds\": {duration:F1},");
        sb.AppendLine($"  \"totalPhysicsFrames\": {m_TotalFrames},");
        sb.AppendLine($"  \"finalScore\": {{ \"blue\": {m_BlueGoals}, \"purple\": {m_PurpleGoals} }},");

        //models
        sb.AppendLine("  \"models\": {");

        sb.AppendLine($"    \"blue\": \"{Esc(m_BlueModelInfo)}\",");
        sb.AppendLine($"    \"purple\": \"{Esc(m_PurpleModelInfo)}\"");


        sb.AppendLine("  },");

        //possession
        float totalPoss=m_BluePossessionFrames + m_PurplePossessionFrames;
        float bluePoss=totalPoss > 0 ? m_BluePossessionFrames / totalPoss : 0.5f;
        float purplePoss=totalPoss > 0 ? m_PurplePossessionFrames / totalPoss : 0.5f;


        sb.AppendLine($"  \"possession\": {{ \"blue\": {bluePoss:F3}, \"purple\": {purplePoss:F3} }},");

        //team stats
        WriteTeamStats(sb);

        //goals
        WriteEventArray(sb,"goals",m_Goals,(s,g)=>
            s.Append($"{{ \"time\": {g.matchTime:F1}, \"team\": \"{g.team}\", " +
                     $"\"scorer\": \"{Esc(g.scorer)}\", \"assister\": \"{Esc(g.assister)}\", " +
                     $"\"distanceToGoal\": {g.distanceToGoal:F1} }}"));

        //shots
        WriteEventArray(sb,"shots", m_Shots,(s,sh) =>
            s.Append($"{{ \"time\": {sh.matchTime:F1}, \"shooter\": \"{Esc(sh.shooter)}\", " +
                     $"\"team\": \"{sh.team}\", \"distanceToGoal\": {sh.distanceToGoal:F1}, " +
                     $"\"position\": [{sh.posX:F1}, {sh.posZ:F1}] }}"));

        // passes
        WriteEventArray(sb, "passes",m_Passes, (s,p)=>
            s.Append($"{{ \"time\": {p.matchTime:F1}, \"passer\": \"{Esc(p.passer)}\", " +
                     $"\"target\": \"{Esc(p.target)}\", \"team\": \"{p.team}\", " +
                     $"\"result\": \"{p.result}\" }}"));

        // interceptions
        WriteEventArray(sb, "interceptions",m_Intercepts,(s, ic) =>
            s.Append($"{{ \"time\": {ic.matchTime:F1}, \"interceptor\": \"{Esc(ic.interceptor)}\", " +
                     $"\"victim\": \"{Esc(ic.victim)}\", \"team\": \"{ic.team}\" }}"));

        //saves
        WriteEventArray(sb,"saves",m_Saves,(s,sv)=>
            s.Append($"{{ \"time\": {sv.matchTime:F1}, \"goalie\": \"{Esc(sv.goalie)}\", " +
                     $"\"team\": \"{sv.team}\" }}"));

        // per-agent stats
        WriteAgentStats(sb);

        //heatmaps
        WriteHeatmaps(sb);

        sb.AppendLine("}");


        return sb.ToString();

    }

    // returns the file path it wrote to
    public string SaveToFile(string directory=null)
    {
        if(string.IsNullOrEmpty(directory))
            directory=System.IO.Path.Combine(Application.persistentDataPath, "Showdown");

        System.IO.Directory.CreateDirectory(directory);

        string filename=$"showdown_{m_MatchFormat}_{DateTime.Now:yyyyMMdd_HHmmss}.json";
        string path= System.IO.Path.Combine(directory,filename);

        string json = GenerateJSON();
        System.IO.File.WriteAllText(path, json);

        Debug.Log($"[ShowdownLogger] Match log saved to: {path}");
        return path;
    }

    //fixedupdate: frame-level tracking

    void FixedUpdate()
    {
        if(!m_IsRecording || m_Controller == null)return;

        m_TotalFrames++;
        m_FrameCounter++;

        //possession, every frame
        var holder=m_Controller.ballHolder;
        if(holder != null)
        {
            if(holder.team == Team.Blue)
                m_BluePossessionFrames++;
            else
                m_PurplePossessionFrames++;

            if(m_AgentStats.TryGetValue(holder.name,out var holderStats))
                holderStats.possessionFrames++;
        }

        // sample heatmaps + distance every N frames
        if (m_FrameCounter % heatmapSampleInterval == 0)
        {
            RecordHeatmapPoint(m_Controller.ball.transform.position,m_BallHeatmap);

            foreach (var item in m_Controller.AgentsList)
            {
                var agent=item.Agent;
                if(!m_AgentStats.TryGetValue(agent.name, out var stats))continue;

                var pos=agent.transform.position;
                RecordHeatmapPoint(pos, stats.heatmap);

                if (stats.lastPositionValid)
                    stats.distanceCovered += Vector3.Distance(pos,stats.lastPosition);

                stats.lastPosition =pos;
                stats.lastPositionValid=true;
            }
        }
    }

    //event handlers

    void HandleGoalScored(Team scoringTeam, AgentSoccer lastKicker, AgentSoccer assister)
    {
        if (!m_IsRecording)return;

        if(scoringTeam == Team.Blue)m_BlueGoals++;
        else m_PurpleGoals++;

        //Debug.Log($"goal {scoringTeam} {m_BlueGoals}-{m_PurpleGoals}");

        float distToGoal = 0f;
        if(lastKicker != null && m_Controller != null)
        {
            var goalPos =m_Controller.GetOpponentGoalPosition(lastKicker.team);
            distToGoal= Vector3.Distance(lastKicker.transform.position, goalPos);
        }

        m_Goals.Add(new GoalRecord
        {
            matchTime =Time.time - m_MatchStartTime,
            team=scoringTeam.ToString(),
            scorer =lastKicker != null ? lastKicker.name : "unknown",
            assister =assister   != null ? assister.name   : "",
            distanceToGoal=distToGoal
        });

        if (lastKicker != null && m_AgentStats.TryGetValue(lastKicker.name, out var scorerStats))
            scorerStats.goals++;
        if (assister != null && m_AgentStats.TryGetValue(assister.name, out var assisterStats))
            assisterStats.assists++;

    }

    void HandlePossessionChanged(AgentSoccer prev, AgentSoccer current)
    {
        //possession counting happens in FixedUpdate, kept for future use (chain analysis)
    }

    void HandleEpisodeReset()
    {
        // teleport on reset, don't count the jump as distance
        foreach (var kvp in m_AgentStats)
            kvp.Value.lastPositionValid = false;

        //pending passes that got interrupted by a goal/timeout
        for (int i =m_Passes.Count - 1;i >= 0;i--)
        {
            if(m_Passes[i].result == "pending")
                m_Passes[i].result="incomplete";
            else
                break;
        }
    }

    void HandleShot(AgentSoccer shooter, Vector3 ballPos, Vector3 goalPos, float distToGoal)
    {
        if(!m_IsRecording)return;

        m_Shots.Add(new ShotRecord
        {
            matchTime=Time.time - m_MatchStartTime,
            shooter        = shooter.name,
            team = shooter.team.ToString(),
            distanceToGoal=distToGoal,
            posX = ballPos.x,
            posZ= ballPos.z
        });

        if (m_AgentStats.TryGetValue(shooter.name, out var stats))
            stats.shots++;
    }

    void HandlePass(AgentSoccer passer, AgentSoccer target)
    {
        if (!m_IsRecording) return;


        m_Passes.Add(new PassRecord
        {
            matchTime=Time.time - m_MatchStartTime,
            passer= passer.name,
            target=target != null ? target.name : "none",
            team= passer.team.ToString(),
            result = "pending"
        });

        if (m_AgentStats.TryGetValue(passer.name, out var stats))
            stats.passes++;
    }

    void HandlePassCompleted(AgentSoccer passer,AgentSoccer target,bool success)
    {
        if(!m_IsRecording)return;

        // mark this passer's most recent pending pass
        for (int i =m_Passes.Count - 1; i >= 0;i--)
        {
            if (m_Passes[i].passer == passer.name && m_Passes[i].result == "pending")
            {
                m_Passes[i].result= success ? "completed" : "failed";
                break;
            }
        }

        if (success && m_AgentStats.TryGetValue(passer.name, out var stats))
            stats.passesCompleted++;
    }

    void HandleIntercept(AgentSoccer interceptor,AgentSoccer victim)
    {
        if (!m_IsRecording) return;

        m_Intercepts.Add(new InterceptRecord
        {
            matchTime =Time.time - m_MatchStartTime,
            interceptor =interceptor.name,
            victim      = victim != null ? victim.name : "none",
            team        = interceptor.team.ToString()
        });



        if (m_AgentStats.TryGetValue(interceptor.name,out var stats))
            stats.interceptions++;

    }

    void HandleSave(AgentSoccer goalie)
    {
        if(!m_IsRecording) return;



        m_Saves.Add(new SaveRecord
        {
            matchTime=Time.time - m_MatchStartTime,
            goalie=goalie.name,
            team=goalie.team.ToString()
        });

        if (m_AgentStats.TryGetValue(goalie.name,out var stats))
            stats.saves++;
    }

    // heatmap helper

    void RecordHeatmapPoint(Vector3 worldPos,int[,] grid)
    {
        if (m_Controller == null)return;

        var localPos= m_Controller.transform.InverseTransformPoint(worldPos);

        float normX =(localPos.x / Mathf.Max(m_FieldHalfWidth, 1f)+ 1f) * 0.5f;
        float normZ = (localPos.z / Mathf.Max(m_FieldHalfLength,1f)+ 1f) * 0.5f;

        int gx = Mathf.Clamp(Mathf.FloorToInt(normX * heatmapResolution), 0, heatmapResolution - 1);
        int gz = Mathf.Clamp(Mathf.FloorToInt(normZ * heatmapResolution), 0,heatmapResolution - 1);


        grid[gx,gz]++;
    }

    //json serialisation helpers

    void WriteTeamStats(StringBuilder sb)
    {
        int blueShots =0, purpleShots=0;
        int bluePasses= 0, purplePasses= 0;
        int blueIntercepts = 0, purpleIntercepts = 0;
        int blueSaves =0, purpleSaves = 0;


        foreach(var kvp in m_AgentStats)
        {


            var s = kvp.Value;
            if (s.team == "Blue")
            {
                blueShots      += s.shots;
                bluePasses     += s.passes;
                blueIntercepts += s.interceptions;
                blueSaves      += s.saves;
            }
            else
            {
                purpleShots      += s.shots;
                purplePasses     += s.passes;
                purpleIntercepts += s.interceptions;

                purpleSaves      += s.saves;
            }
        }

        sb.AppendLine("  \"teamStats\": {");
        sb.AppendLine($"    \"blue\": {{ \"goals\": {m_BlueGoals}, \"shots\": {blueShots}, " +
                      $"\"passes\": {bluePasses}, \"interceptions\": {blueIntercepts}, " +
                      $"\"saves\": {blueSaves} }},");
        sb.AppendLine($"    \"purple\": {{ \"goals\": {m_PurpleGoals}, \"shots\": {purpleShots}, " +
                      $"\"passes\": {purplePasses}, \"interceptions\": {purpleIntercepts}, " +
                      $"\"saves\": {purpleSaves} }}");
        sb.AppendLine("  },");

    }

    void WriteAgentStats(StringBuilder sb)
    {
        sb.AppendLine("  \"agentStats\": {");
        int count = 0;
        int total =m_AgentStats.Count;
        foreach (var kvp in m_AgentStats)
        {
            count++;

            var s = kvp.Value;
            sb.Append($"    \"{Esc(s.agentName)}\": {{ ");
            sb.Append($"\"team\": \"{s.team}\", \"role\": \"{s.role}\", ");
            sb.Append($"\"goals\": {s.goals}, \"assists\": {s.assists}, ");
            sb.Append($"\"shots\": {s.shots}, \"passes\": {s.passes}, \"passesCompleted\": {s.passesCompleted}, ");
            sb.Append($"\"interceptions\": {s.interceptions}, \"saves\": {s.saves}, ");
            sb.Append($"\"possessionFrames\": {s.possessionFrames}, ");
            sb.Append($"\"distanceCovered\": {s.distanceCovered:F1}");
            sb.Append(" }");
            sb.AppendLine(count < total ? "," : "");
        }
        sb.AppendLine("  },");
    }

    void WriteHeatmaps(StringBuilder sb)
    {
        sb.AppendLine("  \"heatmaps\": {");

        // Ball heatmap
        sb.Append("    \"ball\": ");
        WriteHeatmapGrid(sb, m_BallHeatmap);

        //Agent heatmaps
        foreach (var kvp in m_AgentStats)
        {
            sb.AppendLine(",");

            sb.Append($"    \"{Esc(kvp.Key)}\": ");
            WriteHeatmapGrid(sb, kvp.Value.heatmap);
        }
        sb.AppendLine();
        sb.AppendLine("  }");
    }



    void WriteHeatmapGrid(StringBuilder sb, int[,] grid)
    {
        if (grid == null) { sb.Append("[]"); return; }
        sb.Append("[");
        bool first = true;
        int nx= grid.GetLength(0), nz=grid.GetLength(1);
        for (int x = 0; x < nx; x++)
        {

            for (int z=0;z < nz;z++)
            {
                if(grid[x,z] == 0) continue;// skip empty cells
                if (!first) sb.Append(",");
                sb.Append($"[{x},{z},{grid[x, z]}]");
                first =false;

            }
        }
        sb.Append("]");
    }

    delegate void WriteItem<T>(StringBuilder sb,T item);

    void WriteEventArray<T>(StringBuilder sb,string name,List<T> list, WriteItem<T> writer)
    {
        sb.AppendLine($"  \"{name}\": [");
        for(int i=0;i < list.Count;i++)
        {
            sb.Append("    ");
            writer(sb,list[i]);
            sb.AppendLine(i < list.Count - 1 ? "," : "");
        }
        sb.AppendLine("  ],");
    }

    static string Esc(string s)
    {
        if (string.IsNullOrEmpty(s)) return "";
        return s.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\n","\\n");

    }
}
