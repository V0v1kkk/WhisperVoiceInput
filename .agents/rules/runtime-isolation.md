# Local Runtime & UI Safety Rules

- **Protect live running instances**: `WhisperVoiceInput` is often running actively on the host desktop during development.
  - Never start a second `SocketListenerActor` against the real `/tmp/WhisperVoiceInput/pipe` (its startup/shutdown deletes the socket file). Isolate `/tmp` (e.g., `bwrap --tmpfs /tmp`) or omit `ActorSystemManager` in UI preview harnesses.
  - Never overwrite the user's live `~/.config/WhisperVoiceInput/settings.json` during manual runs or automated tests; always isolate `XDG_CONFIG_HOME` or inject a temporary settings file path.
- **Compiled Avalonia bindings**: `<AvaloniaUseCompiledBindingsByDefault>true</AvaloniaUseCompiledBindingsByDefault>` is enabled in `WhisperVoiceInput.csproj`. Every XAML view or control with bindings must declare an explicit `x:DataType` (or explicit opt-out only where required by framework limitations such as `TrayIcon`).
