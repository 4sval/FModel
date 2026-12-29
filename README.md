<p align="center"><img src=".github/logo.png" width="160" alt="CModel" /></p>

CModel - FModel that Claude can use
------------------------------------------

CModel is a fork of [FModel](https://github.com/4sval/FModel), the archive explorer for [Unreal Engine](https://www.unrealengine.com/en-US/) games. It adds a built-in [MCP](https://modelcontextprotocol.io) server, so Claude (or any other MCP client) can use the app with you: search and open assets, look at textures, export models, change settings, and use the rest of the interface.

### Credits
**All of the original work is by [Asval (4sval)](https://github.com/4sval) and the [FModel contributors](https://github.com/4sval/FModel/graphs/contributors).** CModel only adds the MCP server, a color theme and an icon on top of it. If you like the app, support the people who made it:
- [FModel](https://github.com/4sval/FModel), and its [website](https://fmodel.app), [Discord](https://fmodel.app/discord) and [donation page](https://fmodel.app/donate)
- [CUE4Parse](https://github.com/FabianFG/CUE4Parse), the library that parses UE archives and assets
- [Snooper](https://github.com/FModel/Snooper), the 3D viewer

CModel is not affiliated with or endorsed by FModel or Anthropic. Please report CModel problems here, not to the FModel team.

### Installation
1. Install the [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0) (x64).
2. Download the newest zip from the [releases](../../releases/tag/qa) and extract `CModel.exe` into its own folder.

On first launch CModel copies your FModel settings if you have any (games, AES keys, folders). FModel's own settings are not changed, and both apps can be installed side by side.

### Connecting Claude
Open the **Claude** menu in CModel.
- **Claude Code**: press *Copy command* and run it once in a terminal.
- **Claude desktop app**: press *Copy config* and add it to `claude_desktop_config.json` (Settings, Developer, Edit Config), then restart Claude. It opens CModel by itself when needed.

Then ask for what you want, for example *"find every texture with Hero in its name and export the biggest ones as PNG"*.

### What Claude can do
| | |
|---|---|
| Browse | list and load archives, search files, list folders, find references, favorite directories |
| Assets | open packages as JSON, metadata or decompiled Blueprints, read and search tabs, see textures, save tabs |
| Export | raw files, properties, textures, models, worlds, animations, audio, code, and the export session |
| Game | switch or add games, UE versions, AES keys, mappings, backups |
| App | every setting, audio player, image merger, log, restart |
| Interface | list and use any control, take screenshots, send mouse and keyboard input to CModel's windows (for the 3D viewer and file dialogs) |

### Security
The server only listens on your own computer (port 47821 by default), needs a private key created on first launch, and refuses requests coming from websites. You can turn it off, change the port or create a new key in the Claude menu, which also shows what Claude did recently.

### Building
```
git clone --recursive https://github.com/angelshalosoverme/CModel
cd CModel
dotnet publish FModel/FModel.csproj -c Release -r win-x64 --no-self-contained -p:PublishSingleFile=true
```
The code keeps the `FModel` namespace and project name to make merging upstream changes easy. The MCP server is in [`FModel/Mcp`](FModel/Mcp).

### License
CModel is licensed under [GPL-3](LICENSE), like FModel. Licenses of third-party libraries are listed in [NOTICE](NOTICE). Modified from FModel since December 29, 2026; every change is in the git history.
