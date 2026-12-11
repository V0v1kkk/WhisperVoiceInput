# Managing `WhisperVoiceInput` Presets (CLI & AI Agent Guide)

`WhisperVoiceInput` stores all settings and presets in `~/.config/WhisperVoiceInput/settings.json` (`%APPDATA%\WhisperVoiceInput\settings.json` on Windows, `~/Library/Application Support/WhisperVoiceInput/settings.json` on macOS).

To inspect, create, clone, modify, switch, or delete presets safely from the terminal or via an AI coding agent—**without ever reading or exposing raw API keys**—use the bundled F# script [`scripts/presets.fsx`](../scripts/presets.fsx).

---

## 1. Golden Rules for AI Agents

1. **Never `cat` `settings.json` directly** — it contains secret `ApiKey` and `PostProcessingApiKey` tokens in plaintext. Always inspect state via `dotnet fsi scripts/presets.fsx list` (or `--json`), which automatically redacts secrets.
2. **Inherit credentials with `--from` / `"copyFrom"`** — when creating experimental presets for an already-configured provider (e.g. cloning `"Default"` to test new models, languages, prompts, or dataset files), pass `--from "Default"` (or `"copyFrom": "Default"` in batch JSON). The script copies `ServerAddress` + `ApiKey` (or `PostProcessingApiUrl` + `PostProcessingApiKey`) internally on disk without exposing the secret key to stdout.
3. **Prefer `apply-batch` for multi-preset or multi-line prompt experiments** — avoids shell-quoting pitfalls with Cyrillic/Markdown/multiline system prompts.
4. **Restart `WhisperVoiceInput` after external edits** — the desktop app holds `settings.json` in memory while running. If `WhisperVoiceInput` is running, **do not edit fields in the open Settings UI right before/after running the script**; restart the app right after applying batch changes so the tray menu and UI reload the updated `settings.json`:
   ```bash
   # On Niri / Linux setup:
   ~/scripts/niri/restart-app.sh WhisperVoiceInput ~/scripts/niri/whisper-voice-input.sh
   ```

---

## 2. Quick CLI Commands (`scripts/presets.fsx`)

### Inspect existing presets (redacted)
```bash
# Human-readable table
dotnet fsi scripts/presets.fsx list

# Structured JSON for agents (API keys replaced by boolean "hasApiKey": true/false)
dotnet fsi scripts/presets.fsx --json list

# Show full prompt & fields of a specific preset (matched by Name or Id)
dotnet fsi scripts/presets.fsx show connection "Default"
dotnet fsi scripts/presets.fsx show post "Default"
```

### Create or update a Connection Preset (`upsert-connection`)
Matches case-insensitively by `--name`. If the preset exists, updates only the specified flags; if not, creates it.
```bash
# Clone server + API key from "Default", override model/language/prompt, and make active
dotnet fsi scripts/presets.fsx upsert-connection \
  --name "Whisper Turbo RU+EN" \
  --from "Default" \
  --model "whisper-large-v3-turbo" \
  --lang "ru" \
  --prompt "Термины: Avalonia, Akka.NET, F#, Niri, Wayland." \
  --activate
```

### Create or update a Post-Processing Preset (`upsert-post`)
```bash
# Clone LLM endpoint + API key from "Default", set custom prompt and dedicated dataset file
dotnet fsi scripts/presets.fsx upsert-post \
  --name "Clean Tech Notes" \
  --from "Default" \
  --model "gpt-4.1-mini" \
  --prompt-file ./my-prompt.txt \
  --dataset-enabled true \
  --dataset-path "/path/to/datasets/tech_notes_pairs.txt" \
  --activate
```

### Switch active preset or delete
```bash
dotnet fsi scripts/presets.fsx activate connection "Whisper Turbo RU+EN"
dotnet fsi scripts/presets.fsx activate post "Clean Tech Notes"

dotnet fsi scripts/presets.fsx delete post "Old Experiment"
```

Add `--dry-run` before any command to validate and preview the resulting table without touching disk, or `--config /path/to/settings.json` to target a custom file.

---

## 3. Declarative Batch Mode (`apply-batch`) — Best for Generating Experiment Suites

When generating a set of presets for experiments, write a temporary JSON recipe (or pipe via stdin `-`) and apply it atomically in a single run:

```bash
dotnet fsi scripts/presets.fsx apply-batch - << 'EOF'
{
  "postProcessingEnabled": true,
  "connectionPresets": [
    {
      "name": "Local Faster-Whisper (RU)",
      "serverAddress": "http://localhost:8000",
      "apiKey": "",
      "model": "deepdml/faster-whisper-large-v3-turbo-ct2",
      "language": "ru",
      "prompt": "Русская техническая речь с английскими терминами: F#, .NET, Akka, Wayland.",
      "useJsonTranscriptionResponse": true
    },
    {
      "name": "Cloud Whisper (EN)",
      "copyFrom": "Default",
      "language": "en",
      "prompt": "Software architecture, F#, functional domain modeling, distributed systems."
    }
  ],
  "postProcessingPresets": [
    {
      "name": "1. Minimal Punctuation Fix",
      "copyFrom": "Default",
      "prompt": "Исправь только явные ошибки распознавания речи, пунктуацию и регистр. Не меняй стиль и порядок слов. Верни только готовый текст без комментариев.",
      "datasetSavingEnabled": true,
      "datasetFilePath": "/path/to/datasets/exp1_minimal.txt",
      "activate": true
    },
    {
      "name": "2. Structured Markdown Prompt",
      "copyFrom": "Default",
      "prompt": "Преврати надиктованный поток мыслей в чёткий структурированный запрос для AI coding agent (Markdown, буллеты, сохраняй все технические названия дословно). Верни только итоговый текст.",
      "datasetSavingEnabled": true,
      "datasetFilePath": "/path/to/datasets/exp2_agent_prompts.txt"
    },
    {
      "name": "3. RU Dictation -> Concise English",
      "copyFrom": "Default",
      "prompt": "Translate the transcribed Russian dictation into clear, idiomatic, concise technical English. Output only the translated text.",
      "datasetSavingEnabled": false,
      "datasetFilePath": ""
    }
  ],
  "activeConnection": "Local Faster-Whisper (RU)"
}
EOF
```

---

## 4. `settings.json` Preset Schema & Invariants (Reference)

If editing JSON via another tool instead of `scripts/presets.fsx`, maintain these invariants:

- **Preset Groups**:
  - `ConnectionPresets`: non-empty array of `{ Id, Name, ServerAddress, ApiKey, Model, Language, Prompt, UseJsonTranscriptionResponse }`.
  - `PostProcessingPresets`: non-empty array of `{ Id, Name, PostProcessingApiUrl, PostProcessingModelName, PostProcessingApiKey, PostProcessingPrompt, DatasetSavingEnabled, DatasetFilePath }`.
- **Constraints**:
  - `Id`: non-empty unique string (32-char hex GUID `Guid.NewGuid().ToString("N")`).
  - `Name`: single-line (no `\r`, `\n`, `\t`), trimmed, `1..80` chars, case-insensitively unique within its group.
  - At least **1** preset must always remain in each group.
  - `PostProcessingEnabled` is a **global** top-level boolean (not inside `PostProcessingPreset`).
- **Top-Level Coherence**:
  - `ActiveConnectionPresetId` and `ActivePostProcessingPresetId` point to the active preset's `Id` in each array, and the top-level flat properties (`ServerAddress`, `Model`, …, `PostProcessingPrompt`, `DatasetSavingEnabled`, `DatasetFilePath`) mirror the active preset (`scripts/presets.fsx` synchronizes these automatically and preserves `0600` file permissions).
