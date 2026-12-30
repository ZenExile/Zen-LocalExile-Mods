# ZenExile v1.0 (1.0.0)

Unified server-side QoL mod for LocalExile 0.10.0-beta. No client-side plugin is required. All options are configured in Waypoint's settings editor.

## Settings in Waypoint

### Auto-Open

Controls automatic interaction with nearby objects using **Auto-Open Doors & Chests** and **Auto-Open Radius** (5-200 cells, default 45). When enabled, ZenExile opens nearby doors, normal chests, barrels, urns, and cocoons on approach.

Mechanic chests use native in-place opening at their location, with no walk-up and no entity removal or recreation:

- **Abyssal Troves** open natively through the Abyss interaction flow.
- **Blight chests** open in place with the native reward and client-sync flow.
- **Legion War Chests / War Hoards** open in place; every released unopened chest of the encounter is eligible, including all five factions and War Hoards, regardless of distance.
- **Dug Expedition chests** open in place within the auto-open radius only after they are dug up. Buried markers and the **Expedition Detonator** are never touched; the detonator is not required to open ready chests.

Optional toggles for **Strongboxes** and **Essence Monoliths** are disabled by default. Dangerous or special objects are never auto-opened, including Heist doors/chests, Incursion room doors, Labyrinth key doors, area transitions, portals, shrines, darkshrines, boss altars, the Blight Pump, Ritual Altar, Ultimatum, Metamorph, and the Expedition Detonator.

### Character & Visuals

- **Fixed Character Size** keeps the character model at 100% visual scale from all buff sources (Headhunter, Shrines, and similar effects) while preserving all AoE and aura radius bonuses. The model never shrinks below 100%.

### Loot Vacuum to Stash

Pulls nearby currency, maps, essences, fragments, fossils, oils, Delirium items, Breach splinters, catalysts, and divination cards directly into stash, bypassing the inventory. **Maps go to the Map Tab only** and can be filtered by minimum tier, with optional unique-map and guardian/boss-map handling. Blighted and Delirious maps are skipped. Currency and map vacuum are enabled by default; category toggles and matcher settings are available in Waypoint. Vacuum is disabled in towns and hideouts. Optional **Modded Currency to Expanded Stash** requires the Expanded Currencies mod.

### Headhunter Mod Filter

Blocks selected stolen monster modifiers: Shroud Walker, Ice Prison, Temporal Bubble, Echoist, Mana Siphoner, Magma Barrier, and Trickster.
