# Zen LocalExile Mods

Quality-of-life mods for LocalExile 0.10.0-beta, maintained by Zen. This repository follows the LocalExile-Mods catalog layout so Waypoint can discover, build and update both mods directly from GitHub.

## Included mods

- **ZenExile** (`mods/zenexile`, v1.1.0) - unified server-first QoL suite with an optional native client component. Configurable auto-open covers nearby doors, chests, strongboxes, essences, Abyssal Troves, Blight chests, Legion War Chests/War Hoards and dug Expedition chests. It also keeps the character at normal visual size under scaling effects without reducing area-of-effect or aura ranges, vacuums supported loot categories and maps into stash (with Map Tab filters and Expanded Currencies support), and filters selected Headhunter stolen modifiers. All options are configured in **Esc -> MODS** and apply immediately.
- **ZenMap** (`mods/zenmap`, v1.0.1) - hybrid server + client minimap mod that reveals the full area map layout automatically on entry via the native `Stat.MapMinimapRevealed` area stat. The **Full Map Reveal** toggle is available in **Esc -> MODS** and applies to the next newly opened non-town, non-hideout area. Towns and hideouts are unaffected. Requires LocalExile Client Extender (LECE) with Client SDK 1.9.x.

## Installation

1. Open Waypoint and go to **Mods -> Another mod repository**.
2. Add the repository URL: `https://github.com/ZenExile/Zen-LocalExile-Mods`
3. Install **ZenExile** and/or **ZenMap** from the repository. Waypoint installs the release packages indexed in `releases.json`: tag `zenexile-v1.1.0` with asset `zenexile-1.1.0.zip`, and tag `zenmap-v1.0.1` with asset `zenmap-1.0.1.zip`.
4. ZenExile extracts to `Mods/Binaries/zenexile/` with its optional client component in `Client/Mods/zenexile/`; ZenMap extracts to `Mods/Binaries/zenmap/` and `Client/Mods/zenmap/`. Enable the mods in Waypoint and adjust settings in **Esc -> MODS** in game. Future versions are published as new `<id>-v<version>` tags with `<id>-<version>.zip` assets so Waypoint can check `releases.json` and auto-update installed mods.

## Feedback and testing

Feedback, bug reports and testing on current LocalExile builds are welcome. Please open an issue with your LocalExile version, the mod version, steps to reproduce and any relevant log lines.
