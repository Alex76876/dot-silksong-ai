# Dot Silksong AI — experimental single-player research

Developed by Alex with Dot. A Windows, screen-based experimental controller for the unmodified Steam edition of Hollow Knight: Silksong. Not affiliated with Team Cherry. Requires a legally acquired copy of the game. No game files, screenshots, multiplayer mods, saved games, raw logs or user information are distributed.

## Architecture
- V154 main controller: single keyboard output, foreground-window and Escape safety checks, computer vision, movement, decision selection, timing and experience updates.
- Reflex, attack and resource specialists: independent advisory models; shared visual context and episode recall.
- Navigation: directed route graph and visual scene recognition. Local calibration images are not distributed; navigation and automated retries require the player's own reference images.
- Models: local numerical training examples and anonymized gameplay features, not images or exact input recordings. Advice only; offline validation does not establish successful gameplay.
- The Brújula V2 core files are included as source dependencies of the specialist architecture, not as the independent Brújula application.

## Build and test (Windows)
Run `powershell -ExecutionPolicy Bypass -File .\build.ps1` in this directory. The compiler is the .NET Framework 4.x Windows compiler. No game needs to run for the offline tests.

Try `.\DotSilksong.exe --learning-test`, `--resource-test`, `--burrow-test`, `--input-test`, or `--specialist-test`. The full route and image fixture tests require locally collected references named in the source; they must not be downloaded as game assets from this repository. The software is a research prototype; do not start autonomous retries without setting up local references, verifying mappings on your own game and understanding normal in-game death risks. Escape or loss of game focus stops keyboard input. Use a single player and your own test save.

## Evidence and limitations
The previous training report includes 166 historical gameplay episodes and separate held-out evaluation; see the included numerical report. Reflex evaluation improved modestly; attack and resource validation did not clearly outperform their baselines in that report. Four specialist heads are advisory, not independent game clients. There is no confirmed autonomous boss victory. This repository does not claim a professional or generalized all-games agent. No modded or multiplayer component is included.

Exploration contributions, reproducible tests, and improvements to perception, timing and evaluation are welcome.
