# WhisperVoiceInput

![WhisperVoiceInput Logo](/WhisperVoiceInput/Assets/lecturer-white.png)

A cross-platform desktop application that records audio and transcribes it to text using OpenAI's Whisper API or compatible services. 
Perfect for dictation, note-taking, and accessibility.

## Disclaimer

The project is a tool for fulfilling my personal needs. 
I use Linux + Wayland and the tool has been tested only on this platform.

It supports only OpenAI compatible Whisper API.
Supported output methods you can find down below.

Feel free to fork the project and make it compatible with your needs.
PRs are welcome.

## What's new - Connection & Post-Processing Presets (December 2026)

Added two independent preset systems for quickly switching between transcription providers/models and LLM post-processing pipelines:

- **Connection Presets**: Switch Server Address, API Key, Model, Language, Prompt, and JSON response mode together as a single unit
- **Post-Processing Presets**: Switch LLM API URL, Model Name, API Key, Post-Processing Prompt, and Dataset Saving settings (enabled flag + file path) together, while keeping the master **Enable Post-Processing** toggle global
- **Settings UI**: Compact Wayland-friendly preset bar (`ComboBox`, `New`, `Copy`, and `⋯` menu with inline `Rename` and inline `Delete…` confirmation), live auto-save to the active preset, and automatic `Esc` rollback for unconfirmed `New`/`Copy` drafts
- **System Tray Quick-Switch**: Submenus show the active preset name directly in the tray header (`Connection: <Name>`, `Post-Processing: <Name>`), support radio switching synced live with the Settings window, and include an `Enable Post-Processing` checkbox right in the tray menu
- **Automatic Migration & Security**: Existing `settings.json` files migrate automatically into `"Default"` presets with a one-time `settings.json.pre-presets.bak` backup, atomic writes preserving `0600` Unix permissions, and API key/prompt redaction in diagnostics and logs
- **CLI & Agent Automation**: Bundled zero-dependency F# script [`scripts/presets.fsx`](scripts/presets.fsx) and guide [`docs/presets-automation.md`](docs/presets-automation.md) for safe scripted/batch preset management without exposing API keys

## What's new - Avalonia 12.1.0 & native Wayland (July 2026)

Migrated from Avalonia 11.2.4 to **Avalonia 12.1.0** with native Wayland backend support:

- **Native Wayland**: Uses `Avalonia.Wayland` with OpenGL ES profiles preferred on Wayland and X11 (avoids NVIDIA/EGL issues on recent drivers)
- **Clipboard without splash window**: Avalonia's platform clipboard is used directly; the hidden notification-window workaround is no longer needed
- **ReactiveUI package split**: `Avalonia.ReactiveUI` replaced by `ReactiveUI.Avalonia` 12.x; UI thread scheduling uses `AvaloniaScheduler.Instance`
- **Centralized versions**: Avalonia package versions are defined in `Directory.Build.props` (`AvaloniaVersion=12.1.0`, `ReactiveUIAvaloniaVersion=12.0.3`)

**Troubleshooting environment variable** (Wayland only):

```bash
# Force software (shm) rendering if EGL/GPU init fails
WHISPERVOICEINPUT_WAYLAND_SOFTWARE=1 dotnet run --project WhisperVoiceInput/WhisperVoiceInput.csproj
```

## What's new - Cancel & Reprocess (July 2026)

Added the ability to cancel an active pipeline and reprocess the last recording:

- **Cancel**: Stop any active pipeline stage immediately from the tray menu or via socket command (`transcribe_cancel`)
- **Reprocess**: Re-run transcription on the last recording without re-recording (requires "Keep Last Recording" setting)
- **Keep Last Recording** setting: Retains the audio file after pipeline completion or cancellation for reprocessing
- Session ID mechanism ensures no actor name collisions or stale events during rapid cancel/reprocess cycles

## What's new - Audio backend migration to SoundFlow (May 2026)

Replaced `OpenTK.Audio.OpenAL` + `NAudio` + `NAudio.Lame.CrossPlatform` with [SoundFlow](https://github.com/LSXPrime/SoundFlow) + `SoundFlow.Codecs.FFMpeg`.

Key changes:
- No more system-level dependencies for audio capture or MP3 encoding (no OpenAL, no LAME)
- All native libraries (miniaudio + FFmpeg) are bundled inside the application binary
- Dramatically simplified audio recording code (event-driven instead of manual polling loop)
- Cross-platform MP3 encoding works out of the box on all platforms

## What’s new (major refactor) - 10.08.2025

The backend was rewritten to an actor-based architecture using Akka.NET and the pipeline was extended with optional AI post‑processing and dataset saving. 
Comprehensive unit and integration tests were added.

Key changes:
- Akka.NET actor model with a supervised pipeline and clear FSM states
- Frozen settings per session, stashing updates while processing
- Observer actor exposes a reactive stream for UI state updates
- Optional post‑processing via Microsoft.Extensions.AI (OpenAI‑compatible)
- Optional dataset saving (original → processed pairs) when post‑processing is enabled
- Robust error handling and retries per actor (configurable policy)
- Tests: FSM/unit, pipeline integration with deterministic timing, and error scenarios

## Features

- Audio Recording: Capture audio from selected microphone (system default or user‑selected)
- Speech-to-Text Transcription: Convert speech to text using OpenAI's Whisper API or compatible services
- Multiple Output Options:
  - Copy to clipboard (Avalonia platform clipboard; works on Wayland/X11/Windows without a hidden helper window)
  - Use `wl-copy` for Wayland systems
  - Type text directly using `ydotool`
  - Type text directly using `wtype`
  - Insert via Wayland IME (`zwp_input_method_v2` protocol) with configurable fallback and optional dual-output mode
  - None (skip output; useful when a completion hook handles the result)
- System Tray Integration: Monitor recording status with color-coded tray icon
- Unix Socket Control: Control the application via command line scripts
- Configurable Settings & Presets:
  - Independent **Connection Presets** (API endpoint, key, model, language, prompt, JSON response mode) and **Post-Processing Presets** (LLM URL, model, key, prompt, per-preset dataset file)
  - Quick preset switching and Post-Processing toggle directly from the System Tray menu
  - Scriptable CLI/batch preset management via [`scripts/presets.fsx`](scripts/presets.fsx) (see [`docs/presets-automation.md`](docs/presets-automation.md))
- Optional Post‑Processing: Improve text with an LLM via Microsoft.Extensions.AI
- Optional Dataset Saving (for ML datasets): Append original and processed pairs when post‑processing is enabled (see Configuration → Dataset Saving)
- Completion Hook (optional): Run an arbitrary shell command after transcription/post‑processing succeeds (see Configuration → Completion Hook)
- Safety Timeouts (optional): Hard cut‑offs for Recording, Transcribing, Post‑Processing steps
- Cancel Active Pipeline: Stop the current recording/transcription/post-processing from the tray menu or via socket
- Reprocess Last Recording: Re-run the transcription pipeline on the last audio file without re-recording

## Roadmap

- [ ] Add realtime transcription (streaming API)
- [x] Test MacOS support and update docs
- [x] Add shortcut support
- [x] Add more post-processing options
- [x] Cancel active pipeline and reprocess last recording

## Requirements

- **For Linux:** `socat` (for socket control)
- **For Wayland clipboard support:** `wl-copy`
- **For typing output:** `ydotool` or `wtype`
- **For Wayland IME output:** a compositor supporting `zwp_input_method_manager_v2` (sway, niri, Hyprland, etc.)
- **OpenAI API key** or compatible Whisper API endpoint
  - OpenAI base URL: `https://api.openai.com`
  - OpenAI model name: `whisper-1`
  - Self-hosted servers often use Whisper Large variants (e.g., faster‑whisper). The UI defaults use a large model name. Adjust to `whisper-1` if you call OpenAI directly.

> **Note:** Audio capture and MP3 encoding are handled by bundled native libraries (miniaudio + FFmpeg via SoundFlow). No system-level audio dependencies (OpenAL, LAME) are required.

## Installation

### Prerequisites

- .NET 9.0 SDK (for building from source)

### From Source

1. Clone the repository:
   ```bash
   git clone https://github.com/yourusername/WhisperVoiceInput.git
   cd WhisperVoiceInput
   ```

2. Build the application:
   ```bash
   dotnet build -c Release
   ```

3. Run the application:
   ```bash
   dotnet run --project WhisperVoiceInput/WhisperVoiceInput.csproj
   ```

### Pre-built Binaries

Download the latest release from the [Releases](https://github.com/V0v1kkk/WhisperVoiceInput/releases) page.

### macOS Installation

The macOS release is packaged as a `.app` bundle inside a zip archive. Since the app is not signed with an Apple Developer certificate, macOS Gatekeeper will block it by default.

To install and run:

1. Download and extract the `.zip` for your architecture (`osx-arm64` for Apple Silicon, `osx-x64` for Intel)
2. Move `WhisperVoiceInput.app` to your Applications folder (or any preferred location)
3. Remove the quarantine attribute (required, since the app is not notarized):
   ```bash
   xattr -rd com.apple.quarantine /Applications/WhisperVoiceInput.app
   ```
4. Double-click `WhisperVoiceInput.app` to launch

On macOS versions before 15.1, you can alternatively right-click the app, select "Open", and confirm in the dialog. On macOS 15.1+ the `xattr` command above is the reliable method.

## Configuration

On first run, the application creates a configuration directory at:
```
~/.config/WhisperVoiceInput/ (Linux/macOS)
%APPDATA%\WhisperVoiceInput\ (Windows)
```

### Presets (Connection & Post-Processing)

Both **Connection Settings** and **Post-Processing Settings** include an independent **Preset** selector bar:

- **Live Auto-Save**: Edits immediately update the currently selected preset. Click **Copy** before experimenting to keep your working preset intact.
- **Inline Actions (Wayland-friendly)**: Use **New** or **Copy** to create/duplicate a preset (press `Enter` to confirm the name, or `Esc` immediately to discard an unconfirmed draft). Open **⋯** for inline **Rename** and inline **Delete…** confirmation (at least one preset always remains).
- **Tray Menu**: Switch Connection or Post-Processing presets—and toggle **Enable Post-Processing**—directly from the system tray submenus.
- **Migration**: Existing `settings.json` files are automatically migrated into `"Default"` presets on first launch, saving a one-time backup at `settings.json.pre-presets.bak`.
- **CLI / Batch Automation**: Use `dotnet fsi scripts/presets.fsx` to list, clone (inheriting API keys safely via `--from`), update, or batch-apply presets from JSON. See [`docs/presets-automation.md`](docs/presets-automation.md).

### API Configuration

1. Open the settings window by clicking on the tray icon
2. Enter your OpenAI API key or configure a compatible endpoint
3. Select the Whisper model
   - OpenAI: `whisper-1`
   - Self-hosted: a Faster-Whisper model name (e.g., `whisper-large-v3`)
4. Set your preferred language (e.g., "en")
5. Optionally add a prompt to guide the transcription

### Audio Input Device Selection

- In Settings → Audio Settings, use the “Input Device” dropdown to choose a microphone:
  - `System default` uses your OS default input device.
  - Or select a specific device from the list.
- Click “Refresh” to enumerate devices on demand (keeps startup/settings opening light‑weight).
  - Under the hood, the app queries capture devices via the miniaudio backend (WASAPI/CoreAudio/ALSA/PulseAudio).
- The selection is saved as a plain string setting (`PreferredCaptureDevice`).
  - Empty value means `System default`.
- If the preferred device is unavailable at runtime, the recorder automatically falls back to the system default.

### Audio Format

Choose between MP3 (compressed) and WAV (uncompressed) format:
- **MP3** (default): Smaller temporary files, works on all platforms (encoding handled by bundled FFmpeg)
- **WAV**: Uncompressed format, slightly larger temporary files (automatically cleaned up)
- No quality difference for Whisper API recognition

To switch format, use the "Audio Format" toggle in Settings.

### Keep Last Recording

When enabled, the temporary audio file is retained after pipeline completion, cancellation, or error instead of being deleted. This allows reprocessing the same recording without re-recording.

- Enable in Settings → Audio Settings → "Keep Last Recording" toggle
- The retained file is stored in the system temp directory (`<TempPath>/WhisperVoiceInput/` — e.g. `/tmp/WhisperVoiceInput/` on Linux, `%TEMP%\WhisperVoiceInput\` on Windows) and is cleaned up when:
  - A new recording starts (replaces the old retained file)
  - The setting is toggled off (file deleted immediately)
  - The application exits
- When both "Save Audio File" and "Keep Last Recording" are enabled, the file is **copied** (not moved) so both the saved copy and the reprocessable original remain

### Output Configuration

Choose your preferred output method:
- Clipboard (Avalonia platform API — no helper window required)
- wl-copy (Wayland)
- ydotool (types the text)
- wtype (types the text)
- Wayland IME — direct text insertion via the `zwp_input_method_v2` protocol. Works on wlroots-based compositors (sway, niri, Hyprland). When IME commit is not possible (no focused text field, unsupported compositor), the app uses a configurable fallback method. The fallback defaults to `wl-copy` and can be changed in the UI to any other output method (including None). An optional "Also run fallback on success" checkbox makes the fallback execute unconditionally — useful for keeping text in the clipboard for later reuse even when IME insertion succeeds.
- None (do nothing — skip output entirely; useful when a completion hook handles the result)

On Linux Wayland, **Restart Wayland IME** in the tray reconnects the input method without losing the recording retained for Reprocess. The command is enabled while idle with **Insert via Wayland IME** selected.

After a connection loss, if the replacement connection has never received a text field activation, the next dictation tries one fresh connection and waits up to 400 ms for activation. Automatic recovery is limited to once every 30 seconds. An ordinary unfocused field uses the configured fallback directly. If delivery may already have started, clipboard fallback can still copy the full text, but simulated typing is skipped to avoid duplicates.

### Post-Processing (optional)

- Enable to improve transcriptions via Microsoft.Extensions.AI
- Endpoint and model are OpenAI‑compatible (OpenAI or local LLM gateways)
- Defaults in the app may point to a local endpoint and model (e.g., Ollama `http://localhost:11434` with `llama3.2`); adjust as needed
- Provide API key if your endpoint requires it

### Safety Timeouts (optional)

- Three independent limits in minutes: Recording, Transcribing, Post‑Processing
- Each timeout can be enabled via a toggle and a minutes spinner (minimum 1 minute)
- Semantics:
  - Value > 0: timeout is enabled; the corresponding actor schedules a self‑timeout message
  - Value ≤ 0 (internally stored as -1): timeout is disabled
- Behavior on timeout:
  - The actor throws `UserConfiguredTimeoutException` which is treated as unrecoverable by supervision (no retries)
  - For Recording and Transcribing, the current audio file is deleted to avoid leaving temporary files behind

### Dataset Saving (optional)

Build your own training datasets from the pipeline output.

- Availability: Only works when Post‑Processing is enabled
- Format per entry:
  ```
  <original text>
  -
  <processed text>
  ---
  ```
- How to enable:
  1. In Settings, enable Post‑Processing
  2. Turn on "Save dataset"
  3. Choose the target file path (created if missing)
  4. Run the pipeline; after post‑processing, an entry is appended asynchronously
- Notes:
  - Appends are non-blocking and won’t stall the UI
  - Success and errors are logged
  - Ensure the chosen location is writable by your user

### Completion Hook (optional)

Run an arbitrary shell command after the transcription (or post‑processing, if enabled) succeeds. The hook runs in the background (fire‑and‑forget) and does not block the pipeline.

- **Shell detection**: The system shell is auto‑detected — `$SHELL` on Linux/macOS (falls back to `/bin/sh`), `COMSPEC` on Windows (falls back to `cmd.exe`). No manual configuration needed.
- **Placeholder**: Use `{{RESULT}}` anywhere in the command to insert the transcription result. The value is automatically shell‑escaped (POSIX single‑quote style) to prevent injection.
- **How to enable**:
  1. In Settings → Hooks, toggle the Completion Hook on
  2. Enter a shell command (e.g., `notify-send -t 3000 'Transcription complete'`)
  3. Optionally include `{{RESULT}}` to pass the transcribed text to the command
- **Example — desktop notification with result on Linux**:
  ```
  notify-send --urgency=low -i info -a "WhisperVoiceInput" -t 3000 "Transcription finished" {{RESULT}}
  ```
- **Notes**:
  - The hook only fires on successful completion, not on errors
  - Errors during hook execution are logged but do not affect the pipeline
  - Combine with the "None" output option if you want the hook to be the sole consumer of the result

### Self-Hosted Whisper API

I personally use [Speaches](https://github.com/speaches-ai/speaches) as a self-hosted Whisper API.

An example of docker-compose file for GPU enhanced version of Speaches:
```yaml
  speaches:
    image: ghcr.io/speaches-ai/speaches:0.7.0-cuda # https://github.com/speaches-ai/speaches/pkgs/container/speaches/versions?filters%5Bversion_type%5D=tagged
    container_name: speaches
    restart: unless-stopped
    ports:
      - "1264:8000"
    volumes:
      - ./speaches_cache:/home/ubuntu/.cache/huggingface/hub
    environment:
      - ENABLE_UI=false
      - WHISPER__TTL=-1 # default TTL is 300 (5min), -1 to disable, 0 to unload directly, 43200=12h
      - WHISPER__INFERENCE_DEVICE=cuda
      - WHISPER__COMPUTE_TYPE=float16
      - WHISPER__MODEL=deepdml/faster-whisper-large-v3-turbo-ct2 # uses ~2.5Gb VRAM in CUDA version
      #- WHISPER__MODEL=Systran/faster-whisper-large-v3
      - WHISPER__DEVICE_INDEX=1
      - ALLOW_ORIGINS=[ "*", "app://obsidian.md" ]
      - API_KEY=sk-1234567890
      - LOOPBACK_HOST_URL=yourdomain.com
    deploy:
      resources:
        reservations:
          devices:
            - driver: nvidia
              count: all
              capabilities: [gpu]
```

## Usage

### GUI Usage

1. Click the tray icon to start/stop recording
2. When recording, the icon turns yellow
3. During transcription/post‑processing/saving, the icon turns light blue
4. On success, the icon briefly turns green and the text is output per your settings
5. On error, the icon turns red and a tooltip shows details
6. **Cancel** (tray menu): Stops the active pipeline immediately. Enabled only when a pipeline is running. If "Keep Last Recording" is on, the audio file is retained for reprocessing
7. **Reprocess** (tray menu): Re-runs transcription on the retained audio file. Enabled only when idle, a retained file exists, and "Keep Last Recording" is on

### Command Line Control

The application can be controlled via a Unix socket. Two scripts are provided in the repo root:

- `transcribe_toggle_simplified.sh` (simple)
- `transcribe_toggle.sh` (enhanced checks)

Make the scripts executable:
```bash
chmod +x transcribe_toggle_simplified.sh transcribe_toggle.sh
```

Run to toggle recording:
```bash
./transcribe_toggle_simplified.sh
```

Additional socket commands (send via `socat`):
```bash
# Cancel the active pipeline
echo "transcribe_cancel" | socat - UNIX-CONNECT:/tmp/WhisperVoiceInput/pipe

# Reprocess the last recording
echo "transcribe_reprocess" | socat - UNIX-CONNECT:/tmp/WhisperVoiceInput/pipe
```

## Keyboard Shortcuts

Global hotkey support is available on Windows, macOS, and Linux X11. It is automatically disabled on Wayland. Configure the hotkey in Settings → Global Hotkey by focusing the field and pressing your desired combination. A Reset button clears it.

**Note for macOS users:** Global hotkeys are fully supported through the SharpHook library. No additional setup required.

> Shortcuts are implemented with the [SharpHook](https://sharphook.tolik.io/) library. 
> Check its documentation for platform-specific limitations.

On Wayland, use the provided toggle scripts and bind them in your DE (examples below).

### GNOME Example:
```bash
gsettings set org.gnome.settings-daemon.plugins.media-keys custom-keybindings "['/org/gnome/settings-daemon/plugins/media-keys/custom-keybindings/custom0/']"
gsettings set org.gnome.settings-daemon.plugins.media-keys.custom-keybinding:/org/gnome/settings-daemon/plugins/media-keys/custom-keybindings/custom0/ name "Toggle WhisperVoiceInput"
gsettings set org.gnome.settings-daemon.plugins.media-keys.custom-keybinding:/org/gnome/settings-daemon/plugins/media-keys/custom-keybindings/custom0/ command "/path/to/transcribe_toggle_simplified.sh"
gsettings set org.gnome.settings-daemon.plugins.media-keys.custom-keybinding:/org/gnome/settings-daemon/plugins/media-keys/custom-keybindings/custom0/ binding "<Ctrl><Alt>w"
```

### KDE Example:
1. System Settings > Shortcuts > Custom Shortcuts
2. Add a new shortcut
3. Set the command to `/path/to/transcribe_toggle_simplified.sh`
4. Assign a keyboard shortcut

## Troubleshooting

Local [Seq server](https://datalust.co/seq) is supported and should be reachable on `http://localhost:5341`.

### Recording Issues

- Ensure your microphone is properly connected and set as the default input device
- Check system permissions for microphone access
- On macOS: grant microphone access in System Settings > Privacy & Security > Microphone

### Transcription Issues

- Verify your API key is correct (if required by your endpoint)
- Check your internet connection
- Ensure the server address is correct
- Try a different Whisper model (smaller models may be faster but less accurate)
- If transcription fails while parsing the server response, try **Request JSON transcription responses** under **Connection Settings**. Use this as a workaround for response-format compatibility issues, including those encountered with LiteLLM.
  This explicitly requests `response_format=json`, including when Prompt is empty. The app uses the full transcript from `text`; segment and word timestamps are not used in its output. The setting is off by default and is stored as `UseJsonTranscriptionResponse`.

### Post‑Processing Issues

- Verify endpoint URL, model, and API key
- If using a local LLM gateway, confirm it’s running and reachable

### Socket Control Issues

- Ensure the application is running
- Check if the socket file exists at `/tmp/WhisperVoiceInput/pipe`
- Verify `socat` is installed: `sudo apt install socat`

### Wayland / Rendering Issues

- On Wayland with NVIDIA or other EGL-problematic setups, the app prefers OpenGL ES profiles automatically
- If the window fails to appear or rendering crashes during startup, try software rendering:
  ```bash
  WHISPERVOICEINPUT_WAYLAND_SOFTWARE=1 dotnet run --project WhisperVoiceInput/WhisperVoiceInput.csproj
  ```
- On X11/macOS/Windows, the Wayland-specific options and environment variable are ignored; the app uses the standard platform backend

## Logs

On Linux/macOS: `~/.config/WhisperVoiceInput/logs/`
On Windows: `%APPDATA%\WhisperVoiceInput\logs\`

## Architecture (actor-based)

Actors and responsibilities:
- MainOrchestratorActor (FSM): Coordinates the pipeline (Idle → Recording → Transcribing → PostProcessing → Saving). Supervises children, freezes settings per session, stashes settings updates, notifies UI via Observer. Fires the optional completion hook before result saving. Handles `CancelPipelineCommand` (from any non-Idle state) and `ReprocessCommand` (from Idle, re-enters Transcribing with retained audio). Uses session IDs for unique child actor names and stale event filtering.
- AudioRecordingActor: Records audio via SoundFlow (miniaudio backend) and encodes to MP3 or WAV (based on user setting). Emits AudioRecordedEvent. Respects `KeepLastRecording` setting to skip file deletion on error/timeout.
- TranscribingActor: Calls `{ServerAddress}/v1/audio/transcriptions` with model/language/prompt (async via PipeTo). Emits TranscriptionCompletedEvent. Handles temp file cleanup/move; copies (instead of moving) when both `SaveAudioFile` and `KeepLastRecording` are enabled.
- PostProcessorActor (optional): Uses Microsoft.Extensions.AI to enhance text. Emits PostProcessedEvent.
- ResultSaverActor: Outputs final text per selected strategy (clipboard, wl-copy, ydotool, wtype, Wayland IME with configurable fallback, or none). Emits ResultSavedEvent.
- ObserverActor: Bridges actor system to UI with IObservable<StateUpdatedEvent> and IObservable<ReprocessAvailableEvent>.
- SocketListenerActor (Linux): Listens on `/tmp/WhisperVoiceInput/pipe` and forwards `transcribe_toggle`, `transcribe_cancel`, `transcribe_reprocess` to the orchestrator.

Interfaces:
- IPipelineController: Exposes `Reprocess()` and `CancelPipeline()` for UI commands (implemented by ActorSystemManager)

Primary messages:
- Commands: ToggleCommand, UpdateSettingsCommand, RecordCommand, StopRecordingCommand, TranscribeCommand(audioPath), PostProcessCommand(text), ReprocessCommand, CancelPipelineCommand, StartListeningCommand, StopListeningCommand, GetStateObservableCommand, GetReprocessObservableCommand
- Events: AudioRecordedEvent, RecordingStartedEvent, TranscriptionCompletedEvent(Text, SessionId), PostProcessedEvent(ProcessedText, SessionId), ResultAvailableEvent, ResultSavedEvent(Text, SessionId), StateUpdatedEvent, ReprocessAvailableEvent(IsAvailable), StateObservableResult, ReprocessObservableResult

## Testing

A dedicated test project validates the actor pipeline.

- FSM/Unit tests for `MainOrchestratorActor` transitions and messaging
- Pipeline integration tests using `TestScheduler` for deterministic timing
- Error scenario tests (network timeouts, auth failures, file not found, multi‑error cases)
- Dataset saving behavior with and without post‑processing
- Completion hook pipeline tests (hook enabled/disabled, combined with None output type)
- Cancel pipeline tests (from each FSM state, file retention, unstashing)
- Reprocess tests (happy path, guards, chained reprocess, settings freeze)
- Keep Last Recording tests (file lifecycle, copy vs move, frozen settings, toggle-off cleanup)
- Stale session event tests (session ID filtering, stale event rejection)
- Actor naming tests (name collision prevention across rapid cancel/reprocess cycles)
- AudioRecordingActor tests (TryDeleteFile gating by KeepLastRecording)
- ApplicationViewModel tests (IsPipelineBusy, command canExecute, execute-body guards)
- `ShellHelper` unit tests (shell escaping, placeholder substitution)
- Clipboard service tests (`ClipboardServiceTests`, `ResultSaverOutputTests`)

Project layout (simplified):
```
WhisperVoiceInput.Tests/
  Actors/
    MainOrchestratorActorTests.cs
    PipelineIntegrationTests.cs
    SpecificErrorScenariosTests.cs
    CompletionHookTests.cs
    CancelPipelineTests.cs
    ReprocessTests.cs
    KeepLastRecordingTests.cs
    StaleSessionEventTests.cs
    ActorNamingTests.cs
    AudioRecordingActorTests.cs
  ViewModels/
    ApplicationViewModelTests.cs
  Helpers/
    ShellHelperTests.cs
  TestBase/
    AkkaTestBase.cs
  TestDoubles/
    ... (probes, mocks, configurable error actors)
```

## Diagrams

### Data Flow

```mermaid
flowchart LR
    UI["UI / ViewModels"] -- Toggle --> Orchestrator["MainOrchestratorActor (FSM)"]
    UI -- Cancel --> Orchestrator
    UI -- Reprocess --> Orchestrator
    SettingsService -- UpdateSettingsCommand --> Orchestrator

    Orchestrator -- RecordCommand --> Audio["AudioRecordingActor"]
    Audio -- AudioRecordedEvent --> Orchestrator
    Audio -- (self) RecordingTimeout --> Audio

    Orchestrator -- TranscribeCommand --> Trans["TranscribingActor"]
    Trans -- TranscriptionCompletedEvent --> Orchestrator
    Trans -- (self) TranscriptionTimeout --> Trans

    Orchestrator -- PostProcessCommand --> Post["PostProcessorActor (optional)"]
    Post -- PostProcessedEvent --> Orchestrator
    Post -- (self) PostProcessingTimeout --> Post

    Orchestrator -. "Completion Hook (fire & forget)" .-> Hook["Shell Process (optional)"]
    Orchestrator -- ResultAvailableEvent --> Saver["ResultSaverActor"]
    Saver -- ResultSavedEvent --> Orchestrator

    Orchestrator -- StateUpdatedEvent --> Observer["ObserverActor"]
    Orchestrator -- ReprocessAvailableEvent --> Observer
    Observer -- StateObservableResult --> UI
    Observer -- ReprocessObservableResult --> UI

    Socket["SocketListenerActor (/tmp/WhisperVoiceInput/pipe)"] -- "toggle / cancel / reprocess" --> Orchestrator
```

### Supervision (runtime)

```mermaid
flowchart TD
    subgraph user["/user/"]
      Orchestrator[MainOrchestratorActor]
      Observer[ObserverActor]
      subgraph SocketSup["SocketSupervisorActor"]
        SocketListener[SocketListenerActor]
      end
    end

    Orchestrator --> Audio[AudioRecordingActor]
    Orchestrator --> Trans[TranscribingActor]
    Orchestrator --> Post[PostProcessorActor]
    Orchestrator --> Saver[ResultSaverActor]

    Note["Note: SocketSupervisorActor exists but current listener is created as top-level sibling under /user."]
```

### FSM States

```mermaid
stateDiagram-v2
    [*] --> idle
    idle --> recording: ToggleCommand
    idle --> transcribing: ReprocessCommand (retained file)
    recording --> transcribing: AudioRecordedEvent
    transcribing --> postprocessing: TranscriptionCompletedEvent
    postprocessing --> saving: PostProcessedEvent
    transcribing --> saving: (post-processing disabled)
    saving --> idle: ResultSavedEvent

    recording --> idle: CancelPipelineCommand
    transcribing --> idle: CancelPipelineCommand
    postprocessing --> idle: CancelPipelineCommand
    saving --> idle: CancelPipelineCommand

    recording --> idle: error after retries or user timeout
    transcribing --> idle: error after retries or user timeout
    postprocessing --> idle: error after retries or user timeout
    saving --> idle: error after retries
```

### Sequence (happy path + error path)

```mermaid
sequenceDiagram
    participant User as User
    participant UI as UI/ViewModel
    participant Orch as MainOrchestrator
    participant Aud as AudioRecording
    participant Tr as Transcribing
    participant PP as PostProcessing
    participant Sav as ResultSaver
    participant Obs as Observer

    User->>UI: Toggle
    UI->>Orch: ToggleCommand
    Orch->>Aud: RecordCommand
    Aud-->>Orch: AudioRecordedEvent
    Orch->>Tr: TranscribeCommand
    alt Success
        Tr-->>Orch: TranscriptionCompletedEvent(text)
        alt Post-processing enabled
            Orch->>PP: PostProcessCommand(text)
            PP-->>Orch: PostProcessedEvent(processed)
            Orch->>Sav: ResultAvailableEvent(processed)
        else Disabled
            Orch->>Sav: ResultAvailableEvent(text)
        end
        Sav-->>Orch: ResultSavedEvent
        Orch-->>Obs: StateUpdatedEvent(Success)
    else Cancel
        User->>UI: Cancel
        UI->>Orch: CancelPipelineCommand
        Orch->>Orch: Stop child actors, retain file if KeepLastRecording
        Orch-->>Obs: StateUpdatedEvent(Error, "Cancelled by user")
        Orch-->>Obs: ReprocessAvailableEvent(true)
    else Error
        Note over Tr,Orch: Error at any stage (recording/transcribing/post-processing/saving)
        Orch-->>Obs: StateUpdatedEvent(Error, details)
        Orch->>Orch: Cleanup and transition to Idle
    end
    Obs-->>UI: IObservable<StateUpdatedEvent>

    opt Reprocess (after cancel/error with retained file)
        User->>UI: Reprocess
        UI->>Orch: ReprocessCommand
        Orch->>Tr: TranscribeCommand(retained audio)
        Note over Orch,Sav: Pipeline continues from Transcribing (skips Recording)
    end
```

## License

[MIT License](LICENSE)

## Acknowledgements

- [OpenAI Whisper](https://github.com/openai/whisper) - Speech recognition model
- [Avalonia UI](https://avaloniaui.net/) - Cross-platform UI framework
- [ReactiveUI](https://www.reactiveui.net/) - MVVM framework
- [SoundFlow](https://github.com/LSXPrime/SoundFlow) - Cross-platform audio engine (miniaudio + FFmpeg)
- [Akka.NET](https://getakka.net/) — Actor framework
- [Microsoft.Extensions.AI](https://learn.microsoft.com/en-us/dotnet/ai/microsoft-extensions-ai) — AI abstractions for post‑processing
- [SharpHook](https://sharphook.tolik.io/) — Global hotkey support
