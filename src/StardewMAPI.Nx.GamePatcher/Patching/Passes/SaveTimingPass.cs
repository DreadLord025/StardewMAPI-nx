using Mono.Cecil;
using Mono.Cecil.Cil;

namespace StardewMAPI.Nx.GamePatcher.Patching.Passes;

/// <summary>
/// Diagnostic-only, opt-in pass: injects <c>StardewMAPI.Nx.Diagnostics.SaveTiming.Mark(string)</c> calls (which print
/// <c>save-timing: &lt;label&gt; t=&lt;ms&gt;ms</c> to stdout, i.e. the launcher log) at the phase boundaries of the save
/// and load paths so hardware timings show where the time goes:
/// <list type="bullet">
/// <item><description>save (<c>SaveGame/&lt;getSaveEnumerator&gt;d__*::MoveNext</c>): main XML serialization, main file write (and zlib compression when <c>compress-saves-zlib</c> is applied), SaveGameInfo XML, renames;</description></item>
/// <item><description>load (<c>SaveGame/&lt;getLoadEnumerator&gt;d__*</c>, its read task, <c>TryReadSaveFile</c>, <c>Game1.loadForNewGame</c>, <c>SaveGame.loadDataToFarmer</c>, <c>SaveGame.loadDataToLocations</c>, <c>LoadGameMenu.TryReadSaveInfo</c>): file read, XML deserialization, and every load phase begin/end.</description></item>
/// </list>
/// The helper is a new type added to the game assembly (no new assembly reference: <c>System.Console.WriteLine(string)</c>
/// and <c>System.Diagnostics.Stopwatch</c> are already used by the game); the <c>t=</c> value is
/// <c>Stopwatch.GetTimestamp()</c> scaled to milliseconds since boot, so every line is self-contained and deltas are
/// computed from consecutive timestamps. This pass changes no save format or game logic; it is meant for a diagnostic
/// NRO/NSP build only. Opt-in: <c>--save-timing</c> (or <c>--pass save-timing</c>).
/// </summary>
internal sealed class SaveTimingPass : IOptInPatchPass
{
    internal const string HelperTypeName = "StardewMAPI.Nx.Diagnostics.SaveTiming";
    internal const string MarkMethodName = "Mark";
    internal const string SaveGameTypeName = "StardewValley.SaveGame";
    internal const string Game1TypeName = "StardewValley.Game1";
    internal const string SaveSerializerTypeName = "StardewValley.SaveSerialization.SaveSerializer";
    internal const string LoadGameMenuTypeName = "StardewValley.Menus.LoadGameMenu";
    internal const string SaveStateMachinePrefix = "<getSaveEnumerator>d__";
    internal const string LoadStateMachinePrefix = "<getLoadEnumerator>d__";
    internal const string LegacyShimsTypeName = "StardewValley.LegacyShims";
    internal const string MoveFileWithOverwriteName = "MoveFileWithOverwrite";

    public GamePatchDefinition Definition { get; } = new(
        GamePatchCatalog.SaveTimingId,
        "Log save/load phase timings (diagnostic, opt-in)",
        "Adds a StardewMAPI.Nx.Diagnostics.SaveTiming helper type (Mark(string) prints 'save-timing: <label> t=<ms>ms' to stdout -> launcher.log) and calls it at the save/load phase boundaries: SaveGame.getSaveEnumerator MoveNext (main XML serialization, main file write, SaveGameInfo XML, renames), SaveGame.getLoadEnumerator MoveNext (start/end), its read task, SaveGame.TryReadSaveFile (file read, XML deserialization), Game1.loadForNewGame, SaveGame.loadDataToFarmer, SaveGame.loadDataToLocations and LoadGameMenu.TryReadSaveInfo. Diagnostic build only; changes no save format or game logic.",
        "StardewValley.SaveGame/<getSaveEnumerator>d__*::MoveNext, StardewValley.SaveGame/<getLoadEnumerator>d__*::MoveNext, SaveGame.TryReadSaveFile, the <getLoadEnumerator>b__ read-task lambda, Game1.loadForNewGame(bool), SaveGame.loadDataToFarmer(Farmer), SaveGame.loadDataToLocations(List<GameLocation>), LoadGameMenu.<FindSaveGames>g__TryReadSaveInfo|45_1",
        GamePatchRisk.Low,
        "Opt-in diagnostic: selected only with --save-timing (or --pass save-timing); never part of the default pass set. Adds one type to Stardew Valley.dll and Console.WriteLine calls on the save/load paths (a dozen lines per save/load). For a diagnostic NRO/NSP build only: remove the flags for release builds.");

    public GamePatchResult Execute(GamePatchExecution execution)
    {
        ArgumentNullException.ThrowIfNull(execution);
        ModuleDefinition module = execution.Module;
        TypeDefinition? saveGame = module.GetType(SaveGameTypeName);
        if (saveGame is null)
        {
            return execution.Skipped($"Target type '{SaveGameTypeName}' was not found in this assembly.");
        }

        if (module.GetType(HelperTypeName) is not null)
        {
            return execution.Skipped($"Already patched: '{HelperTypeName}' is already present in this assembly.");
        }

        if (FindStateMachine(module, SaveStateMachinePrefix) is not { } saveStateMachine)
        {
            return execution.Unsupported($"Expected exactly one '{SaveGameTypeName}/{SaveStateMachinePrefix}*' state machine; refusing to patch.");
        }

        if (FindStateMachine(module, LoadStateMachinePrefix) is not { } loadStateMachine)
        {
            return execution.Unsupported($"Expected exactly one '{SaveGameTypeName}/{LoadStateMachinePrefix}*' state machine; refusing to patch.");
        }

        MethodDefinition? saveMoveNext = FindMoveNext(saveStateMachine);
        MethodDefinition? loadMoveNext = FindMoveNext(loadStateMachine);
        MethodDefinition? tryReadSaveFile = CecilMatch.FindMethod(saveGame, "TryReadSaveFile", static method => method.IsStatic && method.Parameters.Count == 3);
        MethodDefinition? readTask = module.GetTypes()
            .Where(type => type.DeclaringType?.FullName == SaveGameTypeName)
            .SelectMany(static type => type.Methods)
            .FirstOrDefault(static method => method.Name.StartsWith("<getLoadEnumerator>b__", StringComparison.Ordinal)
                && method.HasBody
                && method.Body.Instructions.Any(static instruction => instruction.Operand is MethodReference called && called.Name == "TryReadSaveFileWithFallback"));
        TypeDefinition? game1 = module.GetType(Game1TypeName);
        MethodDefinition? loadForNewGame = game1 is null ? null : CecilMatch.FindMethod(game1, "loadForNewGame", static method => !method.IsStatic && method.Parameters.Count == 1 && method.Parameters[0].ParameterType.FullName == "System.Boolean");
        MethodDefinition? loadDataToFarmer = CecilMatch.FindMethod(saveGame, "loadDataToFarmer", static method => method.IsStatic && method.Parameters.Count == 1 && method.Parameters[0].ParameterType.FullName == "StardewValley.Farmer");
        MethodDefinition? loadDataToLocations = CecilMatch.FindMethod(saveGame, "loadDataToLocations", static method => method.IsStatic && method.Parameters.Count == 1 && method.Parameters[0].ParameterType.FullName == "System.Collections.Generic.List`1<StardewValley.GameLocation>");
        MethodDefinition? tryReadSaveInfo = module.GetTypes()
            .SelectMany(static type => type.Methods)
            .FirstOrDefault(static method => method.Name.StartsWith("<FindSaveGames>g__TryReadSaveInfo|", StringComparison.Ordinal)
                && method.HasBody
                && method.ReturnType.FullName == "StardewValley.Farmer"
                && method.Body.Instructions.Any(static instruction => instruction.Operand is MethodReference called && called.Name == "Deserialize" && called.DeclaringType.FullName == SaveSerializerTypeName));

        if (saveMoveNext is null || loadMoveNext is null || tryReadSaveFile is null || readTask is null || loadForNewGame is null || loadDataToFarmer is null || loadDataToLocations is null)
        {
            return execution.Unsupported(
                "Expected save/load methods were not found (SaveGame/<getSaveEnumerator>d__*::MoveNext, SaveGame/<getLoadEnumerator>d__*::MoveNext, TryReadSaveFile, the <getLoadEnumerator>b__ read task, Game1.loadForNewGame, SaveGame.loadDataToFarmer, SaveGame.loadDataToLocations); refusing to patch.");
        }

        var commits = new List<(MethodDefinition Method, IReadOnlyList<MarkPoint> Points, string Edit)>();

        // --- SaveGame/<getSaveEnumerator>d__*::MoveNext --------------------------------------------------------
        Mono.Collections.Generic.Collection<Instruction> saveInstructions = saveMoveNext.Body.Instructions;
        Instruction? mainSerialize = saveInstructions.FirstOrDefault(instruction => IsSerializerCall(instruction, "SaveGame"));
        bool isJsonMain = false;
        if (mainSerialize is null)
        {
            // json-saves build: the main-save XML block was replaced by SaveJsonCodec.Write(mstream1, saveData).
            mainSerialize = saveInstructions.FirstOrDefault(instruction => IsSaveCodecCall(instruction, "Write"));
            isJsonMain = mainSerialize is not null;
        }

        Instruction? infoSerialize = saveInstructions.FirstOrDefault(instruction => IsSerializerCall(instruction, "Farmer"));
        Instruction? writeCall = saveInstructions.FirstOrDefault(instruction => instruction.OpCode.Code == Code.Callvirt
            && instruction.Operand is MethodReference called
            && called.DeclaringType.FullName == "System.IO.Stream"
            && called.Name == "Write"
            && called.Parameters.Count == 3);
        if (mainSerialize is null || writeCall is null)
        {
            return execution.Unsupported($"{IlFormatting.MethodDisplayName(saveMoveNext)} does not contain the SaveSerializer.Serialize<SaveGame> call and/or the main Stream::Write(byte[], int, int) call; refusing to patch.");
        }

        var savePoints = new List<MarkPoint>();
        Instruction? mainXmlBegin = FindPrecedingStateStore(saveInstructions, saveInstructions.IndexOf(mainSerialize));
        Instruction? mainXmlEnd = isJsonMain
            ? (saveInstructions.IndexOf(mainSerialize) + 1 < saveInstructions.Count ? saveInstructions[saveInstructions.IndexOf(mainSerialize) + 1] : null)
            : FindForwardStreamClose(saveInstructions, saveInstructions.IndexOf(mainSerialize));
        if (mainXmlBegin is null || mainXmlEnd is null)
        {
            return execution.Unsupported($"{IlFormatting.MethodDisplayName(saveMoveNext)}: could not locate the main-save XML serialization boundaries; refusing to patch.");
        }

        savePoints.Add(new MarkPoint(mainXmlBegin, Before: false, Retarget: false, "save.main.xml.begin"));
        // json-saves build: the marker goes before the instruction right after the SaveJsonCodec.Write call, i.e. right
        // after the JSON serialization + zlib compression finished (the label stays save.main.xml.end for log stability).
        savePoints.Add(new MarkPoint(mainXmlEnd, Before: isJsonMain, Retarget: false, "save.main.xml.end"));

        int writeIndex = saveInstructions.IndexOf(writeCall);
        int writeStartIndex = writeIndex - 9;
        if (!MatchesWriteArgs(saveInstructions, writeStartIndex, writeIndex))
        {
            return execution.Unsupported($"{IlFormatting.MethodDisplayName(saveMoveNext)}: the Stream::Write call is not preceded by the expected save buffer argument sequence; refusing to patch.");
        }

        int writePhaseStart = MatchesZlibCompressSequence(saveInstructions, writeStartIndex - 5) ? writeStartIndex - 5 : writeStartIndex;
        Instruction? writeBegin = FindPrecedingStateStore(saveInstructions, writePhaseStart);
        Instruction? writeEnd = FindForwardStreamClose(saveInstructions, writeIndex);
        if (writeBegin is null || writeEnd is null)
        {
            return execution.Unsupported($"{IlFormatting.MethodDisplayName(saveMoveNext)}: could not locate the main-save write boundaries; refusing to patch.");
        }

        savePoints.Add(new MarkPoint(writeBegin, Before: false, Retarget: false, "save.main.write.begin"));
        savePoints.Add(new MarkPoint(writeEnd, Before: false, Retarget: false, "save.main.write.end"));

        if (infoSerialize is not null)
        {
            int infoIndex = saveInstructions.IndexOf(infoSerialize);
            Instruction? infoBegin = null;
            for (int i = infoIndex - 1; i >= 0 && i >= infoIndex - 20; i--)
            {
                if (IsLocalStore(saveInstructions[i]))
                {
                    infoBegin = saveInstructions[i];
                    break;
                }
            }

            Instruction? infoEnd = FindForwardStreamClose(saveInstructions, infoIndex);
            if (infoBegin is not null && infoEnd is not null)
            {
                savePoints.Add(new MarkPoint(infoBegin, Before: false, Retarget: false, "save.info.xml.begin"));
                savePoints.Add(new MarkPoint(infoEnd, Before: false, Retarget: false, "save.info.xml.end"));
            }
        }

        Instruction? lastRename = saveInstructions.LastOrDefault(instruction => instruction.OpCode.Code is Code.Call or Code.Callvirt
            && instruction.Operand is MethodReference called
            && called.DeclaringType.FullName == LegacyShimsTypeName
            && called.Name == MoveFileWithOverwriteName);
        if (lastRename is not null)
        {
            savePoints.Add(new MarkPoint(lastRename, Before: false, Retarget: false, "save.rename.end"));
        }

        commits.Add((saveMoveNext, savePoints, "log save phase timings (main XML serialization, main file write/compression, SaveGameInfo XML, renames)"));

        // --- SaveGame.TryReadSaveFile -------------------------------------------------------------------------
        Mono.Collections.Generic.Collection<Instruction> readInstructions = tryReadSaveFile.Body.Instructions;
        Instruction? readAllBytes = readInstructions.FirstOrDefault(instruction => instruction.OpCode.Code == Code.Call
            && instruction.Operand is MethodReference called
            && called.DeclaringType.FullName == "System.IO.File"
            && called.Name == "ReadAllBytes"
            && called.Parameters.Count == 1);
        Instruction? deserialize = readInstructions.FirstOrDefault(instruction => IsSerializerCall(instruction, "SaveGame") || (instruction.OpCode.Code == Code.Call
            && instruction.Operand is MethodReference m
            && m.DeclaringType.FullName == SaveSerializerTypeName
            && m.Name == "Deserialize"
            && m is GenericInstanceMethod generic
            && generic.GenericArguments.Count == 1
            && generic.GenericArguments[0].FullName == "StardewValley.SaveGame"))
            ?? readInstructions.FirstOrDefault(instruction => IsSaveCodecCall(instruction, "Deserialize"));
        if (readAllBytes is null || deserialize is null)
        {
            return execution.Unsupported($"{IlFormatting.MethodDisplayName(tryReadSaveFile)} does not contain File.ReadAllBytes and/or SaveSerializer.Deserialize<SaveGame>; refusing to patch.");
        }

        var readPoints = new List<MarkPoint>();
        int readAllIndex = readInstructions.IndexOf(readAllBytes);
        Instruction? readAllAnchor = readAllIndex > 0 ? readInstructions[readAllIndex - 1] : null;
        Instruction? readEndAnchor = FindForwardLocalStore(readInstructions, readAllIndex);
        if (readAllAnchor is null || readEndAnchor is null)
        {
            return execution.Unsupported($"{IlFormatting.MethodDisplayName(tryReadSaveFile)}: could not locate the file read boundaries; refusing to patch.");
        }

        readPoints.Add(new MarkPoint(readAllAnchor, Before: true, Retarget: false, "load.file.read.begin"));
        readPoints.Add(new MarkPoint(readEndAnchor, Before: false, Retarget: false, "load.file.read.end"));

        int deserializeIndex = readInstructions.IndexOf(deserialize);
        Instruction? deserializeAnchor = null;
        for (int i = deserializeIndex - 1; i >= 0; i--)
        {
            if (IsControlFlowTarget(tryReadSaveFile, readInstructions[i]))
            {
                deserializeAnchor = readInstructions[i];
                break;
            }
        }

        Instruction? deserializeEndAnchor = FindForwardLocalStore(readInstructions, deserializeIndex);
        if (deserializeAnchor is null || deserializeEndAnchor is null)
        {
            return execution.Unsupported($"{IlFormatting.MethodDisplayName(tryReadSaveFile)}: could not locate the XML deserialization boundaries; refusing to patch.");
        }

        readPoints.Add(new MarkPoint(deserializeAnchor, Before: true, Retarget: true, "load.xml.deserialize.begin"));
        readPoints.Add(new MarkPoint(deserializeEndAnchor, Before: false, Retarget: false, "load.xml.deserialize.end"));
        commits.Add((tryReadSaveFile, readPoints, "log save file read and SaveGame XML deserialization timings"));

        // --- read task lambda (<getLoadEnumerator>b__*) ------------------------------------------------------
        Mono.Collections.Generic.Collection<Instruction> taskInstructions = readTask.Body.Instructions;
        Instruction taskRet = taskInstructions[^1];
        if (taskRet.OpCode.Code != Code.Ret || readTask.ReturnType.FullName != "System.Void")
        {
            return execution.Unsupported($"{IlFormatting.MethodDisplayName(readTask)} does not end with a void ret; refusing to patch.");
        }

        commits.Add((readTask,
            [
                new MarkPoint(taskInstructions[0], Before: true, Retarget: false, "load.task.begin"),
                new MarkPoint(taskRet, Before: true, Retarget: true, "load.task.end"),
            ],
            "log the whole save read task (TryReadSaveFileWithFallback) duration"));

        // --- SaveGame/<getLoadEnumerator>d__*::MoveNext ----------------------------------------------------
        Mono.Collections.Generic.Collection<Instruction> loadInstructions = loadMoveNext.Body.Instructions;
        Instruction? stopwatchStore = loadInstructions.FirstOrDefault(instruction => instruction.OpCode.Code == Code.Stfld
            && instruction.Operand is FieldReference field
            && field.FieldType.FullName == "System.Diagnostics.Stopwatch");
        Instruction? lastStateStore = loadInstructions.LastOrDefault(instruction => instruction.OpCode.Code == Code.Stfld
            && instruction.Operand is FieldReference field
            && field.Name == "<>1__state");
        if (stopwatchStore is null || lastStateStore is null)
        {
            return execution.Unsupported($"{IlFormatting.MethodDisplayName(loadMoveNext)}: could not locate the stopwatch field store / final state store; refusing to patch.");
        }

        commits.Add((loadMoveNext,
            [
                new MarkPoint(stopwatchStore, Before: false, Retarget: false, "load.begin"),
                new MarkPoint(lastStateStore, Before: false, Retarget: false, "load.done"),
            ],
            "log the load coroutine start and completion timestamps"));

        // --- phase methods (entry + every void ret) --------------------------------------------------------
        AddVoidMethodBoundary(commits, loadForNewGame, "load.newgame.begin", "load.newgame.end", "Game1.loadForNewGame");
        AddVoidMethodBoundary(commits, loadDataToFarmer, "load.farmer.begin", "load.farmer.end", "SaveGame.loadDataToFarmer");
        AddVoidMethodBoundary(commits, loadDataToLocations, "load.locations.begin", "load.locations.end", "SaveGame.loadDataToLocations");

        // Finer sub-phase marks inside the two multi-second load phases (Game1.loadForNewGame ~3 s and
        // SaveGame.loadDataToLocations ~5 s on Switch) so the launcher log shows where that time goes
        // (AddLocations builds every map/location, WarpPathfindingCache.PopulateCache, seasonal graphics,
        // MigrateLostVillagers, and the final Utility.ForEachLocation character pass).
        TryAddCallBoundary(commits, loadForNewGame, "AddLocations", null, "load.newgame.addlocations.begin", "load.newgame.addlocations.end", "Game1.loadForNewGame AddLocations");
        TryAddCallBoundary(commits, loadForNewGame, "PopulateCache", "StardewValley.Pathfinding.WarpPathfindingCache", "load.newgame.pathcache.begin", "load.newgame.pathcache.end", "Game1.loadForNewGame WarpPathfindingCache.PopulateCache");
        TryAddCallBoundary(commits, loadForNewGame, "setGraphicsForSeason", null, "load.newgame.season_graphics.begin", "load.newgame.season_graphics.end", "Game1.loadForNewGame setGraphicsForSeason");
        TryAddCallBoundary(commits, loadDataToLocations, "MigrateLostVillagers", null, "load.locations.migrate.begin", "load.locations.migrate.end", "SaveGame.loadDataToLocations MigrateLostVillagers");
        TryAddCallBoundary(commits, loadDataToLocations, "ForEachLocation", "StardewValley.Utility", "load.locations.characters.begin", "load.locations.characters.end", "SaveGame.loadDataToLocations final character pass");

        // Next-level detail marks (still diagnostic-only): split load.newgame.addlocations into `new Farm` and
        // per-location construction (Game1.AddLocations -> Game1.CreateGameLocation -> GameLocation ctor ->
        // reloadMap [loadMap: Map XNB load, seasonal tile sheets, tile sheets, lights] + loadObjects [warps, path
        // objects, spawnObjects, doors]) and load.locations.characters into per-NPC work (initializeCharacter,
        // reloadData, reloadSprite -> ChooseAppearance [portraits/sprites], TryLoadSchedule, dialogues, ...).
        // These labels repeat once per location (84x) / per NPC (~40-60x); pair consecutive begin/end lines by
        // label to get sums and per-item outliers.
        TryAddNewObjBoundary(commits, loadForNewGame, "StardewValley.Farm", "load.newgame.farm.begin", "load.newgame.farm.end", "Game1.loadForNewGame new Farm");
        TypeDefinition? addLocationsMethodOwner = game1;
        TypeDefinition? gameLocation = module.GetType("StardewValley.GameLocation");
        TypeDefinition? npc = module.GetType("StardewValley.NPC");
        if (addLocationsMethodOwner is not null)
        {
            MethodDefinition? addLocations = CecilMatch.FindMethod(addLocationsMethodOwner, "AddLocations", static method => method.IsStatic && method.Parameters.Count == 0);
            if (addLocations is not null)
            {
                TryAddAllCallBoundaries(commits, addLocations, "CreateGameLocation", "StardewValley.Game1", "gm.create.begin", "gm.create.end", "Game1.AddLocations CreateGameLocation");
            }

            MethodDefinition? createGameLocation = CecilMatch.FindMethod(addLocationsMethodOwner, "CreateGameLocation", static method => method.IsStatic && method.Parameters.Count == 2 && method.Parameters[1].ParameterType.FullName == "StardewValley.GameData.Locations.CreateLocationData");
            if (createGameLocation is not null)
            {
                TryAddCallBoundary(commits, createGameLocation, "GetType", "System.Type", "gm.create.type.begin", "gm.create.type.end", "Game1.CreateGameLocation Type.GetType");
                TryAddCallBoundary(commits, createGameLocation, "CreateInstance", "System.Activator", "gm.create.reflect.begin", "gm.create.reflect.end", "Game1.CreateGameLocation Activator.CreateInstance");
                TryAddNewObjBoundary(commits, createGameLocation, "StardewValley.GameLocation", "gm.create.new.begin", "gm.create.new.end", "Game1.CreateGameLocation new GameLocation");
            }
        }

        if (gameLocation is not null)
        {
            MethodDefinition? locationCtor = CecilMatch.FindMethod(gameLocation, ".ctor", static method => !method.IsStatic && method.Parameters.Count == 2 && method.Parameters[0].ParameterType.FullName == "System.String" && method.Parameters[1].ParameterType.FullName == "System.String");
            if (locationCtor is not null)
            {
                AddMethodBoundary(commits, locationCtor, "gm.ctor.begin", "gm.ctor.end", "GameLocation(string, string) ctor");
                TryAddCallBoundary(commits, locationCtor, "reloadMap", null, "gm.ctor.reloadmap.begin", "gm.ctor.reloadmap.end", "GameLocation ctor reloadMap");
                TryAddCallBoundary(commits, locationCtor, "loadObjects", null, "gm.ctor.loadobjects.begin", "gm.ctor.loadobjects.end", "GameLocation ctor loadObjects");
            }

            MethodDefinition? loadMap = CecilMatch.FindMethod(gameLocation, "loadMap", static method => !method.IsStatic && method.Parameters.Count == 2 && method.Parameters[0].ParameterType.FullName == "System.String");
            if (loadMap is not null)
            {
                AddMethodBoundary(commits, loadMap, "gm.loadmap.begin", "gm.loadmap.end", "GameLocation.loadMap");
                TryAddAllCallBoundaries(commits, loadMap, "Load", "StardewValley.LocalizedContentManager", "gm.loadmap.mapload.begin", "gm.loadmap.mapload.end", "GameLocation.loadMap map Load");
                TryAddCallBoundary(commits, loadMap, "updateSeasonalTileSheets", null, "gm.loadmap.season.begin", "gm.loadmap.season.end", "GameLocation.loadMap updateSeasonalTileSheets");
                TryAddCallBoundary(commits, loadMap, "LoadTileSheets", "xTile.Map", "gm.loadmap.tilesheets.begin", "gm.loadmap.tilesheets.end", "GameLocation.loadMap map.LoadTileSheets");
                TryAddCallBoundary(commits, loadMap, "loadLights", null, "gm.loadmap.lights.begin", "gm.loadmap.lights.end", "GameLocation.loadMap loadLights");
            }

            MethodDefinition? seasonal = CecilMatch.FindMethod(gameLocation, "updateSeasonalTileSheets", static method => !method.IsStatic && method.Parameters.Count == 1);
            if (seasonal is not null)
            {
                AddMethodBoundary(commits, seasonal, "gm.season.begin", "gm.season.end", "GameLocation.updateSeasonalTileSheets");
                TryAddCallBoundary(commits, seasonal, "LoadTileSheets", "xTile.Map", "gm.season.tilesheets.begin", "gm.season.tilesheets.end", "GameLocation.updateSeasonalTileSheets map.LoadTileSheets");
            }

            MethodDefinition? loadObjects = CecilMatch.FindMethod(gameLocation, "loadObjects", static method => !method.IsStatic && method.Parameters.Count == 0);
            if (loadObjects is not null)
            {
                AddMethodBoundary(commits, loadObjects, "gm.loadobjects.begin", "gm.loadobjects.end", "GameLocation.loadObjects");
                TryAddCallBoundary(commits, loadObjects, "updateWarps", null, "gm.loadobjects.warps.begin", "gm.loadobjects.warps.end", "GameLocation.loadObjects updateWarps");
                TryAddCallBoundary(commits, loadObjects, "loadPathsLayerObjectsInArea", null, "gm.loadobjects.paths.begin", "gm.loadobjects.paths.end", "GameLocation.loadObjects loadPathsLayerObjectsInArea");
                TryAddCallBoundary(commits, loadObjects, "spawnObjects", null, "gm.loadobjects.spawn.begin", "gm.loadobjects.spawn.end", "GameLocation.loadObjects spawnObjects");
                TryAddCallBoundary(commits, loadObjects, "updateDoors", null, "gm.loadobjects.doors.begin", "gm.loadobjects.doors.end", "GameLocation.loadObjects updateDoors");
            }
        }

        if (saveGame is not null)
        {
            MethodDefinition? initializeCharacter = CecilMatch.FindMethod(saveGame, "initializeCharacter", static method => method.IsStatic && method.Parameters.Count == 2 && method.Parameters[0].ParameterType.FullName == "StardewValley.NPC");
            if (initializeCharacter is not null)
            {
                AddMethodBoundary(commits, initializeCharacter, "char.init.begin", "char.init.end", "SaveGame.initializeCharacter");
            }
        }

        if (npc is not null)
        {
            MethodDefinition? reloadSprite = CecilMatch.FindMethod(npc, "reloadSprite", static method => !method.IsStatic && method.Parameters.Count == 1 && method.Parameters[0].ParameterType.FullName == "System.Boolean");
            if (reloadSprite is not null)
            {
                AddMethodBoundary(commits, reloadSprite, "npc.reloadsprite.begin", "npc.reloadsprite.end", "NPC.reloadSprite");
            }

            MethodDefinition? reloadData = CecilMatch.FindMethod(npc, "reloadData", static method => !method.IsStatic && method.Parameters.Count == 0);
            if (reloadData is not null)
            {
                AddMethodBoundary(commits, reloadData, "npc.reloaddata.begin", "npc.reloaddata.end", "NPC.reloadData");
            }

            MethodDefinition? chooseAppearance = CecilMatch.FindMethod(npc, "ChooseAppearance", static method => !method.IsStatic && method.Parameters.Count == 1);
            if (chooseAppearance is not null)
            {
                AddMethodBoundary(commits, chooseAppearance, "npc.chooseappearance.begin", "npc.chooseappearance.end", "NPC.ChooseAppearance");
            }

            MethodDefinition? tryLoadPortraits = CecilMatch.FindMethod(npc, "TryLoadPortraits", static method => !method.IsStatic && method.Parameters.Count == 3);
            if (tryLoadPortraits is not null)
            {
                AddMethodBoundary(commits, tryLoadPortraits, "npc.portraits.begin", "npc.portraits.end", "NPC.TryLoadPortraits");
            }

            MethodDefinition? tryLoadSprites = CecilMatch.FindMethod(npc, "TryLoadSprites", static method => !method.IsStatic && method.Parameters.Count == 3);
            if (tryLoadSprites is not null)
            {
                AddMethodBoundary(commits, tryLoadSprites, "npc.sprites.begin", "npc.sprites.end", "NPC.TryLoadSprites");
            }

            MethodDefinition? tryLoadSchedule = CecilMatch.FindMethod(npc, "TryLoadSchedule", static method => !method.IsStatic && method.Parameters.Count == 0);
            if (tryLoadSchedule is not null)
            {
                AddMethodBoundary(commits, tryLoadSchedule, "npc.schedule.begin", "npc.schedule.end", "NPC.TryLoadSchedule");
            }

            MethodDefinition? scheduleRaw = CecilMatch.FindMethod(npc, "getMasterScheduleRawData", static method => !method.IsStatic && method.Parameters.Count == 0);
            if (scheduleRaw is not null)
            {
                AddMethodBoundary(commits, scheduleRaw, "npc.schedraw.begin", "npc.schedraw.end", "NPC.getMasterScheduleRawData");
            }

            foreach ((string methodName, string label) in new[]
            {
                ("resetSeasonalDialogue", "npc.seasondialogue"),
                ("resetCurrentDialogue", "npc.currentdialogue"),
                ("performSpecialScheduleChanges", "npc.specialschedule"),
                ("updateConstructionAnimation", "npc.constructionanim"),
            })
            {
                MethodDefinition? method = CecilMatch.FindMethod(npc, methodName, static m => !m.IsStatic && m.Parameters.Count == 0);
                if (method is not null)
                {
                    AddMethodBoundary(commits, method, label + ".begin", label + ".end", "NPC." + methodName);
                }
            }
        }

        // All targets validated: add the helper type and commit the edits.
        var refs = new TimingReferences(module);
        MethodDefinition mark = EnsureMarkHelper(module, refs);
        foreach ((MethodDefinition method, IReadOnlyList<MarkPoint> points, string edit) in commits)
        {
            CommitMarkPoints(execution, method, mark, points, edit);
        }

        // --- LoadGameMenu.TryReadSaveInfo (optional: measured when the shape matches) ------------------------
        if (tryReadSaveInfo is not null && TryCommitTryReadSaveInfo(execution, tryReadSaveInfo, mark, refs, out string? infoNote))
        {
            execution.AddDetail(infoNote!);
        }
        else
        {
            execution.AddDetail($"Note: '{LoadGameMenuTypeName}.<FindSaveGames>g__TryReadSaveInfo' shape not matched; SaveGameInfo parse timing (load.menu.info.*) was not instrumented.");
        }

        execution.AddDetail(
            "Log lines (stdout -> launcher.log): 'save-timing: <label> t=<ms>ms' where t is Stopwatch.GetTimestamp() scaled to milliseconds since boot. "
            + "Save: save.main.xml.begin/end, save.main.write.begin/end, save.info.xml.begin/end, save.rename.end. "
            + "Load: load.begin, load.task.begin/end, load.file.read.begin/end, load.xml.deserialize.begin/end, load.newgame.begin/end (sub-phases load.newgame.addlocations.*, load.newgame.pathcache.*, load.newgame.season_graphics.*), load.farmer.begin/end, load.locations.begin/end (sub-phases load.locations.migrate.*, load.locations.characters.*), load.done, load.menu.info.begin/end. "
            + "Compare consecutive t values (later minus earlier) to get each phase duration.");
        return execution.Applied(
            $"Added diagnostic save/load phase timing: '{HelperTypeName}.{MarkMethodName}(string)' prints 'save-timing: <label> t=<ms>ms' to stdout at the boundaries of SaveGame save/load, file read, XML (de)serialization and the load phases. Diagnostic build only.");
    }

    private sealed record MarkPoint(Instruction Anchor, bool Before, bool Retarget, string Label);

    private static void CommitMarkPoints(GamePatchExecution execution, MethodDefinition method, MethodDefinition mark, IReadOnlyList<MarkPoint> points, string edit)
    {
        execution.CommitEdit(method, edit, editor =>
        {
            IList<Instruction> live = editor.Instructions;
            foreach (MarkPoint point in points)
            {
                int index = -1;
                for (int i = 0; i < live.Count; i++)
                {
                    if (ReferenceEquals(live[i], point.Anchor))
                    {
                        index = i;
                        break;
                    }
                }

                if (index < 0)
                {
                    throw new InvalidOperationException($"{IlFormatting.MethodDisplayName(method)} no longer contains the anchor instruction for '{point.Label}'.");
                }

                // A `ret` that is also an exception-handler boundary (the shared exit after try/catch) cannot have
                // instructions inserted before it: they would fall inside the handler region. For void methods the
                // stack is empty there, so turn the boundary ret into `br <appended block>` and append
                // `ldstr; call Mark; ret` at the end of the method. Every branch/leave that targeted the ret reaches
                // the appended mark through the br, and the handler boundary references stay valid.
                if (point.Before
                    && live[index].OpCode.Code == Code.Ret
                    && IsExceptionHandlerBoundary(method, live[index]))
                {
                    if (method.ReturnType.FullName != "System.Void")
                    {
                        throw new InvalidOperationException($"{IlFormatting.MethodDisplayName(method)}: the shared return instruction for '{point.Label}' is an exception handler boundary of a non-void method; refusing to patch.");
                    }

                    Instruction boundary = live[index];
                    Instruction appendedLabel = Instruction.Create(OpCodes.Ldstr, point.Label);
                    Instruction appendedCall = Instruction.Create(OpCodes.Call, mark);
                    Instruction appendedRet = Instruction.Create(OpCodes.Ret);
                    boundary.OpCode = OpCodes.Br;
                    boundary.Operand = appendedLabel;
                    live.Add(appendedLabel);
                    live.Add(appendedCall);
                    live.Add(appendedRet);
                    continue;
                }

                int insertIndex = point.Before ? index : index + 1;
                if (insertIndex < 0 || insertIndex > live.Count)
                {
                    throw new InvalidOperationException($"{IlFormatting.MethodDisplayName(method)}: invalid insertion index {insertIndex} for '{point.Label}'.");
                }

                if (insertIndex < live.Count
                    && IsExceptionHandlerBoundary(method, live[insertIndex])
                    && !(point.Before && IsOnlyTryStartBoundary(method, live[insertIndex])))
                {
                    throw new InvalidOperationException($"{IlFormatting.MethodDisplayName(method)}: the insertion point for '{point.Label}' is an exception handler boundary; refusing to patch.");
                }

                Instruction[] inserted =
                [
                    Instruction.Create(OpCodes.Ldstr, point.Label),
                    Instruction.Create(OpCodes.Call, mark),
                ];
                if (point.Retarget && insertIndex < live.Count)
                {
                    Instruction anchor = live[insertIndex];
                    if (IsExceptionHandlerBoundary(method, anchor) && !IsOnlyTryStartBoundary(method, anchor))
                    {
                        throw new InvalidOperationException($"{IlFormatting.MethodDisplayName(method)}: the retargeted insertion point for '{point.Label}' is an exception handler boundary; refusing to patch.");
                    }

                    foreach (Instruction instruction in live)
                    {
                        if (ReferenceEquals(instruction.Operand, anchor))
                        {
                            instruction.Operand = inserted[0];
                        }
                        else if (instruction.Operand is Instruction[] targets)
                        {
                            for (int t = 0; t < targets.Length; t++)
                            {
                                if (ReferenceEquals(targets[t], anchor))
                                {
                                    targets[t] = inserted[0];
                                }
                            }
                        }
                    }
                }

                for (int i = 0; i < inserted.Length; i++)
                {
                    live.Insert(insertIndex + i, inserted[i]);
                }
            }

            // Inserted marks shift branch distances: widen every short branch to its long form so Cecil never writes
            // an out-of-range 1-byte branch offset (the verifier caught this on GameLocation.loadObjects).
            foreach (Instruction instruction in live)
            {
                OpCode? wide = instruction.OpCode.Code switch
                {
                    Code.Br_S => OpCodes.Br,
                    Code.Brfalse_S => OpCodes.Brfalse,
                    Code.Brtrue_S => OpCodes.Brtrue,
                    Code.Beq_S => OpCodes.Beq,
                    Code.Bge_S => OpCodes.Bge,
                    Code.Bgt_S => OpCodes.Bgt,
                    Code.Ble_S => OpCodes.Ble,
                    Code.Blt_S => OpCodes.Blt,
                    Code.Bne_Un_S => OpCodes.Bne_Un,
                    Code.Bge_Un_S => OpCodes.Bge_Un,
                    Code.Bgt_Un_S => OpCodes.Bgt_Un,
                    Code.Ble_Un_S => OpCodes.Ble_Un,
                    Code.Blt_Un_S => OpCodes.Blt_Un,
                    Code.Leave_S => OpCodes.Leave,
                    _ => null,
                };
                if (wide is { } opCode)
                {
                    instruction.OpCode = opCode;
                }
            }

            if (editor.Method.Body.MaxStackSize < 4)
            {
                editor.Method.Body.MaxStackSize = 4;
            }
        });
    }

    private static bool TryAddCallBoundary(List<(MethodDefinition Method, IReadOnlyList<MarkPoint> Points, string Edit)> commits, MethodDefinition method, string calleeName, string? calleeDeclaringType, string beginLabel, string endLabel, string name)
    {
        Instruction? call = null;
        foreach (Instruction instruction in method.Body.Instructions)
        {
            if (instruction.OpCode.Code is Code.Call or Code.Callvirt
                && instruction.Operand is MethodReference called
                && called.Name == calleeName
                && (calleeDeclaringType is null || called.DeclaringType.FullName == calleeDeclaringType))
            {
                call = instruction;
                break;
            }
        }

        if (call is null)
        {
            return false;
        }

        // Retarget the begin mark: the call is often a branch target (e.g. an `if` whose join point is the call),
        // and a branch landing directly on the call would skip an un-retargeted begin mark (the
        // load.newgame.pathcache.begin missing-mark bug on loadedGame=true). Branches to the call now land on the
        // begin mark and fall through into the call.
        commits.Add((method,
            [
                new MarkPoint(call, Before: true, Retarget: true, beginLabel),
                new MarkPoint(call, Before: false, Retarget: false, endLabel),
            ],
            $"log {name} start/end timestamps"));
        return true;
    }

    private static bool TryAddAllCallBoundaries(List<(MethodDefinition Method, IReadOnlyList<MarkPoint> Points, string Edit)> commits, MethodDefinition method, string calleeName, string? calleeDeclaringType, string beginLabel, string endLabel, string name)
    {
        var points = new List<MarkPoint>();
        foreach (Instruction instruction in method.Body.Instructions)
        {
            if (instruction.OpCode.Code is Code.Call or Code.Callvirt
                && instruction.Operand is MethodReference called
                && called.Name == calleeName
                && (calleeDeclaringType is null || called.DeclaringType.FullName == calleeDeclaringType))
            {
                points.Add(new MarkPoint(instruction, Before: true, Retarget: true, beginLabel));
                points.Add(new MarkPoint(instruction, Before: false, Retarget: false, endLabel));
            }
        }

        if (points.Count == 0)
        {
            return false;
        }

        commits.Add((method, points, $"log {name} start/end timestamps"));
        return true;
    }

    private static bool TryAddNewObjBoundary(List<(MethodDefinition Method, IReadOnlyList<MarkPoint> Points, string Edit)> commits, MethodDefinition method, string typeName, string beginLabel, string endLabel, string name)
    {
        Instruction? newobj = null;
        foreach (Instruction instruction in method.Body.Instructions)
        {
            if (instruction.OpCode.Code == Code.Newobj
                && instruction.Operand is MethodReference ctor
                && ctor.DeclaringType.FullName == typeName)
            {
                newobj = instruction;
                break;
            }
        }

        if (newobj is null)
        {
            return false;
        }

        commits.Add((method,
            [
                new MarkPoint(newobj, Before: true, Retarget: true, beginLabel),
                new MarkPoint(newobj, Before: false, Retarget: false, endLabel),
            ],
            $"log {name} start/end timestamps"));
        return true;
    }

    private static void AddVoidMethodBoundary(List<(MethodDefinition Method, IReadOnlyList<MarkPoint> Points, string Edit)> commits, MethodDefinition method, string beginLabel, string endLabel, string name)
    {
        if (method.ReturnType.FullName != "System.Void")
        {
            throw new InvalidOperationException($"'{name}' does not return void; cannot place the end mark before its ret.");
        }

        AddMethodBoundary(commits, method, beginLabel, endLabel, name);
    }

    private static void AddMethodBoundary(List<(MethodDefinition Method, IReadOnlyList<MarkPoint> Points, string Edit)> commits, MethodDefinition method, string beginLabel, string endLabel, string name)
    {
        Mono.Collections.Generic.Collection<Instruction> instructions = method.Body.Instructions;
        var points = new List<MarkPoint> { new(instructions[0], Before: true, Retarget: true, beginLabel) };
        foreach (Instruction instruction in instructions)
        {
            if (instruction.OpCode.Code == Code.Ret)
            {
                // Inserting the mark immediately before `ret` leaves a non-void return value under the two
                // inserted stack items (ldstr; call Mark consumes the string) and ret pops the value as before.
                points.Add(new MarkPoint(instruction, Before: true, Retarget: true, endLabel));
            }
        }

        commits.Add((method, points, $"log {name} begin/end timestamps"));
    }

    private static bool TryCommitTryReadSaveInfo(GamePatchExecution execution, MethodDefinition method, MethodDefinition mark, TimingReferences refs, out string? note)
    {
        note = null;
        Mono.Collections.Generic.Collection<Instruction> instructions = method.Body.Instructions;
        if (instructions.Count < 2
            || instructions[^1].OpCode.Code != Code.Ret
            || instructions[^2].OpCode.Code is not (Code.Call or Code.Callvirt)
            || instructions[^2].Operand is not MethodReference called
            || !called.Name.StartsWith("TryReadFile", StringComparison.Ordinal))
        {
            return false;
        }

        int countBefore = instructions.Count;
        execution.CommitEdit(method, "log SaveGameInfo (Farmer) parse begin/end timestamps", editor =>
        {
            IList<Instruction> live = editor.Instructions;
            Instruction ret = live[^1];
            Instruction call = live[^2];
            VariableDefinition local = new(method.ReturnType);
            method.Body.Variables.Add(local);
            method.Body.InitLocals = true;
            int endIndex = live.Count - 1;
            live.Insert(endIndex++, Instruction.Create(OpCodes.Stloc, local));
            live.Insert(endIndex++, Instruction.Create(OpCodes.Ldstr, "load.menu.info.end"));
            live.Insert(endIndex++, Instruction.Create(OpCodes.Call, mark));
            live.Insert(endIndex++, Instruction.Create(OpCodes.Ldloc, local));
            _ = call;
            _ = ret;
            live.Insert(0, Instruction.Create(OpCodes.Ldstr, "load.menu.info.begin"));
            live.Insert(1, Instruction.Create(OpCodes.Call, mark));
            if (method.Body.MaxStackSize < 4)
            {
                method.Body.MaxStackSize = 4;
            }
        });
        note = $"Instrumented '{LoadGameMenuTypeName}.{method.Name}' ({countBefore} -> {method.Body.Instructions.Count} instructions) with load.menu.info.begin/end.";
        return true;
    }

    private static TypeDefinition? FindStateMachine(ModuleDefinition module, string prefix)
    {
        List<TypeDefinition> matches = module.GetTypes()
            .Where(type => type.DeclaringType?.FullName == SaveGameTypeName && type.Name.StartsWith(prefix, StringComparison.Ordinal))
            .ToList();
        return matches.Count == 1 ? matches[0] : null;
    }

    private static MethodDefinition? FindMoveNext(TypeDefinition stateMachine) =>
        CecilMatch.FindMethod(stateMachine, "MoveNext", static method => method.HasBody && !method.IsStatic && method.Parameters.Count == 0 && method.ReturnType.MetadataType == MetadataType.Boolean);

    private static bool IsSerializerCall(Instruction instruction, string genericArgumentTypeName)
    {
        if (instruction.OpCode.Code is not (Code.Call or Code.Callvirt))
        {
            return false;
        }

        return instruction.Operand is GenericInstanceMethod generic
            && generic.ElementMethod.DeclaringType.FullName == SaveSerializerTypeName
            && generic.ElementMethod.Name == "Serialize"
            && generic.GenericArguments.Count == 1
            && generic.GenericArguments[0].FullName == "StardewValley." + genericArgumentTypeName;
    }

    private static bool IsSaveCodecCall(Instruction instruction, string methodName)
    {
        if (instruction.OpCode.Code is not (Code.Call or Code.Callvirt))
        {
            return false;
        }

        return instruction.Operand is MethodReference method
            && method.DeclaringType.FullName == GamePatchCatalog.SaveCodecTypeName
            && method.Name == methodName;
    }

    private static Instruction? FindPrecedingStateStore(Mono.Collections.Generic.Collection<Instruction> instructions, int beforeIndex)
    {
        for (int i = beforeIndex - 1; i >= 0 && i >= beforeIndex - 80; i--)
        {
            if (instructions[i].OpCode.Code == Code.Stfld && instructions[i].Operand is FieldReference field && field.Name == "<>1__state")
            {
                return instructions[i];
            }
        }

        return null;
    }

    private static Instruction? FindForwardStreamClose(Mono.Collections.Generic.Collection<Instruction> instructions, int fromIndex)
    {
        for (int i = fromIndex + 1; i < instructions.Count && i <= fromIndex + 40; i++)
        {
            if (instructions[i].OpCode.Code is Code.Call or Code.Callvirt
                && instructions[i].Operand is MethodReference called
                && called.DeclaringType.FullName == "System.IO.Stream"
                && called.Name == "Close")
            {
                return instructions[i];
            }
        }

        return null;
    }

    private static Instruction? FindForwardLocalStore(Mono.Collections.Generic.Collection<Instruction> instructions, int fromIndex)
    {
        for (int i = fromIndex + 1; i < instructions.Count && i <= fromIndex + 12; i++)
        {
            if (IsLocalStore(instructions[i]))
            {
                return instructions[i];
            }
        }

        return null;
    }

    private static bool IsLocalStore(Instruction instruction) => instruction.OpCode.Code is Code.Stloc or Code.Stloc_S or Code.Stloc_0 or Code.Stloc_1 or Code.Stloc_2 or Code.Stloc_3;

    private static bool MatchesWriteArgs(Mono.Collections.Generic.Collection<Instruction> instructions, int start, int writeIndex)
    {
        if (start < -1 || writeIndex - start != 9 || writeIndex >= instructions.Count)
        {
            return false;
        }

        if (start < 0)
        {
            return false;
        }

        Instruction[] w = [instructions[start], instructions[start + 1], instructions[start + 2], instructions[start + 3], instructions[start + 4], instructions[start + 5], instructions[start + 6], instructions[start + 7], instructions[start + 8]];
        return w[0].OpCode.Code == Code.Ldarg_0
            && w[1].OpCode.Code == Code.Ldfld && w[1].Operand is FieldReference streamField && streamField.FieldType.FullName == "System.IO.Stream"
            && w[2].OpCode.Code == Code.Ldarg_0
            && w[3].OpCode.Code == Code.Ldfld && w[3].Operand is FieldReference bufferField && bufferField.FieldType.FullName == "System.Byte[]"
            && w[4].OpCode.Code == Code.Ldc_I4_0
            && w[5].OpCode.Code == Code.Ldarg_0
            && w[6].OpCode.Code == Code.Ldfld && w[6].Operand is FieldReference bufferField2 && bufferField2.Name == bufferField.Name
            && w[7].OpCode.Code == Code.Ldlen
            && w[8].OpCode.Code == Code.Conv_I4;
    }

    private static bool MatchesZlibCompressSequence(Mono.Collections.Generic.Collection<Instruction> instructions, int start)
    {
        if (start < 0 || start + 5 >= instructions.Count)
        {
            return false;
        }

        return instructions[start].OpCode.Code == Code.Ldarg_0
            && instructions[start + 1].OpCode.Code == Code.Ldarg_0
            && instructions[start + 2].OpCode.Code == Code.Ldfld && instructions[start + 2].Operand is FieldReference f1 && f1.FieldType.FullName == "System.Byte[]"
            && instructions[start + 3].OpCode.Code == Code.Call && instructions[start + 3].Operand is MethodReference m && m.DeclaringType.FullName == "Ionic.Zlib.ZlibStream" && m.Name == "CompressBuffer"
            && instructions[start + 4].OpCode.Code == Code.Stfld && instructions[start + 4].Operand is FieldReference f2 && f2.Name == f1.Name;
    }

    private static bool IsControlFlowTarget(MethodDefinition method, Instruction candidate)
    {
        foreach (Instruction instruction in method.Body.Instructions)
        {
            if (ReferenceEquals(instruction.Operand, candidate))
            {
                return true;
            }

            if (instruction.Operand is Instruction[] targets && targets.Any(target => ReferenceEquals(target, candidate)))
            {
                return true;
            }
        }

        return IsExceptionHandlerBoundary(method, candidate);
    }

    private static bool IsExceptionHandlerBoundary(MethodDefinition method, Instruction candidate)
    {
        foreach (ExceptionHandler handler in method.Body.ExceptionHandlers)
        {
            if (ReferenceEquals(handler.TryStart, candidate)
                || ReferenceEquals(handler.TryEnd, candidate)
                || ReferenceEquals(handler.HandlerStart, candidate)
                || ReferenceEquals(handler.HandlerEnd, candidate)
                || ReferenceEquals(handler.FilterStart, candidate))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Gets whether <paramref name="candidate"/> is only referenced as a TryStart boundary (inserting before it stays outside the region).</summary>
    private static bool IsOnlyTryStartBoundary(MethodDefinition method, Instruction candidate)
    {
        bool isBoundary = false;
        foreach (ExceptionHandler handler in method.Body.ExceptionHandlers)
        {
            if (ReferenceEquals(handler.TryEnd, candidate)
                || ReferenceEquals(handler.HandlerStart, candidate)
                || ReferenceEquals(handler.HandlerEnd, candidate)
                || ReferenceEquals(handler.FilterStart, candidate))
            {
                return false;
            }

            isBoundary |= ReferenceEquals(handler.TryStart, candidate);
        }

        return isBoundary;
    }

    private static MethodDefinition EnsureMarkHelper(ModuleDefinition module, TimingReferences refs)
    {
        var helperType = new TypeDefinition(
            "StardewMAPI.Nx.Diagnostics",
            "SaveTiming",
            TypeAttributes.Public | TypeAttributes.Abstract | TypeAttributes.Sealed | TypeAttributes.BeforeFieldInit,
            module.TypeSystem.Object);
        var mark = new MethodDefinition(MarkMethodName, MethodAttributes.Public | MethodAttributes.Static | MethodAttributes.HideBySig, module.TypeSystem.Void);
        mark.Parameters.Add(new ParameterDefinition("label", ParameterAttributes.None, module.TypeSystem.String));
        mark.Body = new MethodBody(mark) { InitLocals = true, MaxStackSize = 4 };
        var il = mark.Body.GetILProcessor();
        var milliseconds = new VariableDefinition(module.TypeSystem.Int64);
        var message = new VariableDefinition(module.TypeSystem.String);
        mark.Body.Variables.Add(milliseconds);
        mark.Body.Variables.Add(message);

        // long ms = (long)(Stopwatch.GetTimestamp() * 1000.0 / Stopwatch.Frequency);
        il.Emit(OpCodes.Call, refs.StopwatchGetTimestamp);
        il.Emit(OpCodes.Conv_R8);
        il.Emit(OpCodes.Ldc_R8, 1000.0);
        il.Emit(OpCodes.Mul);
        il.Emit(OpCodes.Ldsfld, refs.StopwatchFrequency);
        il.Emit(OpCodes.Conv_R8);
        il.Emit(OpCodes.Div);
        il.Emit(OpCodes.Conv_I8);
        il.Emit(OpCodes.Stloc, milliseconds);

        // string message = "save-timing: " + label + " t=" + ms + "ms";
        il.Emit(OpCodes.Ldstr, "save-timing: ");
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Call, refs.StringConcat2);
        il.Emit(OpCodes.Ldstr, " t=");
        il.Emit(OpCodes.Call, refs.StringConcat2);
        il.Emit(OpCodes.Ldloca, milliseconds);
        il.Emit(OpCodes.Call, refs.Int64ToString);
        il.Emit(OpCodes.Call, refs.StringConcat2);
        il.Emit(OpCodes.Ldstr, "ms");
        il.Emit(OpCodes.Call, refs.StringConcat2);
        il.Emit(OpCodes.Stloc, message);

        // try { Console.WriteLine(message); } catch (Exception) { } so a log I/O failure never
        // turns diagnostics into a game crash.
        Instruction tryStart = Instruction.Create(OpCodes.Ldloc, message);
        il.Append(tryStart);
        il.Emit(OpCodes.Call, refs.ConsoleWriteLine);
        Instruction after = Instruction.Create(OpCodes.Ret);
        il.Emit(OpCodes.Leave, after);
        Instruction handlerStart = Instruction.Create(OpCodes.Pop);
        il.Append(handlerStart);
        il.Emit(OpCodes.Leave, after);
        il.Append(after);
        mark.Body.ExceptionHandlers.Add(new ExceptionHandler(ExceptionHandlerType.Catch)
        {
            CatchType = new TypeReference("System", "Exception", module, module.TypeSystem.CoreLibrary),
            TryStart = tryStart,
            TryEnd = handlerStart,
            HandlerStart = handlerStart,
            HandlerEnd = after,
        });

        helperType.Methods.Add(mark);
        module.Types.Add(helperType);
        return mark;
    }

    private sealed class TimingReferences
    {
        private readonly Dictionary<string, MethodReference> _methods = new(StringComparer.Ordinal);

        public TimingReferences(ModuleDefinition module)
        {
            foreach (TypeDefinition type in module.GetTypes())
            {
                foreach (MethodDefinition method in type.Methods)
                {
                    if (!method.HasBody)
                    {
                        continue;
                    }

                    foreach (Instruction instruction in method.Body.Instructions)
                    {
                        if (instruction.Operand is MethodReference called)
                        {
                            string key = $"{called.DeclaringType.FullName}::{called.Name}({string.Join(",", called.Parameters.Select(static parameter => parameter.ParameterType.FullName))})";
                            _methods.TryAdd(key, called);
                        }
                    }
                }
            }

            ConsoleWriteLine = Require("System.Console::WriteLine(System.String)");
            StringConcat2 = Require("System.String::Concat(System.String,System.String)");
            Int64ToString = Require("System.Int64::ToString()");
            TypeReference? stopwatch = module.GetTypeReferences().FirstOrDefault(static type => type.FullName == "System.Diagnostics.Stopwatch");
            if (stopwatch is null)
            {
                throw new InvalidOperationException("Type reference 'System.Diagnostics.Stopwatch' was not found in this game assembly.");
            }

            StopwatchGetTimestamp = new MethodReference("GetTimestamp", module.TypeSystem.Int64, stopwatch) { HasThis = false };
            StopwatchFrequency = new FieldReference("Frequency", module.TypeSystem.Int64, stopwatch);
        }

        public MethodReference ConsoleWriteLine { get; }

        public MethodReference StringConcat2 { get; }

        public MethodReference Int64ToString { get; }

        public MethodReference StopwatchGetTimestamp { get; }

        public FieldReference StopwatchFrequency { get; }

        private MethodReference Require(string key) =>
            _methods.TryGetValue(key, out MethodReference? method)
                ? method
                : throw new InvalidOperationException($"Required method reference '{key}' was not found in this game assembly.");
    }
}
