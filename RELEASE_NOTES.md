# LLM Prompt Logger 1.0.0

Created by **Saelac and ChatGPT**.

## Features

- Log the complete Silverpine prompt for every API, local Kobold, and remote
  Kobold generation request.
- Include timestamps, request and route metadata, prompt length, dialog and
  reasoning flags, output length, and grammar.
- Write prompts to both `BepInEx/LogOutput.log` and a dedicated per-session log
  under `BepInEx/LLMPromptLogs` by default.
- Exclude token-count serialization from generation logs.
- Capture API prompts even when an endpoint replacement plugin skips the
  original Silverpine API implementation.
- Keep all logging failures isolated from LLM generation.

## Requirements

- Silverpine 1.7.3
- BepInEx 5

## Installation

Close Silverpine and extract `LLMPromptLogger-1.0.0.zip` into
`BepInEx/plugins/`; the archive includes the `LLMPromptLogger` directory.
Alternatively, place the standalone `LLMPromptLogger.dll` in
`BepInEx/plugins/LLMPromptLogger/`. Keep only one installed copy, then restart
the game.

The package contains only the Release DLL and README. No game assemblies,
framework DLLs, configuration, saves, logs, prompts, or credentials are
included.

## Validation

- Release build completed with zero warnings and zero errors.
- The installed DLL and release asset were verified byte-for-byte.
- Runtime prompt capture still requires an in-game generation test.

## SHA-256

- `LLMPromptLogger.dll`: `D9A6A36FAA91CD6267CA72D7849A62800FC489AD747C688E7F4D96342A42FDC2`
- `LLMPromptLogger-1.0.0.zip`: `9CB7F2CE39499D1E66441A2922220E39FD0B5E830C95ABD6C306FE2397A6DC63`
