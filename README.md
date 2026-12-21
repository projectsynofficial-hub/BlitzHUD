# Blitz HUD (FFXIV UI Overhaul)

An FFXIV UI overhaul for Tetsuya Nomura fans, themed on Blitzball.

The Kingdom Hearts HP ring and command menu rebuilt in the style of Final Fantasy X's Blitzball broadcasts:
aqua glass panels, orange stat numbers, violet menu plates with gold titles, and a Proto-Alphabet frieze
around the HP ring that spells *your* character's name.

## What's in it
- HP ring, MP bar, Limit gauge and EXP ring, with your name in glyphs around the ring
- "Playbook" command menu: Kingdom Hearts-style slabs around your hotbars (icons are never covered)
- Target gauge with status effects, lock-on reticle with a Blitz tracking ring and range readout
- Party list as team stat strips
- Quest tracker and main-scenario banner
- Minimap match clock (day/night halves), position and weather modules
- Sphere Grid menu dock and XP team panel
- FF7 style speech bubbles over nearby players (say, party, tells, linkshells, emotes)
- Blitz Chat (a themed build of Chat 2)

## Install
**Requires [Penumbra](https://github.com/xivdev/Penumbra)** (for the minimap art and the target-cursor swap).

1. In game, type `/xlsettings` → **Experimental** → **Custom Plugin Repositories**.
2. Paste this link, press **+**, then **Save and Close**:
   `https://raw.githubusercontent.com/projectsynofficial-hub/BlitzHUD/main/repo.json`
3. Type `/xlplugins`, search **Blitz HUD**, click **Install**.
4. Settings: `/blitzhudconfig` · toggle the HUD: `/blitzhud` · chat settings: `/blitzchat config`

Updates arrive automatically through Dalamud.

## Building from source (developers only)
Install the .NET 10 SDK, launch the game once with Dalamud, then run `build.bat`.
Add the printed `BlitzHUD.dll` path under `/xlsettings` → Experimental → Dev Plugin Locations.

## Credits and inspiration
- **Kingdom Hearts UI Bars**, the plugin this is built on: https://github.com/Arrenton/KingdomHeartsPlugin
- **Chat 2** by Anna, maintained by Infiziert90 (EUPL-1.2), the base of Blitz Chat: https://github.com/Infiziert90/ChatTwo
- **KH Command UI** by Ria: targeting, reticles, target sounds and the original command-menu idea
- Blitzball broadcast references: https://www.youtube.com/watch?v=BURjzwpnlTA and https://www.youtube.com/watch?v=MqM_OYYiC50
- Tetsuya Nomura, for the designs this whole thing is a love letter to

Unofficial fan project. Final Fantasy X, Final Fantasy XIV and Kingdom Hearts belong to Square Enix
(Kingdom Hearts together with Disney). Not affiliated with or endorsed by them.
Dalamud plugins are third-party tools; use them at your own risk.