# Reactionary

An FFXIV Dalamud plugin (API 15 / .NET 10) that automatically targets nearby players matching a configured race and gender within range (default **15 feet / 5 yalms**) while **out of combat** and performs an emote.

## Features

### Proximity Auto-Emote
- Configurable **Race** (Any, Hyur, Elezen, Lalafell, Miqo'te, Roegadyn, Au Ra, Hrothgar, Viera)
- Configurable **Gender** (Any, Male, Female)
- Searchable **Emote** picker loaded directly from game data, plus manual command input (e.g. `/pet`, `/wave`, `/cheer`)
- Optional **Motion Only** mode (suppresses emote chat text)
- Configurable **Trigger Range** in feet (default `15 ft` = `5.0 yalms`)
- **Global cooldown**, **per-player cooldown**, and **wait until player leaves range** tracking to prevent spam
- Configurable **randomized delay** (min/max seconds, or fixed delay when toggled off)

### Emote Reply
- Automatically replies when another player targets you with an emote
- **Reply with same emote if owned** (resolves targeted/height-adjusted variants and checks character unlock status via `IUnlockState`)
- Configurable unowned behavior: **Use Fallback Emote** (default `/wave`) or **Do Not Reply**
- **Reply Motion Mode**: Match Sender, Always Motion, or Never Motion
- Configurable **Randomized Reply Delay** (min/max seconds, or fixed delay), **Max Reply Range**, **Global Reply Cooldown**, and **Per-Player Reply Cooldown**
- Optional **race & gender filter** and **ignore incoming motion-only emotes** toggles

### Shared Safety & Behavior
- Strictly **out of combat** and skips cutscenes, crafting, gathering, area transitions, and optionally while mounted
- Optional **restore previous target** after emoting

## Commands

| Command | Description |
|---|---|
| `/reactionary` or `/react` | Toggle the configuration window |
| `/reactionary on` / `enable` | Enable proximity auto-emote |
| `/reactionary off` / `disable` | Disable proximity auto-emote |
| `/reactionary toggle` | Toggle proximity auto-emote on/off |
| `/reactionary reply on` / `enable` | Enable emote reply |
| `/reactionary reply off` / `disable` | Disable emote reply |
| `/reactionary reply toggle` | Toggle emote reply on/off |
| `/reactionary reset` | Clear all tracked cooldowns |

## Building

Requires the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0).

```bash
dotnet restore
dotnet build -c Release
```

On Linux, `<EnableWindowsTargeting>true</EnableWindowsTargeting>` is already set in `Reactionary/Reactionary.csproj` so cross-compilation works out of the box.

## Installing in Dalamud

### Custom Plugin Repository (Recommended)
1. Open XIVLauncher / FFXIV and run `/xlsettings`.
2. Go to **Experimental** -> **Custom Plugin Repositories**.
3. Add `https://raw.githubusercontent.com/anonthunder59/DalamudPlugins/main/repo.json`, click **+**, and click **Save and Close**.
4. Open `/xlplugins` and search for **Reactionary**.

### Dev Plugin (Local Build)
1. Open XIVLauncher / FFXIV and run `/xlsettings`.
2. Go to **Experimental** -> **Dev Plugin Locations**.
3. Add the built output folder (`Reactionary/bin/Release` or wherever your build outputs `Reactionary.dll` and `Reactionary.json`).
4. Open `/xlplugins` -> **Dev Tools** -> **Installed Dev Plugins** and enable **Reactionary**.
