# MARL-ADONA: Soccer Showdown (Unity)

Multi-agent football where every player is a neural network trained with MAPPO (Multi-Agent PPO)
and self-play, built on Unity ML-Agents. The "Soccer Showdown" app plays any two trained
checkpoints against each other (2v2 and role-based 5v5, fully or partially observable) with a live
HUD, a camera director and a post-match stats screen, so you can watch how training improves play.

The trained models are committed to this repo, so it runs as soon as you open it.

## What you need to download

- **Unity Hub**: https://unity.com/download
- **Unity Editor 6000.0.67f1** (Unity 6). Install it through Unity Hub: `Installs > Install Editor
  > Archive` and pick **6000.0.67f1**. If you also want to build a standalone, tick the
  **Windows Build Support (IL2CPP)** module during install.
- **Git**, to clone this repo.
- A Windows machine if you want the standalone build (the editor itself runs on Windows, macOS or Linux).

## Get the project

```bash
git clone https://github.com/MohabYasser2/marl-adona-unity.git
```

## Start the Soccer Showdown (in the editor)

1. Open **Unity Hub**, click **Add > Add project from disk**, and select the **`Project`** folder
   inside the cloned repo (not the repo root).
2. Open that project with **6000.0.67f1**. The first open imports every asset and can take several
   minutes, let it finish.
3. In the **Project** window, open `Assets/ML-Agents/Examples/Soccer/Scenes/MainMenu.unity`.
4. Press **Play** (the play button at the top center of the editor).
5. In the menu, pick the team size (2v2 or 5v5), the observation mode (FO or PO) and a model for
   each side, then start the match. Tip: give one side an early checkpoint and the other "Latest"
   to see how much training changed the play.

## Build a standalone (play without the editor)

With the project open, run the menu item **`Tools > Soccer > Build Windows Player`**. The build is
written to **`Builds/SoccerShowdown/SoccerShowdown.exe`** at the repo root. Run that exe to play the
Showdown directly, no editor needed.

## Train new models (optional)

Needs a Python ML-Agents environment (Python 3.10.x) with the included MAPPO trainer at
`mlagents/trainers/mappo/`. From the repo root:

```bash
mlagents-learn config/mappo/SoccerTwosSmall.yaml --run-id=my_run
```

then press Play in the matching training scene (for example `SoccerTwos.unity`). Drop a trained
`.onnx` into `Assets/ML-Agents/Examples/Soccer/Models/...` and run
`Tools > Soccer > Rebuild Model Library` so it shows up in the menu pickers.

## Built on

Unity ML-Agents (Apache-2.0): https://github.com/Unity-Technologies/ml-agents
