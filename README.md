# LLM Prompt Logger 1.0.1

BepInEx debugging plugin for Silverpine 1.7.3 that records the complete
Silverpine prompt used for every LLM generation request.

## Features

- Captures API, local Kobold, and remote Kobold generation requests.
- Records the untruncated prompt with UTC timestamps, route, request number,
  character count, dialog/reasoning flags, maximum output length, and grammar.
- Writes to the normal BepInEx log and a dedicated per-session log by default.
- Excludes token-count requests, even when Silverpine reuses a failed request.
- Catches logging errors so prompt capture cannot interrupt model generation.
- Runs at the API handoff before endpoint replacement plugins can skip
  Silverpine's original API implementation.

The recorded text is the complete Silverpine `GenParams.prompt` at the outbound
generation boundary. An endpoint plugin may subsequently translate that prompt
into provider-specific messages or add its own compatibility instructions.
Each new Silverpine generation attempt gets a separate entry. An entry
doesn't guarantee successful delivery. Retries inside the provider are
invisible to this logger.

## Installation

Download the ZIP from
[Releases](https://github.com/Silverpine-Modding/Silverpine-Saelac-LLMPromptLogger/releases),
close Silverpine, and extract it into `BepInEx/plugins/`. The archive includes
the `LLMPromptLogger` directory, leaving the DLL at
`BepInEx/plugins/LLMPromptLogger/LLMPromptLogger.dll`. Alternatively, put the
standalone DLL in that directory. Keep only one installed copy and restart the
game.

For an existing installation, replace the DLL in its current location.
Version 1.0.1 keeps the same configuration keys, defaults and prompt markers.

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

For the lowest overhead, leave `WriteToFile` enabled and set
`WriteToBepInExLog` to `false`. This also keeps the logger's copy of your
prompts out of the shared console and game log. Save edits before launching the
game or use a configuration manager that reloads BepInEx settings.

The first captured request starts a background file writer. It flushes each
entry, closes the file when logging is disabled, and retries on the next
request after an I/O error. Already queued entries keep their original
destination. BepInEx listeners run on the calling thread.

If the disk falls more than 128 entries behind, the plugin reports the overflow
and skips new file entries until space is available. The BepInEx output stays
independent. Normal shutdown waits up to two seconds for the queue. A forced
exit, timeout or disk error can leave the final log incomplete.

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

## Verification

From the project directory on Windows, run the following with PowerShell 7,
the .NET 9 SDK/runtime and .NET Framework 4.8 reference assemblies installed.

```powershell
pwsh -NoProfile -File Tests/Check.ps1
```

For a separate checkout, pass `-SilverpineGameDir "C:\path\to\Silverpine"`.
The checks use the installed Mono runtime, Harmony and game assemblies with
synthetic prompts, temporary files and a simulated HTTP handler. The host
doesn't start Unity, so Mono may report unresolved native Unity calls while
compiling unused code paths. The script also measures formatting allocations
in .NET. No game launch, save or model service is required.

## Credits

Created by **Saelac and ChatGPT**.
