# Soccer Showdown — model drop folders

Drop your trained .onnx models into the matching folder. The folder PATH sets
the category; the FILE NAME just needs an episode number.

    Models/
      <Players>/            2v2  |  5v5
        <Observation>/      FullyObservable  |  PartiallyObservable
          <Role>/           Goalie | Defender | Striker
            <name>_ep<Episode>.onnx

EXAMPLES
    Models/5v5/FullyObservable/Striker/striker_ep1500000.onnx
    Models/2v2/PartiallyObservable/Goalie/keeper_ep900000.onnx

The episode is read from the file name: ep<number>, or any bare number.
"Latest" in the menu = the highest episode found for that slot.

After adding or changing files, run:  Tools ▸ Soccer ▸ Create / Refresh Model Folders
