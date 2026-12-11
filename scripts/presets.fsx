#!/usr/bin/env -S dotnet fsi
// WhisperVoiceInput Preset Management Script (F# / .NET 9+)
// Usage:
//   dotnet fsi scripts/presets.fsx help
//   dotnet fsi scripts/presets.fsx list
//   dotnet fsi scripts/presets.fsx apply-batch experiments.json

open System
open System.IO
open System.Text
open System.Text.Encodings.Web
open System.Text.Json
open System.Text.Json.Nodes

// ============================================================================
// 1. Domain Types & Single-Case DUs
// ============================================================================

[<Struct>]
type PresetId = private PresetId of string with
    member this.Value = let (PresetId v) = this in v

[<RequireQualifiedAccess>]
module PresetId =
    let value (PresetId v) = v

    let create (raw: string) =
        if String.IsNullOrWhiteSpace raw then
            Error "PresetId must not be empty"
        else
            Ok (PresetId (raw.Trim()))

    let createUnsafe (raw: string) = PresetId raw

    let newId () = PresetId (Guid.NewGuid().ToString("N"))

[<Struct>]
type PresetName = private PresetName of string with
    member this.Value = let (PresetName v) = this in v

[<RequireQualifiedAccess>]
module PresetName =
    let [<Literal>] MaxLength = 80

    let value (PresetName v) = v

    let sanitize (raw: string) =
        if String.IsNullOrWhiteSpace raw then
            ""
        else
            let sb = StringBuilder(min raw.Length MaxLength)
            let mutable prevSpace = true
            for ch in raw do
                if Char.IsControl ch || Char.IsWhiteSpace ch then
                    if not prevSpace then
                        sb.Append(' ') |> ignore
                        prevSpace <- true
                else
                    sb.Append(ch) |> ignore
                    prevSpace <- false
            let trimmed = sb.ToString().TrimEnd()
            if trimmed.Length > MaxLength then
                trimmed.Substring(0, MaxLength).TrimEnd()
            else
                trimmed

    let create (raw: string) =
        let clean = sanitize raw
        if String.IsNullOrEmpty clean then
            Error "Preset name must not be empty"
        else
            Ok (PresetName clean)

    let createUnsafe (raw: string) = PresetName raw

type PresetKind =
    | Connection
    | PostProcessing

[<RequireQualifiedAccess>]
module PresetKind =
    let label = function
        | Connection     -> "Connection"
        | PostProcessing -> "PostProcessing"

type PresetError =
    | ValidationError        of field: string * reason: string
    | PresetNotFound         of kind: PresetKind * selector: string
    | DuplicatePresetName    of kind: PresetKind * name: string
    | CannotDeleteLastPreset of kind: PresetKind
    | ConfigFileNotFound     of path: string
    | InvalidJson            of details: string
    | CliUsageError          of message: string

[<RequireQualifiedAccess>]
module PresetError =
    let format = function
        | ValidationError (field, reason) ->
            sprintf "Validation failed for '%s': %s" field reason
        | PresetNotFound (kind, selector) ->
            sprintf "%s preset '%s' was not found (matched by Name or Id)." (PresetKind.label kind) selector
        | DuplicatePresetName (kind, name) ->
            sprintf "%s preset named '%s' already exists." (PresetKind.label kind) name
        | CannotDeleteLastPreset kind ->
            sprintf "Cannot delete the last remaining %s preset." (PresetKind.label kind)
        | ConfigFileNotFound path ->
            sprintf "Config file not found: %s" path
        | InvalidJson details ->
            sprintf "Invalid JSON: %s" details
        | CliUsageError msg ->
            msg

type ConnectionPreset =
    { Id: PresetId
      Name: PresetName
      ServerAddress: string
      ApiKey: string
      Model: string
      Language: string
      Prompt: string
      UseJsonTranscriptionResponse: bool }

type PostProcessingPreset =
    { Id: PresetId
      Name: PresetName
      PostProcessingApiUrl: string
      PostProcessingModelName: string
      PostProcessingApiKey: string
      PostProcessingPrompt: string
      DatasetSavingEnabled: bool
      DatasetFilePath: string }

type ConnectionPatch =
    { TargetName: PresetName
      RenameTo: PresetName option
      CopyFrom: string option
      ServerAddress: string option
      ApiKey: string option
      Model: string option
      Language: string option
      Prompt: string option
      UseJsonTranscriptionResponse: bool option
      Activate: bool }

type PostProcessingPatch =
    { TargetName: PresetName
      RenameTo: PresetName option
      CopyFrom: string option
      PostProcessingApiUrl: string option
      PostProcessingModelName: string option
      PostProcessingApiKey: string option
      PostProcessingPrompt: string option
      DatasetSavingEnabled: bool option
      DatasetFilePath: string option
      Activate: bool }

type ConfigState =
    { ConnectionPresets: ConnectionPreset list
      ActiveConnectionId: PresetId
      PostProcessingPresets: PostProcessingPreset list
      ActivePostProcessingId: PresetId
      PostProcessingEnabled: bool option }

type MutationAction =
    | UpsertConnection     of ConnectionPatch
    | UpsertPostProcessing of PostProcessingPatch
    | ActivatePreset       of PresetKind * selector: string
    | DeletePreset         of PresetKind * selector: string
    | SetPostProcessing    of enabled: bool

// ============================================================================
// 2. Pure Domain Operations (Total Functions over ConfigState)
// ============================================================================

[<RequireQualifiedAccess>]
module Result =
    let foldResults (folder: 'State -> 'Item -> Result<'State, 'Err>) (initial: 'State) (items: 'Item list) =
        let rec loop state = function
            | [] -> Ok state
            | head :: tail ->
                match folder state head with
                | Ok nextState -> loop nextState tail
                | Error err    -> Error err
        loop initial items

[<RequireQualifiedAccess>]
module Domain =
    let defaultConnection id name =
        { Id = id
          Name = name
          ServerAddress = "http://localhost:5000"
          ApiKey = ""
          Model = "whisper-large"
          Language = "en"
          Prompt = ""
          UseJsonTranscriptionResponse = false }

    let defaultPostProcessing id name =
        { Id = id
          Name = name
          PostProcessingApiUrl = "http://localhost:11434"
          PostProcessingModelName = "llama3.2"
          PostProcessingApiKey = ""
          PostProcessingPrompt = "Improve and format the following text:"
          DatasetSavingEnabled = false
          DatasetFilePath = "" }

    let private matchesSelector (selector: string) (id: PresetId) (name: PresetName) =
        let trimmed = selector.Trim()
        String.Equals(id.Value, trimmed, StringComparison.Ordinal)
        || String.Equals(name.Value, trimmed, StringComparison.OrdinalIgnoreCase)

    let tryFindConnection (selector: string) (presets: ConnectionPreset list) =
        presets |> List.tryFind (fun p -> matchesSelector selector p.Id p.Name)

    let tryFindPostProcessing (selector: string) (presets: PostProcessingPreset list) =
        presets |> List.tryFind (fun p -> matchesSelector selector p.Id p.Name)

    let private ensureUniqueConnectionName (excludeId: PresetId) (candidate: PresetName) (presets: ConnectionPreset list) =
        let collides =
            presets
            |> List.exists (fun p ->
                p.Id <> excludeId
                && String.Equals(p.Name.Value, candidate.Value, StringComparison.OrdinalIgnoreCase))
        if collides then Error (DuplicatePresetName (Connection, candidate.Value))
        else Ok ()

    let private ensureUniquePostName (excludeId: PresetId) (candidate: PresetName) (presets: PostProcessingPreset list) =
        let collides =
            presets
            |> List.exists (fun p ->
                p.Id <> excludeId
                && String.Equals(p.Name.Value, candidate.Value, StringComparison.OrdinalIgnoreCase))
        if collides then Error (DuplicatePresetName (PostProcessing, candidate.Value))
        else Ok ()

    let upsertConnection (patch: ConnectionPatch) (state: ConfigState) : Result<ConfigState, PresetError> =
        let existingOpt =
            state.ConnectionPresets
            |> List.tryFind (fun p -> String.Equals(p.Name.Value, patch.TargetName.Value, StringComparison.OrdinalIgnoreCase))

        let baseResult =
            match existingOpt, patch.CopyFrom with
            | Some existing, None ->
                Ok (existing, true)
            | Some existing, Some sourceSelector ->
                match tryFindConnection sourceSelector state.ConnectionPresets with
                | Some src -> Ok ({ src with Id = existing.Id; Name = existing.Name }, true)
                | None     -> Error (PresetNotFound (Connection, sourceSelector))
            | None, Some sourceSelector ->
                match tryFindConnection sourceSelector state.ConnectionPresets with
                | Some src -> Ok ({ src with Id = PresetId.newId (); Name = patch.TargetName }, false)
                | None     -> Error (PresetNotFound (Connection, sourceSelector))
            | None, None ->
                Ok (defaultConnection (PresetId.newId ()) patch.TargetName, false)

        match baseResult with
        | Error err -> Error err
        | Ok (seed, isExisting) ->
            let finalName = patch.RenameTo |> Option.defaultValue seed.Name
            match ensureUniqueConnectionName seed.Id finalName state.ConnectionPresets with
            | Error err -> Error err
            | Ok () ->
                let updated =
                    { seed with
                        Name = finalName
                        ServerAddress = patch.ServerAddress |> Option.defaultValue seed.ServerAddress
                        ApiKey = patch.ApiKey |> Option.defaultValue seed.ApiKey
                        Model = patch.Model |> Option.defaultValue seed.Model
                        Language = patch.Language |> Option.defaultValue seed.Language
                        Prompt = patch.Prompt |> Option.defaultValue seed.Prompt
                        UseJsonTranscriptionResponse =
                            patch.UseJsonTranscriptionResponse |> Option.defaultValue seed.UseJsonTranscriptionResponse }

                let nextList =
                    if isExisting then
                        state.ConnectionPresets |> List.map (fun p -> if p.Id = updated.Id then updated else p)
                    else
                        state.ConnectionPresets @ [ updated ]

                let nextActive =
                    if patch.Activate then updated.Id else state.ActiveConnectionId

                Ok { state with ConnectionPresets = nextList; ActiveConnectionId = nextActive }

    let upsertPostProcessing (patch: PostProcessingPatch) (state: ConfigState) : Result<ConfigState, PresetError> =
        let existingOpt =
            state.PostProcessingPresets
            |> List.tryFind (fun p -> String.Equals(p.Name.Value, patch.TargetName.Value, StringComparison.OrdinalIgnoreCase))

        let baseResult =
            match existingOpt, patch.CopyFrom with
            | Some existing, None ->
                Ok (existing, true)
            | Some existing, Some sourceSelector ->
                match tryFindPostProcessing sourceSelector state.PostProcessingPresets with
                | Some src -> Ok ({ src with Id = existing.Id; Name = existing.Name }, true)
                | None     -> Error (PresetNotFound (PostProcessing, sourceSelector))
            | None, Some sourceSelector ->
                match tryFindPostProcessing sourceSelector state.PostProcessingPresets with
                | Some src -> Ok ({ src with Id = PresetId.newId (); Name = patch.TargetName }, false)
                | None     -> Error (PresetNotFound (PostProcessing, sourceSelector))
            | None, None ->
                Ok (defaultPostProcessing (PresetId.newId ()) patch.TargetName, false)

        match baseResult with
        | Error err -> Error err
        | Ok (seed, isExisting) ->
            let finalName = patch.RenameTo |> Option.defaultValue seed.Name
            match ensureUniquePostName seed.Id finalName state.PostProcessingPresets with
            | Error err -> Error err
            | Ok () ->
                let updated =
                    { seed with
                        Name = finalName
                        PostProcessingApiUrl = patch.PostProcessingApiUrl |> Option.defaultValue seed.PostProcessingApiUrl
                        PostProcessingModelName = patch.PostProcessingModelName |> Option.defaultValue seed.PostProcessingModelName
                        PostProcessingApiKey = patch.PostProcessingApiKey |> Option.defaultValue seed.PostProcessingApiKey
                        PostProcessingPrompt = patch.PostProcessingPrompt |> Option.defaultValue seed.PostProcessingPrompt
                        DatasetSavingEnabled = patch.DatasetSavingEnabled |> Option.defaultValue seed.DatasetSavingEnabled
                        DatasetFilePath = patch.DatasetFilePath |> Option.defaultValue seed.DatasetFilePath }

                let nextList =
                    if isExisting then
                        state.PostProcessingPresets |> List.map (fun p -> if p.Id = updated.Id then updated else p)
                    else
                        state.PostProcessingPresets @ [ updated ]

                let nextActive =
                    if patch.Activate then updated.Id else state.ActivePostProcessingId

                Ok { state with PostProcessingPresets = nextList; ActivePostProcessingId = nextActive }

    let activate (kind: PresetKind) (selector: string) (state: ConfigState) : Result<ConfigState, PresetError> =
        match kind with
        | Connection ->
            match tryFindConnection selector state.ConnectionPresets with
            | Some p -> Ok { state with ActiveConnectionId = p.Id }
            | None   -> Error (PresetNotFound (Connection, selector))
        | PostProcessing ->
            match tryFindPostProcessing selector state.PostProcessingPresets with
            | Some p -> Ok { state with ActivePostProcessingId = p.Id }
            | None   -> Error (PresetNotFound (PostProcessing, selector))

    let delete (kind: PresetKind) (selector: string) (state: ConfigState) : Result<ConfigState, PresetError> =
        match kind with
        | Connection ->
            match state.ConnectionPresets |> List.tryFindIndex (fun p -> matchesSelector selector p.Id p.Name) with
            | None -> Error (PresetNotFound (Connection, selector))
            | Some _ when state.ConnectionPresets.Length <= 1 -> Error (CannotDeleteLastPreset Connection)
            | Some idx ->
                let target = state.ConnectionPresets.[idx]
                let remaining = state.ConnectionPresets |> List.filter (fun p -> p.Id <> target.Id)
                let nextActive =
                    if state.ActiveConnectionId = target.Id then
                        remaining.[max 0 (idx - 1)].Id
                    else
                        state.ActiveConnectionId
                Ok { state with ConnectionPresets = remaining; ActiveConnectionId = nextActive }
        | PostProcessing ->
            match state.PostProcessingPresets |> List.tryFindIndex (fun p -> matchesSelector selector p.Id p.Name) with
            | None -> Error (PresetNotFound (PostProcessing, selector))
            | Some _ when state.PostProcessingPresets.Length <= 1 -> Error (CannotDeleteLastPreset PostProcessing)
            | Some idx ->
                let target = state.PostProcessingPresets.[idx]
                let remaining = state.PostProcessingPresets |> List.filter (fun p -> p.Id <> target.Id)
                let nextActive =
                    if state.ActivePostProcessingId = target.Id then
                        remaining.[max 0 (idx - 1)].Id
                    else
                        state.ActivePostProcessingId
                Ok { state with PostProcessingPresets = remaining; ActivePostProcessingId = nextActive }

    let applyAction (state: ConfigState) = function
        | UpsertConnection patch     -> upsertConnection patch state
        | UpsertPostProcessing patch -> upsertPostProcessing patch state
        | ActivatePreset (kind, sel) -> activate kind sel state
        | DeletePreset (kind, sel)   -> delete kind sel state
        | SetPostProcessing enabled  -> Ok { state with PostProcessingEnabled = Some enabled }

    let applyActions (actions: MutationAction list) (state: ConfigState) =
        Result.foldResults applyAction state actions

// ============================================================================
// 3. JSON Envelope Mapping & Batch Spec Parsing (Preserving Unknown Fields)
// ============================================================================

[<RequireQualifiedAccess>]
module JsonCodec =
    let private getStr (defaultVal: string) (prop: string) (obj: JsonObject) =
        match obj.[prop] with
        | null -> defaultVal
        | node ->
            try
                let s = node.GetValue<string>()
                if isNull s then defaultVal else s
            with _ -> defaultVal

    let private getOptStr (prop: string) (obj: JsonObject) =
        match obj.[prop] with
        | null -> None
        | node ->
            try
                let s = node.GetValue<string>()
                if isNull s then None else Some s
            with _ -> None

    let private getBool (defaultVal: bool) (prop: string) (obj: JsonObject) =
        match obj.[prop] with
        | null -> defaultVal
        | node ->
            try node.GetValue<bool>()
            with _ -> defaultVal

    let private getOptBool (prop: string) (obj: JsonObject) =
        match obj.[prop] with
        | null -> None
        | node ->
            try Some (node.GetValue<bool>())
            with _ -> None

    let private parseConnectionNode (fallbackIdx: int) (node: JsonNode) : ConnectionPreset option =
        match node with
        | :? JsonObject as o ->
            let id =
                match PresetId.create (getStr "" "Id" o) with
                | Ok pid  -> pid
                | Error _ -> PresetId.newId ()
            let name =
                match PresetName.create (getStr "" "Name" o) with
                | Ok pname -> pname
                | Error _  -> PresetName.createUnsafe (sprintf "Preset %d" fallbackIdx)
            Some
                { Id = id
                  Name = name
                  ServerAddress = getStr "" "ServerAddress" o
                  ApiKey = getStr "" "ApiKey" o
                  Model = getStr "whisper-large" "Model" o
                  Language = getStr "en" "Language" o
                  Prompt = getStr "" "Prompt" o
                  UseJsonTranscriptionResponse = getBool false "UseJsonTranscriptionResponse" o }
        | _ -> None

    let private parsePostNode (fallbackIdx: int) (node: JsonNode) : PostProcessingPreset option =
        match node with
        | :? JsonObject as o ->
            let id =
                match PresetId.create (getStr "" "Id" o) with
                | Ok pid  -> pid
                | Error _ -> PresetId.newId ()
            let name =
                match PresetName.create (getStr "" "Name" o) with
                | Ok pname -> pname
                | Error _  -> PresetName.createUnsafe (sprintf "Preset %d" fallbackIdx)
            Some
                { Id = id
                  Name = name
                  PostProcessingApiUrl = getStr "http://localhost:11434" "PostProcessingApiUrl" o
                  PostProcessingModelName = getStr "llama3.2" "PostProcessingModelName" o
                  PostProcessingApiKey = getStr "" "PostProcessingApiKey" o
                  PostProcessingPrompt = getStr "" "PostProcessingPrompt" o
                  DatasetSavingEnabled = getBool false "DatasetSavingEnabled" o
                  DatasetFilePath = getStr "" "DatasetFilePath" o }
        | _ -> None

    let extractState (root: JsonObject) : ConfigState * bool =
        let connList =
            match root.["ConnectionPresets"] with
            | :? JsonArray as arr ->
                arr
                |> Seq.mapi (fun i n -> parseConnectionNode (i + 1) n)
                |> Seq.choose id
                |> Seq.toList
            | _ -> []

        let ppList =
            match root.["PostProcessingPresets"] with
            | :? JsonArray as arr ->
                arr
                |> Seq.mapi (fun i n -> parsePostNode (i + 1) n)
                |> Seq.choose id
                |> Seq.toList
            | _ -> []

        let wasLegacy = List.isEmpty connList || List.isEmpty ppList

        let seededConn =
            match connList with
            | _ :: _ -> connList
            | [] ->
                [ { Id = PresetId.newId ()
                    Name = PresetName.createUnsafe "Default"
                    ServerAddress = getStr "http://localhost:5000" "ServerAddress" root
                    ApiKey = getStr "" "ApiKey" root
                    Model = getStr "whisper-large" "Model" root
                    Language = getStr "en" "Language" root
                    Prompt = getStr "" "Prompt" root
                    UseJsonTranscriptionResponse = getBool false "UseJsonTranscriptionResponse" root } ]

        let seededPp =
            match ppList with
            | _ :: _ -> ppList
            | [] ->
                [ { Id = PresetId.newId ()
                    Name = PresetName.createUnsafe "Default"
                    PostProcessingApiUrl = getStr "http://localhost:11434" "PostProcessingApiUrl" root
                    PostProcessingModelName = getStr "llama3.2" "PostProcessingModelName" root
                    PostProcessingApiKey = getStr "" "PostProcessingApiKey" root
                    PostProcessingPrompt = getStr "Improve and format the following text:" "PostProcessingPrompt" root
                    DatasetSavingEnabled = getBool false "DatasetSavingEnabled" root
                    DatasetFilePath = getStr "" "DatasetFilePath" root } ]

        let rawActiveConn = getStr "" "ActiveConnectionPresetId" root
        let activeConn =
            seededConn
            |> List.tryFind (fun p -> String.Equals(p.Id.Value, rawActiveConn, StringComparison.Ordinal))
            |> Option.defaultValue seededConn.Head

        let rawActivePp = getStr "" "ActivePostProcessingPresetId" root
        let activePp =
            seededPp
            |> List.tryFind (fun p -> String.Equals(p.Id.Value, rawActivePp, StringComparison.Ordinal))
            |> Option.defaultValue seededPp.Head

        let state =
            { ConnectionPresets = seededConn
              ActiveConnectionId = activeConn.Id
              PostProcessingPresets = seededPp
              ActivePostProcessingId = activePp.Id
              PostProcessingEnabled = getOptBool "PostProcessingEnabled" root }

        state, wasLegacy

    let writeStateToRoot (state: ConfigState) (root: JsonObject) : JsonObject =
        let activeConn =
            state.ConnectionPresets
            |> List.tryFind (fun p -> p.Id = state.ActiveConnectionId)
            |> Option.defaultValue state.ConnectionPresets.Head

        let activePp =
            state.PostProcessingPresets
            |> List.tryFind (fun p -> p.Id = state.ActivePostProcessingId)
            |> Option.defaultValue state.PostProcessingPresets.Head

        // Keep top-level flat fields strictly coherent with active presets
        root.["ServerAddress"] <- JsonValue.Create(activeConn.ServerAddress)
        root.["ApiKey"] <- JsonValue.Create(activeConn.ApiKey)
        root.["Model"] <- JsonValue.Create(activeConn.Model)
        root.["Language"] <- JsonValue.Create(activeConn.Language)
        root.["Prompt"] <- JsonValue.Create(activeConn.Prompt)
        root.["UseJsonTranscriptionResponse"] <- JsonValue.Create(activeConn.UseJsonTranscriptionResponse)

        match state.PostProcessingEnabled with
        | Some enabled -> root.["PostProcessingEnabled"] <- JsonValue.Create(enabled)
        | None -> ()

        root.["PostProcessingApiUrl"] <- JsonValue.Create(activePp.PostProcessingApiUrl)
        root.["PostProcessingModelName"] <- JsonValue.Create(activePp.PostProcessingModelName)
        root.["PostProcessingApiKey"] <- JsonValue.Create(activePp.PostProcessingApiKey)
        root.["PostProcessingPrompt"] <- JsonValue.Create(activePp.PostProcessingPrompt)
        root.["DatasetSavingEnabled"] <- JsonValue.Create(activePp.DatasetSavingEnabled)
        root.["DatasetFilePath"] <- JsonValue.Create(activePp.DatasetFilePath)

        let connArray = JsonArray()
        for p in state.ConnectionPresets do
            let o = JsonObject()
            o.["Id"] <- JsonValue.Create(p.Id.Value)
            o.["Name"] <- JsonValue.Create(p.Name.Value)
            o.["ServerAddress"] <- JsonValue.Create(p.ServerAddress)
            o.["ApiKey"] <- JsonValue.Create(p.ApiKey)
            o.["Model"] <- JsonValue.Create(p.Model)
            o.["Language"] <- JsonValue.Create(p.Language)
            o.["Prompt"] <- JsonValue.Create(p.Prompt)
            o.["UseJsonTranscriptionResponse"] <- JsonValue.Create(p.UseJsonTranscriptionResponse)
            connArray.Add(o)

        let ppArray = JsonArray()
        for p in state.PostProcessingPresets do
            let o = JsonObject()
            o.["Id"] <- JsonValue.Create(p.Id.Value)
            o.["Name"] <- JsonValue.Create(p.Name.Value)
            o.["PostProcessingApiUrl"] <- JsonValue.Create(p.PostProcessingApiUrl)
            o.["PostProcessingModelName"] <- JsonValue.Create(p.PostProcessingModelName)
            o.["PostProcessingApiKey"] <- JsonValue.Create(p.PostProcessingApiKey)
            o.["PostProcessingPrompt"] <- JsonValue.Create(p.PostProcessingPrompt)
            o.["DatasetSavingEnabled"] <- JsonValue.Create(p.DatasetSavingEnabled)
            o.["DatasetFilePath"] <- JsonValue.Create(p.DatasetFilePath)
            ppArray.Add(o)

        root.["ConnectionPresets"] <- connArray
        root.["ActiveConnectionPresetId"] <- JsonValue.Create(activeConn.Id.Value)
        root.["PostProcessingPresets"] <- ppArray
        root.["ActivePostProcessingPresetId"] <- JsonValue.Create(activePp.Id.Value)
        root

    let parseBatchJson (jsonText: string) : Result<MutationAction list, PresetError> =
        try
            match JsonNode.Parse(jsonText) with
            | :? JsonObject as batch ->
                let actions = ResizeArray<MutationAction>()
                let mutable parseErr : PresetError option = None

                let recordErr e =
                    if Option.isNone parseErr then parseErr <- Some e

                match batch.["connectionPresets"] with
                | :? JsonArray as arr ->
                    for item in arr do
                        match item with
                        | :? JsonObject as o ->
                            match PresetName.create (getStr "" "name" o) with
                            | Error reason -> recordErr (ValidationError ("connectionPresets[].name", reason))
                            | Ok targetName ->
                                let renameResult =
                                    match getOptStr "renameTo" o with
                                    | None -> Ok None
                                    | Some r -> PresetName.create r |> Result.map Some
                                match renameResult with
                                | Error reason -> recordErr (ValidationError ("connectionPresets[].renameTo", reason))
                                | Ok renameOpt ->
                                    actions.Add(
                                        UpsertConnection
                                            { TargetName = targetName
                                              RenameTo = renameOpt
                                              CopyFrom = getOptStr "copyFrom" o
                                              ServerAddress = getOptStr "serverAddress" o
                                              ApiKey = getOptStr "apiKey" o
                                              Model = getOptStr "model" o
                                              Language = getOptStr "language" o
                                              Prompt = getOptStr "prompt" o
                                              UseJsonTranscriptionResponse = getOptBool "useJsonTranscriptionResponse" o
                                              Activate = getBool false "activate" o })
                        | _ -> recordErr (InvalidJson "Each item in 'connectionPresets' must be a JSON object.")
                | _ -> ()

                match batch.["postProcessingPresets"] with
                | :? JsonArray as arr ->
                    for item in arr do
                        match item with
                        | :? JsonObject as o ->
                            match PresetName.create (getStr "" "name" o) with
                            | Error reason -> recordErr (ValidationError ("postProcessingPresets[].name", reason))
                            | Ok targetName ->
                                let renameResult =
                                    match getOptStr "renameTo" o with
                                    | None -> Ok None
                                    | Some r -> PresetName.create r |> Result.map Some
                                match renameResult with
                                | Error reason -> recordErr (ValidationError ("postProcessingPresets[].renameTo", reason))
                                | Ok renameOpt ->
                                    actions.Add(
                                        UpsertPostProcessing
                                            { TargetName = targetName
                                              RenameTo = renameOpt
                                              CopyFrom = getOptStr "copyFrom" o
                                              PostProcessingApiUrl = getOptStr "apiUrl" o
                                              PostProcessingModelName = getOptStr "modelName" o
                                              PostProcessingApiKey = getOptStr "apiKey" o
                                              PostProcessingPrompt = getOptStr "prompt" o
                                              DatasetSavingEnabled = getOptBool "datasetSavingEnabled" o
                                              DatasetFilePath = getOptStr "datasetFilePath" o
                                              Activate = getBool false "activate" o })
                        | _ -> recordErr (InvalidJson "Each item in 'postProcessingPresets' must be a JSON object.")
                | _ -> ()

                match batch.["deleteConnection"] with
                | :? JsonArray as arr ->
                    for item in arr do
                        if not (isNull item) then
                            actions.Add(DeletePreset (Connection, item.GetValue<string>()))
                | _ -> ()

                match batch.["deletePostProcessing"] with
                | :? JsonArray as arr ->
                    for item in arr do
                        if not (isNull item) then
                            actions.Add(DeletePreset (PostProcessing, item.GetValue<string>()))
                | _ -> ()

                match getOptStr "activeConnection" batch with
                | Some sel when not (String.IsNullOrWhiteSpace sel) ->
                    actions.Add(ActivatePreset (Connection, sel))
                | _ -> ()

                match getOptStr "activePostProcessing" batch with
                | Some sel when not (String.IsNullOrWhiteSpace sel) ->
                    actions.Add(ActivatePreset (PostProcessing, sel))
                | _ -> ()

                match getOptBool "postProcessingEnabled" batch with
                | Some enabled -> actions.Add(SetPostProcessing enabled)
                | None -> ()

                match parseErr with
                | Some err -> Error err
                | None -> Ok (Seq.toList actions)
            | _ ->
                Error (InvalidJson "Root of batch file must be a JSON object.")
        with ex ->
            Error (InvalidJson ex.Message)

// ============================================================================
// 4. Active Patterns & CLI Parsing
// ============================================================================

let (|Lower|) (s: string) = s.ToLowerInvariant()

let (|BoolFlag|_|) (s: string) =
    match s.Trim() with
    | Lower "true"  | "1" | Lower "yes" | Lower "on"  -> Some true
    | Lower "false" | "0" | Lower "no"  | Lower "off" -> Some false
    | _ -> None

let (|KindArg|_|) (s: string) =
    match s.Trim() with
    | Lower "connection" | Lower "conn" -> Some Connection
    | Lower "post" | Lower "post-processing" | Lower "postprocessing" | Lower "pp" -> Some PostProcessing
    | _ -> None

type GlobalOptions =
    { ConfigPath: string
      DryRun: bool
      JsonOutput: bool }

type CliCommand =
    | Help
    | ListPresets
    | ShowPreset  of PresetKind * selector: string
    | Mutate      of MutationAction list
    | ApplyBatch  of batchFilePath: string

[<RequireQualifiedAccess>]
module Cli =
    let defaultConfigPath () =
        let appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData)
        Path.Combine(appData, "WhisperVoiceInput", "settings.json")

    let usageText =
        """WhisperVoiceInput Preset Manager (F#)

USAGE:
  dotnet fsi scripts/presets.fsx [global-options] <command> [args]

GLOBAL OPTIONS:
  --config <path>         Path to settings.json (default: ~/.config/WhisperVoiceInput/settings.json)
  --dry-run               Validate and preview resulting presets without writing to disk
  --json                  Output preset summaries as redacted JSON

COMMANDS:
  list
      List all Connection and Post-Processing presets (API keys are always redacted).

  show <connection|post> <name-or-id>
      Display full details (including prompt, with API key redacted) of a single preset.

  upsert-connection --name <name> [options]
      Create or update a Connection preset by name:
        --from <name-or-id>     Copy credentials & defaults (e.g. ApiKey, ServerAddress) from existing preset
        --rename <new-name>     Rename an existing preset
        --server <url>          ServerAddress
        --api-key <key>         ApiKey (omit when using --from to reuse existing secret key safely!)
        --model <model>         Model name (e.g. whisper-large-v3-turbo)
        --lang <code>           Language code (e.g. ru, en, "")
        --prompt <text>         Prompt text (or --prompt-file <path>)
        --use-json <true|false> UseJsonTranscriptionResponse
        --activate              Make this preset active immediately

  upsert-post --name <name> [options]
      Create or update a Post-Processing preset by name:
        --from <name-or-id>     Copy credentials & defaults (e.g. PostProcessingApiKey, ApiUrl) from existing preset
        --rename <new-name>     Rename an existing preset
        --url <url>             PostProcessingApiUrl
        --api-key <key>         PostProcessingApiKey (omit when using --from to reuse secret key!)
        --model <model>         PostProcessingModelName
        --prompt <text>         PostProcessingPrompt (or --prompt-file <path>)
        --dataset-enabled <bool> DatasetSavingEnabled (true|false)
        --dataset-path <path>   DatasetFilePath
        --activate              Make this preset active immediately

  activate <connection|post> <name-or-id>
      Switch active preset in the chosen group (also syncs top-level flat settings).

  delete <connection|post> <name-or-id>
      Delete a preset by Name or Id (refuses to delete the last remaining preset).

  apply-batch <batch.json | ->
      Atomically apply multiple preset upserts, deletions, and activations from a JSON file (or '-' for stdin).
"""

    let private extractGlobals (args: string list) : Result<GlobalOptions * string list, PresetError> =
        let rec loop (opts: GlobalOptions) (acc: string list) = function
            | [] -> Ok (opts, List.rev acc)
            | "--config" :: path :: rest ->
                loop { opts with ConfigPath = path } acc rest
            | "--config" :: [] ->
                Error (CliUsageError "Missing value after --config")
            | "--dry-run" :: rest ->
                loop { opts with DryRun = true } acc rest
            | "--json" :: rest ->
                loop { opts with JsonOutput = true } acc rest
            | head :: rest ->
                loop opts (head :: acc) rest
        loop { ConfigPath = defaultConfigPath (); DryRun = false; JsonOutput = false } [] args

    let private parseUpsertConnection (args: string list) : Result<ConnectionPatch, PresetError> =
        let rec loop rawName renameTo copyFrom server apiKey model lang prompt useJson activate = function
            | [] ->
                match rawName with
                | None -> Error (CliUsageError "upsert-connection requires --name <name>")
                | Some n ->
                    match PresetName.create n with
                    | Error r -> Error (ValidationError ("--name", r))
                    | Ok targetName ->
                        let renameRes =
                            match renameTo with
                            | None -> Ok None
                            | Some r -> PresetName.create r |> Result.map Some
                        match renameRes with
                        | Error r -> Error (ValidationError ("--rename", r))
                        | Ok renOpt ->
                            Ok
                                { TargetName = targetName
                                  RenameTo = renOpt
                                  CopyFrom = copyFrom
                                  ServerAddress = server
                                  ApiKey = apiKey
                                  Model = model
                                  Language = lang
                                  Prompt = prompt
                                  UseJsonTranscriptionResponse = useJson
                                  Activate = activate }
            | "--name" :: v :: rest        -> loop (Some v) renameTo copyFrom server apiKey model lang prompt useJson activate rest
            | "--rename" :: v :: rest      -> loop rawName (Some v) copyFrom server apiKey model lang prompt useJson activate rest
            | "--from" :: v :: rest        -> loop rawName renameTo (Some v) server apiKey model lang prompt useJson activate rest
            | "--server" :: v :: rest      -> loop rawName renameTo copyFrom (Some v) apiKey model lang prompt useJson activate rest
            | "--api-key" :: v :: rest     -> loop rawName renameTo copyFrom server (Some v) model lang prompt useJson activate rest
            | "--model" :: v :: rest       -> loop rawName renameTo copyFrom server apiKey (Some v) lang prompt useJson activate rest
            | "--lang" :: v :: rest        -> loop rawName renameTo copyFrom server apiKey model (Some v) prompt useJson activate rest
            | "--prompt" :: v :: rest      -> loop rawName renameTo copyFrom server apiKey model lang (Some v) useJson activate rest
            | "--prompt-file" :: p :: rest ->
                if not (File.Exists p) then Error (ConfigFileNotFound p)
                else loop rawName renameTo copyFrom server apiKey model lang (Some (File.ReadAllText p)) useJson activate rest
            | "--use-json" :: BoolFlag b :: rest ->
                loop rawName renameTo copyFrom server apiKey model lang prompt (Some b) activate rest
            | "--use-json" :: bad :: _ ->
                Error (ValidationError ("--use-json", sprintf "Expected true|false, got '%s'" bad))
            | "--activate" :: rest ->
                loop rawName renameTo copyFrom server apiKey model lang prompt useJson true rest
            | unknown :: _ ->
                Error (CliUsageError (sprintf "Unknown or incomplete option for upsert-connection: '%s'" unknown))
        loop None None None None None None None None None false args

    let private parseUpsertPost (args: string list) : Result<PostProcessingPatch, PresetError> =
        let rec loop rawName renameTo copyFrom url apiKey model prompt dsEnabled dsPath activate = function
            | [] ->
                match rawName with
                | None -> Error (CliUsageError "upsert-post requires --name <name>")
                | Some n ->
                    match PresetName.create n with
                    | Error r -> Error (ValidationError ("--name", r))
                    | Ok targetName ->
                        let renameRes =
                            match renameTo with
                            | None -> Ok None
                            | Some r -> PresetName.create r |> Result.map Some
                        match renameRes with
                        | Error r -> Error (ValidationError ("--rename", r))
                        | Ok renOpt ->
                            Ok
                                { TargetName = targetName
                                  RenameTo = renOpt
                                  CopyFrom = copyFrom
                                  PostProcessingApiUrl = url
                                  PostProcessingModelName = model
                                  PostProcessingApiKey = apiKey
                                  PostProcessingPrompt = prompt
                                  DatasetSavingEnabled = dsEnabled
                                  DatasetFilePath = dsPath
                                  Activate = activate }
            | "--name" :: v :: rest        -> loop (Some v) renameTo copyFrom url apiKey model prompt dsEnabled dsPath activate rest
            | "--rename" :: v :: rest      -> loop rawName (Some v) copyFrom url apiKey model prompt dsEnabled dsPath activate rest
            | "--from" :: v :: rest        -> loop rawName renameTo (Some v) url apiKey model prompt dsEnabled dsPath activate rest
            | "--url" :: v :: rest         -> loop rawName renameTo copyFrom (Some v) apiKey model prompt dsEnabled dsPath activate rest
            | "--api-key" :: v :: rest     -> loop rawName renameTo copyFrom url (Some v) model prompt dsEnabled dsPath activate rest
            | "--model" :: v :: rest       -> loop rawName renameTo copyFrom url apiKey (Some v) prompt dsEnabled dsPath activate rest
            | "--prompt" :: v :: rest      -> loop rawName renameTo copyFrom url apiKey model (Some v) dsEnabled dsPath activate rest
            | "--prompt-file" :: p :: rest ->
                if not (File.Exists p) then Error (ConfigFileNotFound p)
                else loop rawName renameTo copyFrom url apiKey model (Some (File.ReadAllText p)) dsEnabled dsPath activate rest
            | "--dataset-enabled" :: BoolFlag b :: rest ->
                loop rawName renameTo copyFrom url apiKey model prompt (Some b) dsPath activate rest
            | "--dataset-enabled" :: bad :: _ ->
                Error (ValidationError ("--dataset-enabled", sprintf "Expected true|false, got '%s'" bad))
            | "--dataset-path" :: v :: rest ->
                loop rawName renameTo copyFrom url apiKey model prompt dsEnabled (Some v) activate rest
            | "--activate" :: rest ->
                loop rawName renameTo copyFrom url apiKey model prompt dsEnabled dsPath true rest
            | unknown :: _ ->
                Error (CliUsageError (sprintf "Unknown or incomplete option for upsert-post: '%s'" unknown))
        loop None None None None None None None None None false args

    let parse (rawArgs: string array) : Result<GlobalOptions * CliCommand, PresetError> =
        match extractGlobals (Array.toList rawArgs) with
        | Error err -> Error err
        | Ok (globals, rest) ->
            match rest with
            | [] | [ "-h" ] | [ "--help" ] | [ "help" ] ->
                Ok (globals, Help)
            | [ "list" ] ->
                Ok (globals, ListPresets)
            | [ "show"; KindArg kind; selector ] ->
                Ok (globals, ShowPreset (kind, selector))
            | "upsert-connection" :: tail ->
                parseUpsertConnection tail |> Result.map (fun p -> globals, Mutate [ UpsertConnection p ])
            | "upsert-post" :: tail ->
                parseUpsertPost tail |> Result.map (fun p -> globals, Mutate [ UpsertPostProcessing p ])
            | [ "activate"; KindArg kind; selector ] ->
                Ok (globals, Mutate [ ActivatePreset (kind, selector) ])
            | [ "delete"; KindArg kind; selector ] ->
                Ok (globals, Mutate [ DeletePreset (kind, selector) ])
            | [ "apply-batch"; batchPath ] ->
                Ok (globals, ApplyBatch batchPath)
            | other ->
                Error (CliUsageError (sprintf "Invalid command '%s'. Run 'dotnet fsi scripts/presets.fsx help' for usage." (String.concat " " other)))

// ============================================================================
// 5. Formatting (Redacted) & Atomic File Persistence
// ============================================================================

[<RequireQualifiedAccess>]
module Storage =
    let private writeOptions =
        JsonSerializerOptions(
            WriteIndented = true,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping)

    let loadJsonObject (path: string) : Result<JsonObject, PresetError> =
        if not (File.Exists path) then
            Error (ConfigFileNotFound path)
        else
            try
                match JsonNode.Parse(File.ReadAllText path) with
                | :? JsonObject as obj -> Ok obj
                | _ -> Error (InvalidJson "Root of settings.json must be a JSON object.")
            with ex ->
                Error (InvalidJson ex.Message)

    let saveAtomically (wasLegacy: bool) (path: string) (root: JsonObject) =
        let dir = Path.GetDirectoryName(Path.GetFullPath path)
        if not (String.IsNullOrEmpty dir) && not (Directory.Exists dir) then
            Directory.CreateDirectory dir |> ignore

        if wasLegacy && File.Exists path then
            let prePresetsBak = path + ".pre-presets.bak"
            if not (File.Exists prePresetsBak) then
                File.Copy(path, prePresetsBak, overwrite = false)

        let tempPath = sprintf "%s.%s.tmp" path (Guid.NewGuid().ToString("N"))
        try
            let json = root.ToJsonString(writeOptions)
            File.WriteAllText(tempPath, json, UTF8Encoding(false))
            if not (OperatingSystem.IsWindows()) then
                let mode =
                    if File.Exists path then File.GetUnixFileMode path
                    else UnixFileMode.UserRead ||| UnixFileMode.UserWrite
                File.SetUnixFileMode(tempPath, mode)
            File.Move(tempPath, path, overwrite = true)
        with _ ->
            if File.Exists tempPath then File.Delete tempPath
            reraise ()

[<RequireQualifiedAccess>]
module Display =
    let private keyStatus (s: string) =
        if String.IsNullOrWhiteSpace s then "[EMPTY]" else "[REDACTED (SET)]"

    let private previewPrompt (s: string) =
        let oneLine = s.Replace("\r", " ").Replace("\n", " ").Trim()
        if oneLine.Length <= 60 then oneLine
        else oneLine.Substring(0, 59).TrimEnd() + "…"

    let printState (asJson: bool) (state: ConfigState) =
        if asJson then
            let out = JsonObject()
            out.["activeConnectionPresetId"] <- JsonValue.Create(state.ActiveConnectionId.Value)
            out.["activePostProcessingPresetId"] <- JsonValue.Create(state.ActivePostProcessingId.Value)
            match state.PostProcessingEnabled with
            | Some b -> out.["postProcessingEnabled"] <- JsonValue.Create(b)
            | None -> ()

            let cArr = JsonArray()
            for p in state.ConnectionPresets do
                let o = JsonObject()
                o.["id"] <- JsonValue.Create(p.Id.Value)
                o.["name"] <- JsonValue.Create(p.Name.Value)
                o.["active"] <- JsonValue.Create(p.Id = state.ActiveConnectionId)
                o.["serverAddress"] <- JsonValue.Create(p.ServerAddress)
                o.["hasApiKey"] <- JsonValue.Create(not (String.IsNullOrWhiteSpace p.ApiKey))
                o.["model"] <- JsonValue.Create(p.Model)
                o.["language"] <- JsonValue.Create(p.Language)
                o.["promptPreview"] <- JsonValue.Create(previewPrompt p.Prompt)
                o.["useJsonTranscriptionResponse"] <- JsonValue.Create(p.UseJsonTranscriptionResponse)
                cArr.Add(o)
            out.["connectionPresets"] <- cArr

            let pArr = JsonArray()
            for p in state.PostProcessingPresets do
                let o = JsonObject()
                o.["id"] <- JsonValue.Create(p.Id.Value)
                o.["name"] <- JsonValue.Create(p.Name.Value)
                o.["active"] <- JsonValue.Create(p.Id = state.ActivePostProcessingId)
                o.["apiUrl"] <- JsonValue.Create(p.PostProcessingApiUrl)
                o.["hasApiKey"] <- JsonValue.Create(not (String.IsNullOrWhiteSpace p.PostProcessingApiKey))
                o.["modelName"] <- JsonValue.Create(p.PostProcessingModelName)
                o.["promptPreview"] <- JsonValue.Create(previewPrompt p.PostProcessingPrompt)
                o.["datasetSavingEnabled"] <- JsonValue.Create(p.DatasetSavingEnabled)
                o.["datasetFilePath"] <- JsonValue.Create(p.DatasetFilePath)
                pArr.Add(o)
            out.["postProcessingPresets"] <- pArr

            printfn "%s" (out.ToJsonString(JsonSerializerOptions(WriteIndented = true)))
        else
            printfn "=== Connection Presets (%d) ===" state.ConnectionPresets.Length
            for p in state.ConnectionPresets do
                let marker = if p.Id = state.ActiveConnectionId then "*" else " "
                printfn " [%s] %-28s | model=%-22s | lang=%-4s | key=%-16s | server=%s (id=%s)"
                    marker p.Name.Value p.Model p.Language (keyStatus p.ApiKey) p.ServerAddress p.Id.Value

            let ppStatus =
                match state.PostProcessingEnabled with
                | Some true  -> "Enabled"
                | Some false -> "Disabled"
                | None       -> "Unknown"
            printfn ""
            printfn "=== Post-Processing Presets (%d) [Global Switch: %s] ===" state.PostProcessingPresets.Length ppStatus
            for p in state.PostProcessingPresets do
                let marker = if p.Id = state.ActivePostProcessingId then "*" else " "
                let dsInfo = if p.DatasetSavingEnabled then sprintf "on (%s)" p.DatasetFilePath else "off"
                printfn " [%s] %-28s | model=%-22s | dataset=%-12s | key=%-16s | url=%s (id=%s)"
                    marker p.Name.Value p.PostProcessingModelName dsInfo (keyStatus p.PostProcessingApiKey) p.PostProcessingApiUrl p.Id.Value

    let printSingle (asJson: bool) (kind: PresetKind) (selector: string) (state: ConfigState) : Result<unit, PresetError> =
        match kind with
        | Connection ->
            match Domain.tryFindConnection selector state.ConnectionPresets with
            | None -> Error (PresetNotFound (Connection, selector))
            | Some p ->
                if asJson then
                    let o = JsonObject()
                    o.["id"] <- JsonValue.Create(p.Id.Value)
                    o.["name"] <- JsonValue.Create(p.Name.Value)
                    o.["active"] <- JsonValue.Create(p.Id = state.ActiveConnectionId)
                    o.["serverAddress"] <- JsonValue.Create(p.ServerAddress)
                    o.["hasApiKey"] <- JsonValue.Create(not (String.IsNullOrWhiteSpace p.ApiKey))
                    o.["model"] <- JsonValue.Create(p.Model)
                    o.["language"] <- JsonValue.Create(p.Language)
                    o.["prompt"] <- JsonValue.Create(p.Prompt)
                    o.["useJsonTranscriptionResponse"] <- JsonValue.Create(p.UseJsonTranscriptionResponse)
                    printfn "%s" (o.ToJsonString(JsonSerializerOptions(WriteIndented = true)))
                else
                    printfn "Connection Preset: %s %s" p.Name.Value (if p.Id = state.ActiveConnectionId then "(ACTIVE)" else "")
                    printfn "  Id:           %s" p.Id.Value
                    printfn "  Server:       %s" p.ServerAddress
                    printfn "  ApiKey:       %s" (keyStatus p.ApiKey)
                    printfn "  Model:        %s" p.Model
                    printfn "  Language:     %s" p.Language
                    printfn "  UseJsonResp:  %b" p.UseJsonTranscriptionResponse
                    printfn "  Prompt:\n%s" (if String.IsNullOrEmpty p.Prompt then "    (empty)" else p.Prompt)
                Ok ()
        | PostProcessing ->
            match Domain.tryFindPostProcessing selector state.PostProcessingPresets with
            | None -> Error (PresetNotFound (PostProcessing, selector))
            | Some p ->
                if asJson then
                    let o = JsonObject()
                    o.["id"] <- JsonValue.Create(p.Id.Value)
                    o.["name"] <- JsonValue.Create(p.Name.Value)
                    o.["active"] <- JsonValue.Create(p.Id = state.ActivePostProcessingId)
                    o.["apiUrl"] <- JsonValue.Create(p.PostProcessingApiUrl)
                    o.["hasApiKey"] <- JsonValue.Create(not (String.IsNullOrWhiteSpace p.PostProcessingApiKey))
                    o.["modelName"] <- JsonValue.Create(p.PostProcessingModelName)
                    o.["prompt"] <- JsonValue.Create(p.PostProcessingPrompt)
                    o.["datasetSavingEnabled"] <- JsonValue.Create(p.DatasetSavingEnabled)
                    o.["datasetFilePath"] <- JsonValue.Create(p.DatasetFilePath)
                    printfn "%s" (o.ToJsonString(JsonSerializerOptions(WriteIndented = true)))
                else
                    printfn "Post-Processing Preset: %s %s" p.Name.Value (if p.Id = state.ActivePostProcessingId then "(ACTIVE)" else "")
                    printfn "  Id:           %s" p.Id.Value
                    printfn "  ApiUrl:       %s" p.PostProcessingApiUrl
                    printfn "  ApiKey:       %s" (keyStatus p.PostProcessingApiKey)
                    printfn "  ModelName:    %s" p.PostProcessingModelName
                    printfn "  DatasetSave:  %b (%s)" p.DatasetSavingEnabled p.DatasetFilePath
                    printfn "  Prompt:\n%s" (if String.IsNullOrEmpty p.PostProcessingPrompt then "    (empty)" else p.PostProcessingPrompt)
                Ok ()

// ============================================================================
// 6. Composition Root
// ============================================================================

let run (rawArgs: string array) : int =
    let result =
        match Cli.parse rawArgs with
        | Error err -> Error err
        | Ok (_, Help) ->
            printfn "%s" Cli.usageText
            Ok ()
        | Ok (globals, cmd) ->
            match Storage.loadJsonObject globals.ConfigPath with
            | Error err -> Error err
            | Ok root ->
                let initialState, wasLegacy = JsonCodec.extractState root
                match cmd with
                | Help -> Ok ()
                | ListPresets ->
                    Display.printState globals.JsonOutput initialState
                    Ok ()
                | ShowPreset (kind, selector) ->
                    Display.printSingle globals.JsonOutput kind selector initialState
                | Mutate actions ->
                    match Domain.applyActions actions initialState with
                    | Error err -> Error err
                    | Ok nextState ->
                        if not globals.DryRun then
                            JsonCodec.writeStateToRoot nextState root
                            |> Storage.saveAtomically wasLegacy globals.ConfigPath
                        else
                            eprintfn "[DRY-RUN] Validated successfully; no changes written to %s" globals.ConfigPath
                        Display.printState globals.JsonOutput nextState
                        Ok ()
                | ApplyBatch batchPath ->
                    let batchRead =
                        if batchPath = "-" then Ok (Console.In.ReadToEnd())
                        elif File.Exists batchPath then Ok (File.ReadAllText batchPath)
                        else Error (ConfigFileNotFound batchPath)
                    match batchRead |> Result.bind JsonCodec.parseBatchJson |> Result.bind (fun acts -> Domain.applyActions acts initialState) with
                    | Error err -> Error err
                    | Ok nextState ->
                        if not globals.DryRun then
                            JsonCodec.writeStateToRoot nextState root
                            |> Storage.saveAtomically wasLegacy globals.ConfigPath
                        else
                            eprintfn "[DRY-RUN] Batch validated successfully; no changes written to %s" globals.ConfigPath
                        Display.printState globals.JsonOutput nextState
                        Ok ()

    match result with
    | Ok () -> 0
    | Error err ->
        eprintfn "Error: %s" (PresetError.format err)
        1

let scriptArgs =
    fsi.CommandLineArgs
    |> Array.skip 1

exit (run scriptArgs)
