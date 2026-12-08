---
name: dotnet-types-explorer
description: >-
  Explore referenced .NET assemblies, namespaces, types, and NuGet package metadata
  systematically using the dotnet-types-explorer MCP server. Use when working with
  third-party NuGet libraries (such as Avalonia, ReactiveUI, Akka.NET, or SoundFlow)
  whose exact APIs, overloads, or properties need verification against compiled assemblies.
---

# Exploring .NET Assemblies with `dotnet-types-explorer`

Use the `dotnet-types-explorer` MCP server to inspect exact compiled APIs of NuGet packages referenced by this solution instead of guessing signatures.

## Workflow

1. **Ensure the project is built first**
   - The MCP server inspects compiled assemblies, so run `dotnet build` before scanning if binaries may be stale or missing.

2. **List referenced assemblies (`ReferencedAssembliesExplorer`)**
   - Pass the absolute `.csproj` path (e.g., `/path/to/WhisperVoiceInput/WhisperVoiceInput.csproj`).
   - Focus on third-party NuGet assemblies (`Avalonia.*`, `ReactiveUI*`, `Akka*`, `SoundFlow*`), skipping well-known BCL `System.*` / `Microsoft.*` assemblies unless inspecting preview packages.

3. **Discover namespaces (`NamespacesExplorer`)**
   - Inspect namespaces exposed by the target assemblies to understand module organization before drilling into types.

4. **Inspect types and members (`NamespaceTypes`)**
   - Query specific namespaces to retrieve constructors, properties, StyledProperties, methods, events, and implemented interfaces.
   - Use `fullTextFiltersWithWildCardSupport` (e.g., `["*NativeMenu*", "*TrayIcon*"]`) when narrowing large namespaces such as `Avalonia.Controls`.

5. **Check NuGet packages and versions (`NuGetPackageSearch`, `NuGetPackageVersions`)**
   - Use these tools when evaluating package upgrades, version history, or dependency compatibility without needing the package pre-installed.

## Scope Note

`dotnet-types-explorer` inspects a single `.csproj` and its NuGet dependencies per call and does not traverse project-to-project references automatically; query `WhisperVoiceInput.csproj` and `WhisperVoiceInput.Tests.csproj` separately when needed.
