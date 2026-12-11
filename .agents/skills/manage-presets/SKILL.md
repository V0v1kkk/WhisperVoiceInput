---
name: manage-presets
description: >-
  Inspect, create, clone, update, switch, and delete Connection and Post-Processing
  presets in WhisperVoiceInput's settings.json safely using scripts/presets.fsx without
  exposing secret API keys. Use whenever the user asks to generate experimental presets,
  tweak transcription/LLM prompts or models in config, or batch-manage presets.
---

# Managing WhisperVoiceInput Presets

Use [`scripts/presets.fsx`](../../../scripts/presets.fsx) (`dotnet fsi scripts/presets.fsx`) to inspect and mutate presets in `~/.config/WhisperVoiceInput/settings.json` safely.

## Workflow

1. **Read the full reference & batch schema**:
   - Load [`docs/presets-automation.md`](../../../docs/presets-automation.md) for CLI flags, `apply-batch` JSON schema, and runtime invariants.

2. **Inspect current presets without leaking API keys**:
   - Run `dotnet fsi scripts/presets.fsx --json list` (or `show connection "<Name>"` / `show post "<Name>"`).
   - **Never** dump raw `settings.json` to stdout—it contains plaintext `ApiKey` and `PostProcessingApiKey` secrets.

3. **Create or update experimental presets**:
   - Use `"copyFrom": "<ExistingPresetName>"` in `apply-batch` JSON (or `--from "<ExistingPresetName>"` on CLI) to reuse existing server URLs and secret API keys without reading them.
   - Validate complex batches first with `--dry-run`, then apply without `--dry-run`.

4. **Reload in running app**:
   - Remind the user (or run their restart wrapper if requested) to restart `WhisperVoiceInput` after external `settings.json` edits so in-memory state and tray menus pick up the new presets.
