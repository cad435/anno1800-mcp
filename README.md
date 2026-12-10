# Anno 1800 MCP

Why, you ask? Honestly, I'm not exactly sure …


MCP server for [Claude Code](https://claude.com/claude-code) that reads the live game state of Anno 1800. Runs as a small app next to the game.

> Unofficial fan project, not affiliated with Ubisoft. Single player only.
> No game graphics or data in this repo; the app reads them at runtime from your own installation.

[![M8ven Score](https://m8ven.ai/badge/mcp/cad435-anno1800-mcp-z8qy2h?v=b27aeefc33e926a389d3d01934432969)](https://m8ven.ai/mcp/cad435-anno1800-mcp-z8qy2h?s=readme)

## Features

- **Game state**: islands, residents per tier, production with problems, storage, trade routes, finances
- **World from memory**: buildings, streets and railways of all sessions
- **Rates**: production and consumption in t/min per building, per building type and per population tier, plus a live chain graph
- **Trade routes**: routes, ships and cargo from the latest autosave; measured throughput in t/min per good from the game's delivery history, with maximum, utilization and round-trip time; where a good comes from; capacity calculator
- **Docklands**: read and change trade contracts
- **Island export**: PNG, text map for agents, JSON, Anno Designer layout
- **Build**: place buildings (with rotation) and roads without mouse clicks, game rules apply (only when enabled in the app, meant for test saves)
- **Working graph**: build relationships and view them in the app, production chains and item effects from game data
- **Mods**: which mods a savegame used and what is missing
- **Lua console** for the running game

## How it works

```mermaid
flowchart LR
    CC["Claude Code"] -- "MCP over HTTP" --> APP["Anno1800Mcp app<br/>GUI + MCP server"]
    APP -- "request/response files<br/>(Documents\Anno 1800\mcp-bridge)" --> MOD
    APP -- "named pipe" --> DLL
    APP -. "reads archives at startup" .-> INST[("Game installation<br/>icons, game data")]
    subgraph GAME["Anno 1800 process"]
        MOD["Lua bridge mod<br/>runs every game tick<br/>residents, production, storage, routes"]
        PY["Game's built-in Python<br/>build events: buildings, roads"]
        DLL["Proxy python35.dll<br/>reads memory only<br/>buildings, streets, railways"]
        MOD -- "console.startScript" --> PY
    end
```

Two ways into the game: the **Lua bridge** uses the game's own script API (and starts Python scripts for building), the **native proxy DLL** reads world data straight from memory, also for sessions you are not looking at.

<p align="center">
  <img width="800" alt="Graph tab of the app showing a production chain with game icons" src="https://github.com/user-attachments/assets/961104ea-6784-41ed-b87c-6928cd3fc28c" /><br>
  <em>Graph tab: a production chain built by the agent, with icons from the game.</em>
</p>

## Setup

Tell your AI agent of choice: "Install https://github.com/cad435/anno1800-mcp"

Or set it up manually:

1. Double-click `build.cmd` (needs the .NET 10 SDK; the proxy DLL is built too if Visual Studio C++ tools are installed). Output: `out\`.
2. Start `out\app\Anno1800Mcp.exe` and add it to Claude Code: `claude mcp add --transport http anno1800 http://127.0.0.1:41800/mcp`
3. Install the Lua bridge mod with the button in the app ("Status" tab).
4. Optional, for world and export: with the game closed, rename `python35.dll` in the game folder to `python35_orig.dll` and copy `out\proxy\python35.dll` next to it. Only matches the Ubisoft Connect exe with TimeDateStamp 1731334369.

## Layout

| Folder | Content |
|---|---|
| `src/Anno1800Mcp` | App (Avalonia) with MCP server |
| `mod/` | Lua bridge mod |
| `hook/proxy` | Proxy DLL (reads memory, changes nothing) |
| `tools/` | Python analysis tools |
| `docs/` | Concept and memory structures (German) |

## License

MIT, see [LICENSE](LICENSE). Third-party libraries: [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).
