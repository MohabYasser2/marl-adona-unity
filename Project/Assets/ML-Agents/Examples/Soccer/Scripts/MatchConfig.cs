using Unity.InferenceEngine;

// Carries the user's match selections from the MainMenu scene into the Showdown
// scene. It's a plain static class, so the values (including ModelAsset refs)
//survive a single SceneManager.LoadScene call within the same play session.
public static class MatchConfig
{
    public static bool HasConfig=false;

    public static ShowdownManager.FieldSize fieldSize  = ShowdownManager.FieldSize.TwoVsTwo;

    public static ShowdownManager.ObsMode   blueObs =ShowdownManager.ObsMode.FullyObservable;
    public static ShowdownManager.ObsMode   purpleObs=ShowdownManager.ObsMode.FullyObservable;

    //2v2: one model for the whole team
    public static ModelAsset blueTeam,purpleTeam;


    // 5v5: per-role model picks (null = leave whatever the scene/prefab has)
    public static ModelAsset blueGoalie, blueDefender,blueStriker;
    public static ModelAsset purpleGoalie,purpleDefender,purpleStriker;


    public static float matchDuration=300f;
    public static float timeScale=1f;
    public static int   matchCount=1;// Watch loops; Play-Yourself stays at 1
    public static ShowdownManager.CameraView cameraView=ShowdownManager.CameraView.Broadcast;

    //----- Play Yourself -----
    public enum HumanDevice{ KeyboardWASD, KeyboardArrows, Gamepad1, Gamepad2,Gamepad3,Gamepad4 }


    public static bool        playYourself=false;
    public static int         humanCount= 1;//1 or 2

    public static Team        humanTeam=Team.Blue;// player 1's side
    public static Team        humanTeam2=Team.Purple;// player 2's side (2-player mode)
    public static HumanDevice p1Device= HumanDevice.KeyboardWASD;
    public static HumanDevice p2Device =HumanDevice.Gamepad1;
    // public static bool invertY = false;   // had this for gamepad, noone used it
    public static bool        firstPerson=false;// follow-cam on the controlled player (split-screen for 2)

    public static void Clear()
    {
        HasConfig =false;
        playYourself= false;
        firstPerson =false;
        matchCount = 1;
        blueTeam=purpleTeam =null;
        blueGoalie = blueDefender = blueStriker = null;
        purpleGoalie=purpleDefender=purpleStriker = null;
    }
}
