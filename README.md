# Zen LocalExile Mods

Quality-of-life mods for LocalExile 0.10.0-beta, maintained by Zen. This repository follows the LocalExile-Mods catalog layout so Waypoint can discover, build and update both mods directly from GitHub.

## Included mods

- **ZenExile** (`mods/ZenExile`) - server-side QoL: auto-open nearby doors, chests, strongboxes, essences, Abyssal Troves, Blight chests and Legion chests; fixed character size; currency and map vacuum to stash; Headhunter stolen-mod filter. No client plugin is required.
- **ZenMap** (`mods/zenmap`) - hybrid server + client minimap mod: reveals the full map layout on entry via the native `Stat.MapMinimapRevealed` area stat, with a Full Map Reveal toggle in the in-game MODS menu. Requires LocalExile Client Extender (LECE) with Client SDK 1.9.x.

## Installation

1. Open Waypoint and go to **Mods -> Another mod repository**.
2. Add the repository URL: `https://github.com/ZenExile/Zen-LocalExile-Mods`
3. Install **ZenExile** and/or **ZenMap** from the repository. Waypoint downloads the source and builds the server and client assemblies automatically.
4. Use Waypoint's update action to pull future changes from this repository. Enable the mods in Waypoint; ZenMap settings are available in **Esc -> MODS** in game.

ZenExile's options are edited in Waypoint's settings editor. ZenMap's Full Map Reveal setting applies to the next newly created non-town, non-hideout area.

## Feedback and testing

Feedback, bug reports and testing on current LocalExile builds are welcome. Please open an issue with your LocalExile version, the mod version, steps to reproduce and any relevant log lines.
