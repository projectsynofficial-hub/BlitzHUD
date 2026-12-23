# Blitz HUD (FFXIV UI Overhaul)
**NEW**: Multiple Map Options! Including a full recreation of the FFX Minimap! 

<img width="208" height="215" alt="image" src="https://github.com/user-attachments/assets/550b74ad-982c-47dc-8b04-6258a601f89f" />
<img width="1920" height="1080" alt="image" src="https://github.com/user-attachments/assets/f2119883-327a-4e5b-a486-1e720379d4e4" />


[![Latest release](https://img.shields.io/github/v/release/projectsynofficial-hub/BlitzHUD?label=latest)](https://github.com/projectsynofficial-hub/BlitzHUD/releases/latest)

[![Latest release](https://img.shields.io/github/v/release/projectsynofficial-hub/BlitzHUD?label=latest)](https://github.com/projectsynofficial-hub/BlitzHUD/releases/latest)

An FFXIV UI overhaul for Tetsuya Nomura fans, themed on Blitzball.

The Kingdom Hearts HP ring and command menu, rebuilt in the style of Final Fantasy X's Blitzball broadcasts: aqua glass panels, orange stat numbers, violet menu plates with gold titles, and a Proto-Alphabet frieze around the HP ring that spells *your* character's name.

**[Install](#install)** · **[Features](#features)** · **[Commands](#commands)** · **[Tips](#tips)** · **[Credits](#credits-and-inspiration)**

## Install

**You need:** [XIVLauncher](https://goatcorp.github.io/) with Dalamud, and [Penumbra](https://github.com/xivdev/Penumbra) for the minimap art, map looks and target cursor.

1. In game, type `/xlsettings` and open **Experimental** → **Custom Plugin Repositories**.
2. Paste this link, press **+**, then **Save and Close**:
   ```
   https://raw.githubusercontent.com/projectsynofficial-hub/BlitzHUD/main/repo.json
   ```
3. Type `/xlplugins`, search **Blitz HUD** and click **Install**.

Updates arrive through Dalamud.

## Features

Every piece can be moved or turned off, and your settings save by themselves.

### HUD
- HP ring, MP bar, Limit gauge and EXP ring, with your name in glyphs around the ring
- HP portrait that crops itself to the ring, using your own pictures
- "Playbook" command menu: Kingdom Hearts-style slabs around your hotbars that never cover your icons
- Target gauge with status effects, and a lock-on reticle with a Blitz tracking ring and range readout
- Party list as team stat strips, and alliance lists as team cards in 24-player raids
- Quest tracker and main-scenario banner
- Sphere Grid menu dock and XP team panel

### Maps
- Four looks for the minimap and big map: Blue Blitz, Final Fantasy X, bright blue, or the game's own
- Final Fantasy X look: flat blue ground on black with a thin grid, green squares for exits, and your arrow in its pink ring
- Quest pointer on the Final Fantasy X minimap: a rippling red arrow that leads you to the quest at the top of your duty list, even from other areas
- FATE circles and arrows in red
- Match clock with day and night halves, plus position and weather modules
- Optional camera light, compass and frame

### Chat and RP
- Blitz Chat, a themed build of Chat 2
- Long messages are split into numbered posts at sentence ends and stay in the same channel
- FF7-style speech bubbles over nearby players for say, party, tells, linkshells and emotes
- Dice rolls such as `/roll 1d20+5 Perception`, shown as a dice card over your head to other Blitz HUD players

## Commands

| Command | What it does |
| --- | --- |
| `/blitzhudconfig` | Open the settings |
| `/blitzhud` | Show or hide the HUD |
| `/blitzchat config` | Open the chat settings |
| `/roll 2d6+3` | Roll dice into your current channel |

## Tips

- **Already using Chat 2?** Turn one of them off. Blitz Chat can be switched off in the **Chat Frame** tab.
- **Minimap still looks default?** Change zones or relog.
- **Changing map looks:** open the **Minimap** tab and pick one under **Map look**. Maps are redrawn in the background the first time, so you may briefly see the old ones.
- **Quest pointer:** it follows walking routes. If your quest is somewhere you can only teleport to, it picks up again once you're there.
- **Portrait already cropped?** You can turn the automatic crop off in the **Portrait** tab.

Found a bug? [Open an issue](https://github.com/projectsynofficial-hub/BlitzHUD/issues).

<details>
<summary><b>Building from source (developers only)</b></summary>

1. Install the .NET 10 SDK and launch the game once with Dalamud.
2. Run `build.bat`.
3. Add the printed `BlitzHUD.dll` path under `/xlsettings` → **Experimental** → **Dev Plugin Locations**.

</details>

## Credits and inspiration

- [Kingdom Hearts UI Bars](https://github.com/Arrenton/KingdomHeartsPlugin), the plugin this is built on
- [Chat 2](https://github.com/Infiziert90/ChatTwo) by Anna, maintained by Infiziert90 (EUPL-1.2), the base of Blitz Chat
- **KH Command UI** by Ria: targeting, reticles, target sounds and the original command-menu idea
- Blitzball broadcast references: [video 1](https://www.youtube.com/watch?v=BURjzwpnlTA) and [video 2](https://www.youtube.com/watch?v=MqM_OYYiC50)
- Tetsuya Nomura, for the designs this whole thing is a love letter to

Created by SYN.exe.

---

<sub>Unofficial fan project. Final Fantasy X, Final Fantasy XIV and Kingdom Hearts belong to Square Enix (Kingdom Hearts together with Disney). Not affiliated with or endorsed by them. Dalamud plugins are third-party tools; use them at your own risk.</sub>
