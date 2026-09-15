# LLM Prompt Logger

BepInEx debugging plugin for Silverpine 1.7.3 that records the complete
Silverpine prompt used for every LLM generation request.

## Features

- Captures API, local Kobold, and remote Kobold generation requests.
- Records the untruncated prompt with UTC timestamps, route, request number,
  character count, dialog/reasoning flags, maximum output length, and grammar.
- Writes to the normal BepInEx log and a dedicated per-session log by default.
- Excludes token-count requests so the log represents actual generations.
- Catches logging errors so prompt capture cannot interrupt model generation.
- Runs at the API handoff before endpoint replacement plugins can skip
  Silverpine's original API implementation.

The recorded text is the complete Silverpine `GenParams.prompt` at the outbound
generation boundary. An endpoint plugin may subsequently translate that prompt
into provider-specific messages or add its own compatibility instructions.

## Installation

Download the ZIP from
[Releases](https://github.com/Silverpine-Modding/Silverpine-Saelac-LLMPromptLogger/releases),
close Silverpine, and extract it into `BepInEx/plugins/`. The archive includes
the `LLMPromptLogger` directory, leaving the DLL at
`BepInEx/plugins/LLMPromptLogger/LLMPromptLogger.dll`. Alternatively, put the
standalone DLL in that directory. Keep only one installed copy and restart the
game.

The ZIP contains the Release DLL and README. It does not include game
assemblies, framework DLLs, configuration, saves, logs, prompts, or credentials.

## Output and configuration

Prompts are written to `BepInEx/LogOutput.log` and to a per-session file under
`BepInEx/LLMPromptLogs`. The configuration file is created on first launch at
`BepInEx/config/renegadex.silverpine.llmpromptlogger.cfg`.

| Section | Setting | Default | Purpose |
| --- | --- | --- | --- |
| General | Enabled | true | Capture prompts at generation boundaries. |
| Output | WriteToBepInExLog | true | Include complete prompts in `LogOutput.log`. |
| Output | WriteToFile | true | Create a dedicated prompt log for each game session. |
| Output | Directory | LLMPromptLogs | Absolute path or path relative to the BepInEx directory. |

Prompt logs can contain player dialogue, NPC memories, character descriptions,
world state, and other save data. Treat them as private debugging artifacts and
review them before sharing.

## Compatibility

- Silverpine 1.7.3
- BepInEx 5
- No Modding Tools dependency

The plugin uses process-lifetime Harmony hooks because Silverpine destroys the
initial BepInEx entry component during bootstrap. It does not modify prompts,
generation parameters, model responses, or save data.

## Build

Clone this repository into `Plugin Development/LLMPromptLogger` beneath a
Silverpine installation, then run from the game root:

```powershell
dotnet build 'Plugin Development\LLMPromptLogger\LLMPromptLogger.csproj' -c Release
```

For a standalone checkout, provide the game directory explicitly:

```powershell
dotnet build LLMPromptLogger.csproj -c Release -p:SilverpineGameDir="C:\path\to\Silverpine"
```

The plugin targets .NET Standard 2.1 and references the installed Silverpine,
BepInEx, Harmony, and Unity assemblies without redistributing them.

## Credits

Created by **Saelac and ChatGPT**.
