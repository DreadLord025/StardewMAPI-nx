using Mono.Cecil;
using Mono.Cecil.Cil;

namespace StardewMAPI.Nx.GamePatcher.Patching.Passes;

/// <summary>
/// Generic, mod-agnostic update LOD (v2) for NPCs/monsters that are not in the player's current location.
/// <para>
/// <c>Game1.UpdateLocations</c> calls <c>GameLocation.updateEvenIfFarmerIsntHere</c> for every loaded
/// location on every <c>Game1.Update</c>, and that method calls <c>updateCharacters(time)</c>, which runs
/// <c>NPC.update(time, this)</c> for every NPC of every location while <c>Game1.shouldTimePass()</c> is true
/// (hardware logs: <c>loc.upd2</c> ≈ 6.2 ms per Update on an SVE farm, ≈ 1.1 ms with the game paused).
/// v1 only throttled idle NPCs and left walking NPCs (<c>controller != null</c>), monsters and moving NPCs at
/// 60 Hz; bp42 showed <c>loc.upd2</c> still 8.1–8.5 ms during morning schedules when most remote NPCs walk,
/// so v2 also time-slices them.
/// </para>
/// <para>
/// The pass redirects the <c>callvirt Character.update(GameTime, GameLocation)</c> inside
/// <c>GameLocation.updateCharacters</c> to a generated static wrapper
/// <c>StardewMAPI.Nx.Diagnostics.NpcUpdateLod.Update(Character, GameTime, GameLocation)</c> (no new assembly
/// reference; the helper is AOT-compiled with the game assembly). Always full 60 Hz: current location (or
/// null current location), locations with farmers, active events/festivals
/// (<c>Game1.eventUp</c>/<c>Game1.isFestival()</c>/<c>location.currentEvent != null</c>), temporary locations,
/// <c>Horse</c>, <c>forceUpdateTimer &gt; 0</c>, <c>Npc.temporaryController != null</c> and
/// <c>Npc.DirectionsToNewLocation != null</c> (pending cross-location warp). With the default moving LOD,
/// every other non-current-location character — including <c>controller != null</c> walkers,
/// <c>IsWalkingInSquare</c>, <c>currentScheduleDelay &gt; 0</c>, <c>isMoving()</c> NPCs and <c>Monster</c>s — is
/// updated every <c>period</c>-th game tick (default 3 ≈ 20 Hz) and skipped on the other ticks.
/// </para>
/// <para>
/// Correct time scaling: <c>Character.MovePosition</c> adds <c>speed + addedSpeed</c> pixels per call (not
/// elapsed-time based), while <c>PathFindController.update</c> and NPC timers use
/// <c>ElapsedGameTime.Milliseconds/TotalSeconds</c>. The throttle branch therefore passes a reused
/// <c>GameTime</c> with <c>ElapsedGameTime * period</c>, and temporarily sets <c>Character.speed</c>
/// (<c>get_speed</c>/<c>set_speed</c>) to <c>min(old * period, 12)</c> around the call, restoring the old
/// value immediately afterwards. A throttled walker thus moves ≈ period × its normal per-update step every
/// period-th tick (same pixels/game-second; <c>nextPosition</c> look-ahead scales with the step too), while
/// timers keep game-time pacing. Max scaled step 12 px is still small against 64 px tiles / 32 px character
/// height so waypoint containment in <c>PathFindController.moveCharacter</c> still triggers. <c>addedSpeed</c>
/// and velocity-driven (<c>xVelocity/yVelocity</c>) motion are not scaled: those are rare on remote NPCs and
/// only advance 1/period as often.
/// </para>
/// <para>
/// Knobs (read once): <c>STARDEWMAPI_NPC_LOD=0</c> (also <c>off</c>/<c>false</c>/<c>1</c>) disables the pass at
/// runtime (original 60 Hz path); <c>STARDEWMAPI_NPC_LOD=N</c> (2..8) sets the cadence (default 3);
/// <c>STARDEWMAPI_NPC_LOD_MOVING=0</c> (also <c>off</c>/<c>false</c>) restores the v1 policy (walking
/// controller/square/scheduleDelay/moving NPCs and monsters stay full-rate, only idle NPCs are throttled);
/// <c>STARDEWMAPI_NPC_LOD_DIAG=1</c> prints one
/// <c>npc-lod: ticks=.. mode=.. moving=.. full=.. lod=.. lodMove=.. skipped=..</c> line every 300 game ticks to
/// stdout (launcher log). All can be set in <c>/switch/StardewMAPI-nx/managed.env</c> on the SD card or in
/// <c>aot_config.ini</c> <c>[mono] env</c>.
/// </para>
/// </summary>
internal sealed class NpcUpdateLodPass : IGamePatchPass
{
    internal const string HelperNamespace = "StardewMAPI.Nx.Diagnostics";
    internal const string HelperTypeName = "StardewMAPI.Nx.Diagnostics.NpcUpdateLod";
    internal const string UpdateMethodName = "Update";
    internal const string Game1TypeName = "StardewValley.Game1";
    internal const string GameLocationTypeName = "StardewValley.GameLocation";
    internal const string CharacterTypeName = "StardewValley.Character";
    internal const string NpcTypeName = "StardewValley.NPC";
    internal const string MonsterTypeName = "StardewValley.Monsters.Monster";
    internal const string HorseTypeName = "StardewValley.Characters.Horse";
    internal const string GameTimeTypeName = "Microsoft.Xna.Framework.GameTime";
    internal const string EnvVarName = "STARDEWMAPI_NPC_LOD";
    internal const string MovingEnvVarName = "STARDEWMAPI_NPC_LOD_MOVING";
    internal const string DiagEnvVarName = "STARDEWMAPI_NPC_LOD_DIAG";
    internal const string DiagLogPrefix = "npc-lod: ";
    internal const int DefaultPeriod = 3;
    internal const int MaxPeriod = 8;
    internal const int MaxScaledSpeed = 12;

    public GamePatchDefinition Definition { get; } = new(
        GamePatchCatalog.NpcUpdateLodId,
        "Time-slice non-current-location NPC updates (NPC update LOD, moving + monsters)",
        "Redirects the Character.update(GameTime, GameLocation) call inside GameLocation.updateCharacters(GameTime) to the generated static helper StardewMAPI.Nx.Diagnostics.NpcUpdateLod.Update(Character, GameTime, GameLocation). Always full 60 Hz: current location (or null), locations with farmers, event/festival (Game1.eventUp, Game1.isFestival(), location.currentEvent), temporary locations, Horse, forceUpdateTimer > 0, NPC.temporaryController != null and NPC.DirectionsToNewLocation != null. With the default moving LOD (STARDEWMAPI_NPC_LOD_MOVING=1) every other non-current-location character is updated every Nth game tick (Game1.ticks + identity hash, default N=3 ~ 20 Hz) and skipped on the other ticks: idle NPCs, controller != null walkers, IsWalkingInSquare, currentScheduleDelay > 0, isMoving() and Monster NPCs. The throttled call gets a reused GameTime with ElapsedGameTime multiplied by N and a temporarily scaled Character.speed (get_speed/set_speed, min(old * N, 12), restored after the call) so Character.MovePosition's per-call speed+addedSpeed step keeps the same pixels/game-second while PathFindController/timers use the scaled elapsed time. Reads STARDEWMAPI_NPC_LOD once: STARDEWMAPI_NPC_LOD=0 (also off/false/1) disables (kill switch, original 60 Hz path), STARDEWMAPI_NPC_LOD=2..8 sets the cadence (default 3); STARDEWMAPI_NPC_LOD_MOVING=0 (also off/false) restores the v1 policy (walking/moving/monster NPCs full-rate, idle only); STARDEWMAPI_NPC_LOD_DIAG=1 prints 'npc-lod: ticks=.. mode=.. moving=.. full=.. lod=.. lodMove=.. skipped=..' every 300 game ticks to stdout (launcher log). No new assembly reference; helper is AOT-compiled with the game assembly. Knobs can be set in /switch/StardewMAPI-nx/managed.env on the SD card or in aot_config.ini [mono] env (aot_config.ini applied later wins).",
        "StardewValley.GameLocation::updateCharacters(Microsoft.Xna.Framework.GameTime); adds StardewMAPI.Nx.Diagnostics.NpcUpdateLod (public static Update(Character, GameTime, GameLocation)); uses Game1.ticks, Game1.eventUp, Game1.currentLocation, Game1.shouldTimePass(bool), Game1.isFestival(), GameLocation.currentEvent/farmers/IsTemporary, Character.controller/forceUpdateTimer/isMoving/speed(get_speed,set_speed), NPC.temporaryController/currentScheduleDelay/IsWalkingInSquare/DirectionsToNewLocation, Monster/Horse types",
        GamePatchRisk.Medium,
        "Generic mod-agnostic LOD v2: full-rate updates for current location, farmers, events/festivals, temporary locations, Horse, forceUpdateTimer, temporaryController and pending cross-location warps (DirectionsToNewLocation). All other non-current-location NPCs/monsters, including walking controller paths and SVE monster NPCs, update at 1/N game ticks with elapsed time scaled by N and Character.speed temporarily multiplied by N (clamped 12) and restored right after the call, so MovePosition steps, waypoint arrival and timers stay game-time consistent. Schedules still fire globally (checkSchedule in addMinute/addHour) and warps happen via handleWarps on the scaled step; a walking NPC reaches its schedule destination in the same game time at 1/N update CPU. Risks: a mod NPC/monster override that moves by xVelocity/yVelocity, reads GameTime reference identity or depends on per-frame update side effects in a non-current location now sees 1/N updates and scaled speed/GameTime; addedSpeed is not scaled (bonus speed only); if Character.update throws, the finally block restores the original Character.speed before the exception propagates to SMAPI. Harmless while paused (shouldTimePass false -> full path). Runtime switches STARDEWMAPI_NPC_LOD=0 (full original) and STARDEWMAPI_NPC_LOD_MOVING=0 (v1 idle-only policy) restore behaviour without repatching. No save data changes.",
        null);

    public GamePatchResult Execute(GamePatchExecution execution)
    {
        ArgumentNullException.ThrowIfNull(execution);
        ModuleDefinition module = execution.Module;
        if (module.GetType(HelperTypeName) is not null)
        {
            return execution.Skipped($"Already patched: '{HelperTypeName}' is already present in this assembly.");
        }

        TypeDefinition? game1 = module.GetType(Game1TypeName);
        TypeDefinition? locationType = module.GetType(GameLocationTypeName);
        TypeDefinition? character = module.GetType(CharacterTypeName);
        TypeDefinition? npc = module.GetType(NpcTypeName);
        if (game1 is null || locationType is null || character is null || npc is null)
        {
            return execution.Skipped($"Target types '{Game1TypeName}'/'{GameLocationTypeName}'/'{CharacterTypeName}'/'{NpcTypeName}' were not found in this assembly.");
        }

        TypeReference? gameTimeType = LodReferences.FindType(module, GameTimeTypeName);
        if (gameTimeType is null)
        {
            return execution.Unsupported($"Type reference '{GameTimeTypeName}' was not found; refusing to patch.");
        }

        MethodDefinition? updateCharacters = locationType.Methods.FirstOrDefault(method =>
            method.Name == "updateCharacters"
            && !method.IsStatic
            && method.HasBody
            && method.Parameters.Count == 1
            && method.Parameters[0].ParameterType.FullName == GameTimeTypeName
            && method.ReturnType.MetadataType == MetadataType.Void);
        if (updateCharacters is null)
        {
            return execution.Skipped($"Target method '{GameLocationTypeName}::updateCharacters({GameTimeTypeName})' was not found; refusing to patch.");
        }

        // Collect the Character.update(GameTime, GameLocation) calls inside updateCharacters. The real 1.6.15
        // body has exactly one (inside the character loop, after nPC.currentLocation = this).
        var callSites = new List<(Instruction Call, MethodReference Callee)>();
        foreach (Instruction instruction in updateCharacters.Body.Instructions)
        {
            if (instruction.OpCode.Code is not (Code.Call or Code.Callvirt) || instruction.Operand is not MethodReference callee)
            {
                continue;
            }

            if (callee.DeclaringType.FullName == CharacterTypeName
                && callee.Name == "update"
                && callee.Parameters.Count == 2
                && callee.Parameters[0].ParameterType.FullName == GameTimeTypeName
                && callee.Parameters[1].ParameterType.FullName == GameLocationTypeName
                && callee.ReturnType.MetadataType == MetadataType.Void)
            {
                callSites.Add((instruction, callee));
            }
        }

        if (callSites.Count == 0)
        {
            return execution.Unsupported(
                $"No call to {CharacterTypeName}::update(GameTime, GameLocation) was found in {GameLocationTypeName}::updateCharacters; refusing to patch.");
        }

        if (callSites.Any(site => site.Callee.DeclaringType.FullName == HelperTypeName))
        {
            return execution.Skipped("Already patched: updateCharacters already calls the NPC update LOD wrapper.");
        }

        // Resolve every member the generated helper uses before adding / editing anything.
        var refs = new LodReferences(module, game1, locationType, character, npc, gameTimeType);

        // Build the helper type and methods.
        var helper = new TypeDefinition(
            HelperNamespace,
            "NpcUpdateLod",
            TypeAttributes.Public | TypeAttributes.Abstract | TypeAttributes.Sealed | TypeAttributes.BeforeFieldInit,
            module.TypeSystem.Object);
        module.Types.Add(helper);

        FieldDefinition configured = AddStaticField(helper, "_configured", module.TypeSystem.Int32);
        FieldDefinition modeField = AddStaticField(helper, "_mode", module.TypeSystem.Int32);
        FieldDefinition movingField = AddStaticField(helper, "_moving", module.TypeSystem.Int32);
        FieldDefinition diagField = AddStaticField(helper, "_diag", module.TypeSystem.Int32);
        FieldDefinition lastLogField = AddStaticField(helper, "_lastLogTick", module.TypeSystem.Int32);
        FieldDefinition fullField = AddStaticField(helper, "_full", module.TypeSystem.Int32);
        FieldDefinition lodField = AddStaticField(helper, "_lod", module.TypeSystem.Int32);
        FieldDefinition lodMoveField = AddStaticField(helper, "_lodMove", module.TypeSystem.Int32);
        FieldDefinition skipField = AddStaticField(helper, "_skip", module.TypeSystem.Int32);
        FieldDefinition scaledField = AddStaticField(helper, "_scaled", gameTimeType);

        var methods = new HelperState
        {
            Module = module,
            Helper = helper,
            Refs = refs,
            Configured = configured,
            Mode = modeField,
            Moving = movingField,
            Diag = diagField,
            LastLogTick = lastLogField,
            Full = fullField,
            Lod = lodField,
            LodMove = lodMoveField,
            Skip = skipField,
            Scaled = scaledField,
        };

        MethodDefinition isMovingDisabled = BuildIsMovingDisabled(methods);
        MethodDefinition configure = BuildConfigure(methods, isMovingDisabled);
        MethodDefinition getMode = BuildGetMode(methods, configure);
        MethodDefinition isAlwaysFull = BuildIsAlwaysFull(methods);
        MethodDefinition isClassicFull = BuildIsClassicFull(methods);
        MethodDefinition getScaled = BuildGetScaled(methods);
        MethodDefinition maybeLog = BuildMaybeLog(methods);
        MethodDefinition update = BuildUpdate(methods, getMode, isAlwaysFull, isClassicFull, getScaled, maybeLog);

        foreach (MethodDefinition helperMethod in new[] { isMovingDisabled, configure, getMode, isAlwaysFull, isClassicFull, getScaled, maybeLog, update })
        {
            helper.Methods.Add(helperMethod);
            IReadOnlyList<string> errors = IlVerifier.Verify(helperMethod);
            if (errors.Count > 0)
            {
                throw new InvalidOperationException($"Generated helper IL verification failed for '{helperMethod.Name}': {string.Join("; ", errors)}");
            }
        }

        // Redirect the callvirt(s) to Character.update(..., ...) to the static wrapper. The stack layout
        // [npc, time, location] is identical for an instance callvirt and a static method with the instance
        // as first parameter; the wrapper keeps the original virtual dispatch through the same callee ref.
        foreach ((Instruction call, _) in callSites)
        {
            Instruction site = call;
            execution.CommitEdit(updateCharacters, $"redirect {CharacterTypeName}::update(GameTime, GameLocation) to {HelperTypeName}::{UpdateMethodName} (non-current-location NPC LOD, moving + monsters)", editor =>
            {
                site.OpCode = OpCodes.Call;
                site.Operand = update;
            });
        }

        execution.AddDetail(
            $"Added '{HelperTypeName}::{UpdateMethodName}({CharacterTypeName}, {GameTimeTypeName}, {GameLocationTypeName})' with Configure/GetMode/IsAlwaysFull/IsClassicFull/GetScaled/MaybeLog helpers and static state (_configured, _mode, _moving, _diag, _lastLogTick, _full, _lod, _lodMove, _skip, _scaled). " +
            $"Always-full 60 Hz updates: current location (or null), locations with farmers, event/festival (Game1.eventUp, Game1.isFestival(), location.currentEvent), temporary locations, Horse, forceUpdateTimer > 0, NPC.temporaryController != null, DirectionsToNewLocation != null. " +
            $"With {MovingEnvVarName}=1 (default), all other non-current-location characters (idle, controller != null walkers, IsWalkingInSquare, currentScheduleDelay > 0, isMoving(), Monster) run every Nth Game1.ticks with elapsed time * N and Character.speed temporarily set to min(old * N, {MaxScaledSpeed}) and restored after the call. " +
            $"{MovingEnvVarName}=0 restores the v1 policy (Monster, controller != null, isMoving(), currentScheduleDelay > 0, IsWalkingInSquare stay full-rate). N = {EnvVarName}, default {DefaultPeriod}, range 2..{MaxPeriod}; 0/off/false/1 disables. {DiagEnvVarName}=1 logs '{DiagLogPrefix}ticks=.. mode=.. moving=.. full=.. lod=.. lodMove=.. skipped=..' every 300 game ticks.");
        return execution.Applied(
            $"Redirected {callSites.Count} Character.update call in {GameLocationTypeName}::updateCharacters to {HelperTypeName}::{UpdateMethodName}: non-current-location NPCs (idle, walking, moving, monsters) update every Nth game tick (default N={DefaultPeriod}) with scaled elapsed time and temporarily scaled Character.speed (max {MaxScaledSpeed}); current-location/farmers/event/temporary/Horse/force-updated/temporaryController/pending-warp NPCs stay at 60 Hz. Kill switches {EnvVarName}=0 and {MovingEnvVarName}=0.");
    }

    // -----------------------------------------------------------------------------------------------
    // Helper state and IL builders.
    // -----------------------------------------------------------------------------------------------

    private sealed class HelperState
    {
        public required ModuleDefinition Module { get; init; }
        public required TypeDefinition Helper { get; init; }
        public required LodReferences Refs { get; init; }
        public required FieldDefinition Configured { get; init; }
        public required FieldDefinition Mode { get; init; }
        public required FieldDefinition Moving { get; init; }
        public required FieldDefinition Diag { get; init; }
        public required FieldDefinition LastLogTick { get; init; }
        public required FieldDefinition Full { get; init; }
        public required FieldDefinition Lod { get; init; }
        public required FieldDefinition LodMove { get; init; }
        public required FieldDefinition Skip { get; init; }
        public required FieldDefinition Scaled { get; init; }
    }

    private static FieldDefinition AddStaticField(TypeDefinition type, string name, TypeReference fieldType)
    {
        var field = new FieldDefinition(name, FieldAttributes.Private | FieldAttributes.Static, fieldType);
        type.Fields.Add(field);
        return field;
    }

    private static MethodDefinition NewMethod(TypeDefinition helper, string name, MethodAttributes visibility, TypeReference returnType, params (string Name, TypeReference Type)[] parameters)
    {
        var method = new MethodDefinition(name, visibility | MethodAttributes.Static | MethodAttributes.HideBySig, returnType);
        foreach ((string parameterName, TypeReference parameterType) in parameters)
        {
            method.Parameters.Add(new ParameterDefinition(parameterName, ParameterAttributes.None, parameterType));
        }

        method.Body = new MethodBody(method) { InitLocals = true, MaxStackSize = 16 };
        return method;
    }

    /// <summary>bool IsMovingDisabled(string text): true when text is "0", "off" or "false" (null -> false).</summary>
    private static MethodDefinition BuildIsMovingDisabled(HelperState s)
    {
        TypeSystem ts = s.Module.TypeSystem;
        MethodDefinition method = NewMethod(s.Helper, "IsMovingDisabled", MethodAttributes.Private, ts.Boolean, ("text", ts.String));
        ILProcessor il = method.Body.GetILProcessor();
        string[] disabledValues = ["0", "off", "false"];
        il.Append(Instruction.Create(OpCodes.Ldarg_0));
        for (int i = 0; i < disabledValues.Length; i++)
        {
            il.Emit(OpCodes.Ldstr, disabledValues[i]);
            il.Emit(OpCodes.Call, s.Refs.StringOpEquality);
            if (i == disabledValues.Length - 1)
            {
                Instruction retZero = Instruction.Create(OpCodes.Ldc_I4_0);
                il.Emit(OpCodes.Brfalse, retZero);
                il.Emit(OpCodes.Ldc_I4_1);
                il.Emit(OpCodes.Ret);
                il.Append(retZero);
                il.Emit(OpCodes.Ret);
            }
            else
            {
                Instruction next = Instruction.Create(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Brfalse, next);
                il.Emit(OpCodes.Ldc_I4_1);
                il.Emit(OpCodes.Ret);
                il.Append(next);
            }
        }

        return method;
    }

    private static MethodDefinition BuildConfigure(HelperState s, MethodDefinition isMovingDisabled)
    {
        ModuleDefinition module = s.Module;
        TypeSystem ts = module.TypeSystem;
        MethodDefinition method = NewMethod(s.Helper, "Configure", MethodAttributes.Private, ts.Void);
        VariableDefinition text = AddLocal(method, ts.String);
        VariableDefinition diagText = AddLocal(method, ts.String);
        VariableDefinition parsed = AddLocal(method, ts.Int32);
        ILProcessor il = method.Body.GetILProcessor();

        // _mode = DefaultPeriod; _moving = 1 (moving + monster throttling enabled, v2 default);
        il.Emit(OpCodes.Ldc_I4, DefaultPeriod);
        il.Emit(OpCodes.Stsfld, s.Mode);
        il.Emit(OpCodes.Ldc_I4_1);
        il.Emit(OpCodes.Stsfld, s.Moving);

        // string text = Environment.GetEnvironmentVariable("STARDEWMAPI_NPC_LOD");
        il.Emit(OpCodes.Ldstr, EnvVarName);
        il.Emit(OpCodes.Call, s.Refs.EnvironmentGetVariable);
        il.Emit(OpCodes.Stloc, text);
        Instruction movingCheck = Instruction.Create(OpCodes.Ldstr, MovingEnvVarName);
        il.Emit(OpCodes.Ldloc, text);
        il.Emit(OpCodes.Brfalse, movingCheck);

        // if (!int.TryParse(text, out parsed)) _mode = 0; else ...
        il.Emit(OpCodes.Ldloc, text);
        il.Emit(OpCodes.Ldloca, parsed);
        il.Emit(OpCodes.Call, s.Refs.Int32TryParse);
        Instruction disable = Instruction.Create(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Brfalse, disable);
        il.Emit(OpCodes.Ldloc, parsed);
        il.Emit(OpCodes.Ldc_I4_1);
        il.Emit(OpCodes.Ble, disable);
        il.Emit(OpCodes.Ldloc, parsed);
        il.Emit(OpCodes.Ldc_I4, MaxPeriod);
        Instruction storeMode = Instruction.Create(OpCodes.Ldloc, parsed);
        il.Emit(OpCodes.Ble, storeMode);
        il.Emit(OpCodes.Ldc_I4, MaxPeriod);
        il.Emit(OpCodes.Stloc, parsed);
        il.Append(storeMode);
        il.Emit(OpCodes.Stsfld, s.Mode);
        il.Emit(OpCodes.Br, movingCheck);

        il.Append(disable);
        il.Emit(OpCodes.Stsfld, s.Mode);

        // string movingText = Environment.GetEnvironmentVariable("STARDEWMAPI_NPC_LOD_MOVING");
        // if (movingText != null && IsMovingDisabled(movingText)) _moving = 0;
        il.Append(movingCheck);
        il.Emit(OpCodes.Call, s.Refs.EnvironmentGetVariable);
        il.Emit(OpCodes.Stloc, diagText);
        Instruction diagCheck = Instruction.Create(OpCodes.Ldstr, DiagEnvVarName);
        il.Emit(OpCodes.Ldloc, diagText);
        il.Emit(OpCodes.Brfalse, diagCheck);
        il.Emit(OpCodes.Ldloc, diagText);
        il.Emit(OpCodes.Call, isMovingDisabled);
        il.Emit(OpCodes.Brfalse, diagCheck);
        il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Stsfld, s.Moving);

        il.Append(diagCheck);
        il.Emit(OpCodes.Call, s.Refs.EnvironmentGetVariable);
        il.Emit(OpCodes.Stloc, diagText);
        Instruction done = Instruction.Create(OpCodes.Ldc_I4_1);
        il.Emit(OpCodes.Ldloc, diagText);
        il.Emit(OpCodes.Brfalse, done);
        il.Emit(OpCodes.Ldloc, diagText);
        il.Emit(OpCodes.Ldstr, "0");
        il.Emit(OpCodes.Call, s.Refs.StringOpInequality);
        il.Emit(OpCodes.Brfalse, done);
        il.Emit(OpCodes.Ldc_I4_1);
        il.Emit(OpCodes.Stsfld, s.Diag);
        il.Append(done);
        il.Emit(OpCodes.Stsfld, s.Configured);
        il.Emit(OpCodes.Ret);
        return method;
    }

    private static MethodDefinition BuildGetMode(HelperState s, MethodDefinition configure)
    {
        MethodDefinition method = NewMethod(s.Helper, "GetMode", MethodAttributes.Private, s.Module.TypeSystem.Int32);
        ILProcessor il = method.Body.GetILProcessor();
        il.Emit(OpCodes.Ldsfld, s.Configured);
        Instruction ready = Instruction.Create(OpCodes.Ldsfld, s.Mode);
        il.Emit(OpCodes.Brtrue, ready);
        il.Emit(OpCodes.Call, configure);
        il.Append(ready);
        il.Emit(OpCodes.Ret);
        return method;
    }

    private static MethodDefinition BuildIsAlwaysFull(HelperState s)
    {
        ModuleDefinition module = s.Module;
        TypeSystem ts = module.TypeSystem;
        LodReferences r = s.Refs;
        MethodDefinition method = NewMethod(s.Helper, "IsAlwaysFull", MethodAttributes.Private, ts.Boolean, ("npc", r.CharacterType), ("location", r.LocationType));
        VariableDefinition current = AddLocal(method, r.LocationType);
        VariableDefinition npc = AddLocal(method, r.NpcType);
        ILProcessor il = method.Body.GetILProcessor();
        Instruction retTrue = Instruction.Create(OpCodes.Ldc_I4_1);
        Instruction retFalse = Instruction.Create(OpCodes.Ldc_I4_0);
        Instruction ret = Instruction.Create(OpCodes.Ret);

        // GameLocation current = Game1.currentLocation; if (current == null || location == current) return true;
        il.Emit(OpCodes.Call, r.Game1GetCurrentLocation);
        il.Emit(OpCodes.Stloc, current);
        il.Emit(OpCodes.Ldloc, current);
        il.Emit(OpCodes.Brfalse, retTrue);
        il.Emit(OpCodes.Ldloc, current);
        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Beq, retTrue);

        // if (Game1.eventUp || Game1.isFestival()) return true;
        il.Emit(OpCodes.Ldsfld, r.Game1EventUp);
        il.Emit(OpCodes.Brtrue, retTrue);
        il.Emit(OpCodes.Call, r.Game1IsFestival);
        il.Emit(OpCodes.Brtrue, retTrue);

        // if (location.currentEvent != null || location.IsTemporary) return true;
        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Ldfld, r.LocationCurrentEvent);
        il.Emit(OpCodes.Brtrue, retTrue);
        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Callvirt, r.LocationGetIsTemporary);
        il.Emit(OpCodes.Brtrue, retTrue);

        // if (location.farmers.Count > 0) return true;
        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Ldfld, r.LocationFarmers);
        il.Emit(OpCodes.Callvirt, r.FarmersGetCount);
        il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Bgt, retTrue);

        // if (npc is Horse) return true; (horses stay full-rate even with moving LOD)
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Isinst, r.HorseType);
        il.Emit(OpCodes.Brtrue, retTrue);

        // if (npc.forceUpdateTimer > 0) return true;
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldfld, r.CharacterForceUpdateTimer);
        il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Bgt, retTrue);

        // NPC n = npc as NPC; if (n != null) { ...NPC-only checks... }
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Isinst, r.NpcType);
        il.Emit(OpCodes.Stloc, npc);
        il.Emit(OpCodes.Ldloc, npc);
        il.Emit(OpCodes.Brfalse, retFalse);

        // if (n.temporaryController != null) return true;
        il.Emit(OpCodes.Ldloc, npc);
        il.Emit(OpCodes.Ldfld, r.NpcTemporaryController);
        il.Emit(OpCodes.Brtrue, retTrue);

        // if (n.DirectionsToNewLocation != null) return true; (pending cross-location warp)
        il.Emit(OpCodes.Ldloc, npc);
        il.Emit(OpCodes.Callvirt, r.NpcGetDirectionsToNewLocation);
        il.Emit(OpCodes.Brtrue, retTrue);

        // return false;
        il.Append(retFalse);
        il.Emit(OpCodes.Br, ret);
        il.Append(retTrue);
        il.Append(ret);
        return method;
    }

    /// <summary>
    /// The v1 "legacy full" predicate: Monster, controller != null, isMoving(), currentScheduleDelay > 0,
    /// IsWalkingInSquare. Used both for STARDEWMAPI_NPC_LOD_MOVING=0 (v1 policy) and as the "moving kind"
    /// diagnostic counter classification (_lodMove).
    /// </summary>
    private static MethodDefinition BuildIsClassicFull(HelperState s)
    {
        TypeSystem ts = s.Module.TypeSystem;
        LodReferences r = s.Refs;
        MethodDefinition method = NewMethod(s.Helper, "IsClassicFull", MethodAttributes.Private, ts.Boolean, ("npc", r.CharacterType));
        VariableDefinition npc = AddLocal(method, r.NpcType);
        ILProcessor il = method.Body.GetILProcessor();
        Instruction retTrue = Instruction.Create(OpCodes.Ldc_I4_1);
        Instruction retFalse = Instruction.Create(OpCodes.Ldc_I4_0);
        Instruction ret = Instruction.Create(OpCodes.Ret);

        // if (npc is Monster) return true;
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Isinst, r.MonsterType);
        il.Emit(OpCodes.Brtrue, retTrue);

        // if (npc.controller != null) return true;
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldfld, r.CharacterController);
        il.Emit(OpCodes.Brtrue, retTrue);

        // if (npc.isMoving()) return true;
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Callvirt, r.CharacterIsMoving);
        il.Emit(OpCodes.Brtrue, retTrue);

        // NPC n = npc as NPC; if (n != null) { currentScheduleDelay > 0 || IsWalkingInSquare }
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Isinst, r.NpcType);
        il.Emit(OpCodes.Stloc, npc);
        il.Emit(OpCodes.Ldloc, npc);
        il.Emit(OpCodes.Brfalse, retFalse);

        // if (n.currentScheduleDelay > 0f) return true;
        il.Emit(OpCodes.Ldloc, npc);
        il.Emit(OpCodes.Ldfld, r.NpcCurrentScheduleDelay);
        il.Emit(OpCodes.Ldc_R4, 0f);
        il.Emit(OpCodes.Bgt, retTrue);

        // if (n.IsWalkingInSquare) return true;
        il.Emit(OpCodes.Ldloc, npc);
        il.Emit(OpCodes.Callvirt, r.NpcGetIsWalkingInSquare);
        il.Emit(OpCodes.Brtrue, retTrue);

        // return false;
        il.Append(retFalse);
        il.Emit(OpCodes.Br, ret);
        il.Append(retTrue);
        il.Append(ret);
        return method;
    }

    private static MethodDefinition BuildGetScaled(HelperState s)
    {
        TypeSystem ts = s.Module.TypeSystem;
        LodReferences r = s.Refs;
        MethodDefinition method = NewMethod(s.Helper, "GetScaled", MethodAttributes.Private, r.GameTimeType, ("time", r.GameTimeType), ("period", ts.Int32));
        VariableDefinition scaled = AddLocal(method, r.GameTimeType);
        VariableDefinition elapsed = AddLocal(method, r.TimeSpanType);
        ILProcessor il = method.Body.GetILProcessor();

        // GameTime scaled = _scaled; if (scaled == null) { scaled = new GameTime(); _scaled = scaled; }
        il.Emit(OpCodes.Ldsfld, s.Scaled);
        il.Emit(OpCodes.Stloc, scaled);
        Instruction haveScaled = Instruction.Create(OpCodes.Ldloc, scaled);
        il.Emit(OpCodes.Ldloc, scaled);
        il.Emit(OpCodes.Brtrue, haveScaled);
        il.Emit(OpCodes.Newobj, r.GameTimeCtor);
        il.Emit(OpCodes.Stloc, scaled);
        il.Emit(OpCodes.Ldloc, scaled);
        il.Emit(OpCodes.Stsfld, s.Scaled);

        // scaled.ElapsedGameTime = TimeSpan.FromTicks(time.ElapsedGameTime.Ticks * (long)period);
        il.Append(haveScaled);
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Callvirt, r.GameTimeGetElapsed);
        il.Emit(OpCodes.Stloc, elapsed);
        il.Emit(OpCodes.Ldloca, elapsed);
        il.Emit(OpCodes.Call, r.TimeSpanGetTicks);
        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Conv_I8);
        il.Emit(OpCodes.Mul);
        il.Emit(OpCodes.Call, r.TimeSpanFromTicks);
        il.Emit(OpCodes.Callvirt, r.GameTimeSetElapsed);

        // scaled.TotalGameTime = time.TotalGameTime;
        il.Emit(OpCodes.Ldloc, scaled);
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Callvirt, r.GameTimeGetTotal);
        il.Emit(OpCodes.Callvirt, r.GameTimeSetTotal);

        // scaled.IsRunningSlowly = time.IsRunningSlowly;
        il.Emit(OpCodes.Ldloc, scaled);
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Callvirt, r.GameTimeGetIsRunningSlowly);
        il.Emit(OpCodes.Callvirt, r.GameTimeSetIsRunningSlowly);

        il.Emit(OpCodes.Ldloc, scaled);
        il.Emit(OpCodes.Ret);
        return method;
    }

    private static MethodDefinition BuildMaybeLog(HelperState s)
    {
        TypeSystem ts = s.Module.TypeSystem;
        LodReferences r = s.Refs;
        MethodDefinition method = NewMethod(s.Helper, "MaybeLog", MethodAttributes.Private, ts.Void);
        VariableDefinition now = AddLocal(method, ts.Int32);
        VariableDefinition last = AddLocal(method, ts.Int32);
        VariableDefinition delta = AddLocal(method, ts.Int32);
        VariableDefinition temp = AddLocal(method, ts.Int32);
        VariableDefinition text = AddLocal(method, ts.String);
        ILProcessor il = method.Body.GetILProcessor();
        Instruction ret = Instruction.Create(OpCodes.Ret);

        // int now = Game1.ticks; int last = _lastLogTick; if (last == 0) { _lastLogTick = now; return; }
        il.Emit(OpCodes.Ldsfld, r.Game1Ticks);
        il.Emit(OpCodes.Stloc, now);
        il.Emit(OpCodes.Ldsfld, s.LastLogTick);
        il.Emit(OpCodes.Stloc, last);
        Instruction check = Instruction.Create(OpCodes.Ldloc, now);
        il.Emit(OpCodes.Ldloc, last);
        il.Emit(OpCodes.Brtrue, check);
        il.Emit(OpCodes.Ldloc, now);
        il.Emit(OpCodes.Stsfld, s.LastLogTick);
        il.Emit(OpCodes.Ret);

        // int delta = now - last; if (delta < 300) return;
        il.Append(check);
        il.Emit(OpCodes.Ldloc, last);
        il.Emit(OpCodes.Sub);
        il.Emit(OpCodes.Stloc, delta);
        il.Emit(OpCodes.Ldloc, delta);
        il.Emit(OpCodes.Ldc_I4, 300);
        il.Emit(OpCodes.Blt, ret);

        // string text = "npc-lod: ticks=" + delta + " mode=" + _mode + " moving=" + _moving
        //     + " full=" + _full + " lod=" + _lod + " lodMove=" + _lodMove + " skipped=" + _skip;
        // Int32.ToString() is an instance method on a value type, so its 'this' must be a managed
        // pointer (ldloca), not the int32 value itself (a direct ldloc/ldsfld is invalid IL that
        // Mono AOT rejects with "Invalid IL code ... call Int32::ToString").
        il.Emit(OpCodes.Ldstr, DiagLogPrefix + "ticks=");
        il.Emit(OpCodes.Ldloca, delta);
        il.Emit(OpCodes.Call, r.Int32ToString);
        il.Emit(OpCodes.Call, r.StringConcat);
        var counters = new (string Label, FieldDefinition Field)[]
        {
            (" mode=", s.Mode),
            (" moving=", s.Moving),
            (" full=", s.Full),
            (" lod=", s.Lod),
            (" lodMove=", s.LodMove),
            (" skipped=", s.Skip),
        };
        foreach ((string label, FieldDefinition field) in counters)
        {
            il.Emit(OpCodes.Ldstr, label);
            il.Emit(OpCodes.Call, r.StringConcat);
            il.Emit(OpCodes.Ldsfld, field);
            il.Emit(OpCodes.Stloc, temp);
            il.Emit(OpCodes.Ldloca, temp);
            il.Emit(OpCodes.Call, r.Int32ToString);
            il.Emit(OpCodes.Call, r.StringConcat);
        }

        il.Emit(OpCodes.Stloc, text);
        // try { Console.WriteLine(text); } catch (Exception) { } so a log I/O failure never
        // turns diagnostics into a game crash.
        Instruction logTryStart = Instruction.Create(OpCodes.Ldloc, text);
        il.Append(logTryStart);
        il.Emit(OpCodes.Call, r.ConsoleWriteLine);
        Instruction afterLog = Instruction.Create(OpCodes.Nop);
        il.Emit(OpCodes.Leave, afterLog);
        Instruction logHandlerStart = Instruction.Create(OpCodes.Pop);
        il.Append(logHandlerStart);
        il.Emit(OpCodes.Leave, afterLog);
        il.Append(afterLog);
        method.Body.ExceptionHandlers.Add(new ExceptionHandler(ExceptionHandlerType.Catch)
        {
            CatchType = new TypeReference("System", "Exception", s.Module, s.Module.TypeSystem.CoreLibrary),
            TryStart = logTryStart,
            TryEnd = logHandlerStart,
            HandlerStart = logHandlerStart,
            HandlerEnd = afterLog,
        });

        // _lastLogTick = now; _full = _lod = _lodMove = _skip = 0; (_mode/_moving are configuration)
        il.Emit(OpCodes.Ldloc, now);
        il.Emit(OpCodes.Stsfld, s.LastLogTick);
        foreach (FieldDefinition counterField in new[] { s.Full, s.Lod, s.LodMove, s.Skip })
        {
            il.Emit(OpCodes.Ldc_I4_0);
            il.Emit(OpCodes.Stsfld, counterField);
        }

        il.Append(ret);
        return method;
    }

    private static MethodDefinition BuildUpdate(HelperState s, MethodDefinition getMode, MethodDefinition isAlwaysFull, MethodDefinition isClassicFull, MethodDefinition getScaled, MethodDefinition maybeLog)
    {
        TypeSystem ts = s.Module.TypeSystem;
        LodReferences r = s.Refs;
        MethodDefinition method = NewMethod(
            s.Helper,
            UpdateMethodName,
            MethodAttributes.Public,
            ts.Void,
            ("npc", r.CharacterType),
            ("time", r.GameTimeType),
            ("location", r.LocationType));
        VariableDefinition mode = AddLocal(method, ts.Int32);
        VariableDefinition phase = AddLocal(method, ts.Int32);
        VariableDefinition oldSpeed = AddLocal(method, ts.Int32);
        VariableDefinition scaledSpeed = AddLocal(method, ts.Int32);
        ILProcessor il = method.Body.GetILProcessor();

        // if (npc == null) return;
        Instruction notNull = Instruction.Create(OpCodes.Call, getMode);
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Brtrue, notNull);
        il.Emit(OpCodes.Ret);

        // int mode = GetMode(); if (mode <= 1) { npc.update(time, location); return; }
        il.Append(notNull);
        il.Emit(OpCodes.Stloc, mode);
        il.Emit(OpCodes.Ldloc, mode);
        il.Emit(OpCodes.Ldc_I4_1);
        Instruction lod = Instruction.Create(OpCodes.Ldsfld, s.Diag);
        il.Emit(OpCodes.Bgt, lod);

        // Full update inline: npc.update(time, location); return;
        Instruction fullUpdate = Instruction.Create(OpCodes.Ldarg_0);
        il.Append(fullUpdate);
        EmitFullUpdateCall(il, r);
        il.Emit(OpCodes.Ret);

        // if (_diag == 1) MaybeLog();
        il.Append(lod);
        il.Emit(OpCodes.Ldc_I4_1);
        Instruction noDiag = Instruction.Create(OpCodes.Ldarg_2);
        il.Emit(OpCodes.Bne_Un, noDiag);
        il.Emit(OpCodes.Call, maybeLog);

        // if (location == null || !Game1.shouldTimePass(false) || IsAlwaysFull(npc, location)) goto countFull;
        Instruction countFull = Instruction.Create(OpCodes.Ldsfld, s.Full);
        Instruction throttle = Instruction.Create(OpCodes.Ldsfld, r.Game1Ticks);
        il.Append(noDiag);
        il.Emit(OpCodes.Brfalse, countFull);
        il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Call, r.Game1ShouldTimePass);
        il.Emit(OpCodes.Brfalse, countFull);
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldarg_2);
        il.Emit(OpCodes.Call, isAlwaysFull);
        il.Emit(OpCodes.Brtrue, countFull);

        // if (_moving == 0 && IsClassicFull(npc)) goto countFull; (v1 policy via STARDEWMAPI_NPC_LOD_MOVING=0)
        il.Emit(OpCodes.Ldsfld, s.Moving);
        il.Emit(OpCodes.Brtrue, throttle);
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Call, isClassicFull);
        il.Emit(OpCodes.Brtrue, countFull);

        // throttle: phase = (Game1.ticks + (npc.GetHashCode() & 0x7fffffff)) % mode;
        il.Append(throttle);
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Call, r.ObjectGetHashCode);
        il.Emit(OpCodes.Ldc_I4, 0x7fffffff);
        il.Emit(OpCodes.And);
        il.Emit(OpCodes.Add);
        il.Emit(OpCodes.Ldloc, mode);
        il.Emit(OpCodes.Rem);
        il.Emit(OpCodes.Stloc, phase);

        // if (phase != 0) goto skip;
        Instruction skip = Instruction.Create(OpCodes.Ldsfld, s.Skip);
        il.Emit(OpCodes.Ldloc, phase);
        il.Emit(OpCodes.Brtrue, skip);

        // _lod++; if (IsClassicFull(npc)) _lodMove++; (diagnostic classification of moving/monster LOD calls)
        il.Emit(OpCodes.Ldsfld, s.Lod);
        il.Emit(OpCodes.Ldc_I4_1);
        il.Emit(OpCodes.Add);
        il.Emit(OpCodes.Stsfld, s.Lod);
        Instruction afterMoveCount = Instruction.Create(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Call, isClassicFull);
        il.Emit(OpCodes.Brfalse, afterMoveCount);
        il.Emit(OpCodes.Ldsfld, s.LodMove);
        il.Emit(OpCodes.Ldc_I4_1);
        il.Emit(OpCodes.Add);
        il.Emit(OpCodes.Stsfld, s.LodMove);

        // int oldSpeed = npc.get_speed(); int scaledSpeed = oldSpeed * mode; if (scaledSpeed > MaxScaledSpeed) scaledSpeed = MaxScaledSpeed; npc.set_speed(scaledSpeed);
        // (Character.MovePosition adds speed + addedSpeed pixels per call, not per elapsed time: scale the
        // per-call step by the same N as ElapsedGameTime so throttled walkers keep the same pixels/second.)
        il.Append(afterMoveCount);
        il.Emit(OpCodes.Call, r.CharacterGetSpeed);
        il.Emit(OpCodes.Stloc, oldSpeed);
        il.Emit(OpCodes.Ldloc, oldSpeed);
        il.Emit(OpCodes.Ldloc, mode);
        il.Emit(OpCodes.Mul);
        il.Emit(OpCodes.Stloc, scaledSpeed);
        il.Emit(OpCodes.Ldloc, scaledSpeed);
        il.Emit(OpCodes.Ldc_I4, MaxScaledSpeed);
        Instruction speedOk = Instruction.Create(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ble, speedOk);
        il.Emit(OpCodes.Ldc_I4, MaxScaledSpeed);
        il.Emit(OpCodes.Stloc, scaledSpeed);
        il.Append(speedOk);
        il.Emit(OpCodes.Ldloc, scaledSpeed);
        il.Emit(OpCodes.Call, r.CharacterSetSpeed);

        // try { npc.update(GetScaled(time, mode), location); } finally { npc.set_speed(oldSpeed); } return;
        // The finally guarantees the original speed is restored even when Character.update throws
        // (SMAPI catches mod exceptions and continues, so the speed must not stay permanently scaled).
        Instruction updateTryStart = Instruction.Create(OpCodes.Ldarg_0);
        il.Append(updateTryStart);
        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Ldloc, mode);
        il.Emit(OpCodes.Call, getScaled);
        il.Emit(OpCodes.Ldarg_2);
        il.Emit(OpCodes.Callvirt, r.CharacterUpdate);
        Instruction updateReturn = Instruction.Create(OpCodes.Ret);
        il.Emit(OpCodes.Leave, updateReturn);

        Instruction restoreStart = Instruction.Create(OpCodes.Ldarg_0);
        il.Append(restoreStart);
        il.Emit(OpCodes.Ldloc, oldSpeed);
        il.Emit(OpCodes.Call, r.CharacterSetSpeed);
        il.Emit(OpCodes.Endfinally);
        il.Append(updateReturn);

        method.Body.ExceptionHandlers.Add(new ExceptionHandler(ExceptionHandlerType.Finally)
        {
            TryStart = updateTryStart,
            TryEnd = restoreStart,
            HandlerStart = restoreStart,
            HandlerEnd = updateReturn,
        });

        // countFull: _full++; goto fullUpdate;
        il.Append(countFull);
        il.Emit(OpCodes.Ldc_I4_1);
        il.Emit(OpCodes.Add);
        il.Emit(OpCodes.Stsfld, s.Full);
        il.Emit(OpCodes.Br, fullUpdate);

        // skip: _skip++; return;
        il.Append(skip);
        il.Emit(OpCodes.Ldc_I4_1);
        il.Emit(OpCodes.Add);
        il.Emit(OpCodes.Stsfld, s.Skip);
        il.Emit(OpCodes.Ret);
        return method;
    }

    private static void EmitFullUpdateCall(ILProcessor il, LodReferences r)
    {
        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Ldarg_2);
        il.Emit(OpCodes.Callvirt, r.CharacterUpdate);
    }

    private static VariableDefinition AddLocal(MethodDefinition method, TypeReference type)
    {
        var variable = new VariableDefinition(type);
        method.Body.Variables.Add(variable);
        return variable;
    }

    // -----------------------------------------------------------------------------------------------
    // Member resolution.
    // -----------------------------------------------------------------------------------------------

    private sealed class LodReferences
    {
        private readonly Dictionary<string, MethodReference> _existingMethods = new(StringComparer.Ordinal);

        public LodReferences(ModuleDefinition module, TypeDefinition game1, TypeDefinition location, TypeDefinition character, TypeDefinition npc, TypeReference gameTime)
        {
            ArgumentNullException.ThrowIfNull(module);
            Module = module;
            TypeSystem ts = module.TypeSystem;
            GameTimeType = gameTime;
            CharacterType = character;
            LocationType = location;
            NpcType = npc;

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
                            _existingMethods.TryAdd(Key(called), called);
                        }
                    }
                }
            }

            Game1Ticks = RequireField(game1, "ticks", isStatic: true);
            Game1EventUp = RequireField(game1, "eventUp", isStatic: true);
            Game1GetCurrentLocation = RequireMethod(game1, "get_currentLocation", null, []);
            Game1ShouldTimePass = RequireMethod(game1, "shouldTimePass", "System.Boolean", [ts.Boolean]);
            Game1IsFestival = RequireMethod(game1, "isFestival", "System.Boolean", []);

            LocationCurrentEvent = RequireField(location, "currentEvent", isStatic: false);
            LocationFarmers = RequireField(location, "farmers", isStatic: false);
            LocationGetIsTemporary = RequireMethod(location, "get_IsTemporary", "System.Boolean", []);
            FarmersGetCount = new MethodReference("get_Count", ts.Int32, LocationFarmers.FieldType) { HasThis = true };

            CharacterUpdate = RequireMethod(character, "update", "System.Void", [gameTime, location]);
            CharacterController = RequireField(character, "controller", isStatic: false);
            CharacterForceUpdateTimer = RequireField(character, "forceUpdateTimer", isStatic: false);
            CharacterIsMoving = RequireMethod(character, "isMoving", "System.Boolean", []);
            CharacterGetSpeed = RequireMethod(character, "get_speed", "System.Int32", []);
            CharacterSetSpeed = RequireMethod(character, "set_speed", "System.Void", [ts.Int32]);

            NpcTemporaryController = RequireField(npc, "temporaryController", isStatic: false);
            NpcCurrentScheduleDelay = RequireField(npc, "currentScheduleDelay", isStatic: false);
            NpcGetIsWalkingInSquare = RequireMethod(npc, "get_IsWalkingInSquare", "System.Boolean", []);
            NpcGetDirectionsToNewLocation = RequireMethod(npc, "get_DirectionsToNewLocation", null, []);

            MonsterType = FindType(module, MonsterTypeName) ?? throw new InvalidOperationException($"Type '{MonsterTypeName}' was not found in this assembly.");
            HorseType = FindType(module, HorseTypeName) ?? throw new InvalidOperationException($"Type '{HorseTypeName}' was not found in this assembly.");

            ObjectGetHashCode = FindExisting("System.Object::GetHashCode()") ?? new MethodReference("GetHashCode", ts.Int32, ts.Object) { HasThis = true };
            StringConcat = FindExisting("System.String::Concat(System.String,System.String)")
                ?? new MethodReference("Concat", ts.String, ts.String) { HasThis = false, Parameters = { new ParameterDefinition(ts.String), new ParameterDefinition(ts.String) } };
            StringOpInequality = FindExisting("System.String::op_Inequality(System.String,System.String)")
                ?? new MethodReference("op_Inequality", ts.Boolean, ts.String)
                {
                    HasThis = false,
                    Parameters = { new ParameterDefinition(ts.String), new ParameterDefinition(ts.String) },
                };
            StringOpEquality = FindExisting("System.String::op_Equality(System.String,System.String)")
                ?? new MethodReference("op_Equality", ts.Boolean, ts.String)
                {
                    HasThis = false,
                    Parameters = { new ParameterDefinition(ts.String), new ParameterDefinition(ts.String) },
                };
            Int32ToString = FindExisting("System.Int32::ToString()") ?? new MethodReference("ToString", ts.String, ts.Int32) { HasThis = true };
            Int32TryParse = FindExisting("System.Int32::TryParse(System.String,System.Int32&)")
                ?? new MethodReference("TryParse", ts.Boolean, ts.Int32)
                {
                    HasThis = false,
                    Parameters = { new ParameterDefinition(ts.String), new ParameterDefinition(new ByReferenceType(ts.Int32)) },
                };
            ConsoleWriteLine = FindExisting("System.Console::WriteLine(System.String)") ?? CreateConsoleWriteLine(module, ts);

            TypeReference environment = FindType(module, "System.Environment") ?? throw new InvalidOperationException("Type reference 'System.Environment' was not found in this assembly.");
            EnvironmentGetVariable = FindExisting("System.Environment::GetEnvironmentVariable(System.String)")
                ?? new MethodReference("GetEnvironmentVariable", ts.String, environment)
                {
                    HasThis = false,
                    Parameters = { new ParameterDefinition(ts.String) },
                };

            TimeSpanType = FindType(module, "System.TimeSpan") ?? throw new InvalidOperationException("Type reference 'System.TimeSpan' was not found in this assembly.");
            TimeSpanGetTicks = FindExisting("System.TimeSpan::get_Ticks()") ?? new MethodReference("get_Ticks", ts.Int64, TimeSpanType) { HasThis = true };
            TimeSpanFromTicks = FindExisting("System.TimeSpan::FromTicks(System.Int64)")
                ?? new MethodReference("FromTicks", TimeSpanType, TimeSpanType)
                {
                    HasThis = false,
                    Parameters = { new ParameterDefinition(ts.Int64) },
                };

            GameTimeCtor = FindExisting("Microsoft.Xna.Framework.GameTime::.ctor()")
                ?? new MethodReference(".ctor", ts.Void, gameTime) { HasThis = true };
            GameTimeGetElapsed = FindExisting("Microsoft.Xna.Framework.GameTime::get_ElapsedGameTime()")
                ?? new MethodReference("get_ElapsedGameTime", TimeSpanType, gameTime) { HasThis = true };
            GameTimeSetElapsed = FindExisting("Microsoft.Xna.Framework.GameTime::set_ElapsedGameTime(System.TimeSpan)")
                ?? new MethodReference("set_ElapsedGameTime", ts.Void, gameTime) { HasThis = true, Parameters = { new ParameterDefinition(TimeSpanType) } };
            GameTimeGetTotal = FindExisting("Microsoft.Xna.Framework.GameTime::get_TotalGameTime()")
                ?? new MethodReference("get_TotalGameTime", TimeSpanType, gameTime) { HasThis = true };
            GameTimeSetTotal = FindExisting("Microsoft.Xna.Framework.GameTime::set_TotalGameTime(System.TimeSpan)")
                ?? new MethodReference("set_TotalGameTime", ts.Void, gameTime) { HasThis = true, Parameters = { new ParameterDefinition(TimeSpanType) } };
            GameTimeGetIsRunningSlowly = FindExisting("Microsoft.Xna.Framework.GameTime::get_IsRunningSlowly()")
                ?? new MethodReference("get_IsRunningSlowly", ts.Boolean, gameTime) { HasThis = true };
            GameTimeSetIsRunningSlowly = FindExisting("Microsoft.Xna.Framework.GameTime::set_IsRunningSlowly(System.Boolean)")
                ?? new MethodReference("set_IsRunningSlowly", ts.Void, gameTime) { HasThis = true, Parameters = { new ParameterDefinition(ts.Boolean) } };
        }

        public ModuleDefinition Module { get; }
        public TypeReference GameTimeType { get; }
        public TypeReference TimeSpanType { get; }
        public TypeDefinition CharacterType { get; }
        public TypeDefinition LocationType { get; }
        public TypeDefinition NpcType { get; }
        public FieldReference Game1Ticks { get; }
        public FieldReference Game1EventUp { get; }
        public MethodReference Game1GetCurrentLocation { get; }
        public MethodReference Game1ShouldTimePass { get; }
        public MethodReference Game1IsFestival { get; }
        public FieldReference LocationCurrentEvent { get; }
        public FieldReference LocationFarmers { get; }
        public MethodReference LocationGetIsTemporary { get; }
        public MethodReference FarmersGetCount { get; }
        public MethodReference CharacterUpdate { get; }
        public FieldReference CharacterController { get; }
        public FieldReference CharacterForceUpdateTimer { get; }
        public MethodReference CharacterIsMoving { get; }
        public MethodReference CharacterGetSpeed { get; }
        public MethodReference CharacterSetSpeed { get; }
        public FieldReference NpcTemporaryController { get; }
        public FieldReference NpcCurrentScheduleDelay { get; }
        public MethodReference NpcGetIsWalkingInSquare { get; }
        public MethodReference NpcGetDirectionsToNewLocation { get; }
        public TypeReference MonsterType { get; }
        public TypeReference HorseType { get; }
        public MethodReference ObjectGetHashCode { get; }
        public MethodReference StringConcat { get; }
        public MethodReference StringOpInequality { get; }
        public MethodReference StringOpEquality { get; }
        public MethodReference Int32ToString { get; }
        public MethodReference Int32TryParse { get; }
        public MethodReference ConsoleWriteLine { get; }
        public MethodReference EnvironmentGetVariable { get; }
        public MethodReference TimeSpanGetTicks { get; }
        public MethodReference TimeSpanFromTicks { get; }
        public MethodReference GameTimeCtor { get; }
        public MethodReference GameTimeGetElapsed { get; }
        public MethodReference GameTimeSetElapsed { get; }
        public MethodReference GameTimeGetTotal { get; }
        public MethodReference GameTimeSetTotal { get; }
        public MethodReference GameTimeGetIsRunningSlowly { get; }
        public MethodReference GameTimeSetIsRunningSlowly { get; }

        private MethodReference? FindExisting(string key) => _existingMethods.TryGetValue(key, out MethodReference? method) ? method : null;

        private static string Key(MethodReference method) =>
            $"{method.DeclaringType.FullName}::{method.Name}({string.Join(",", method.Parameters.Select(static parameter => parameter.ParameterType.FullName))})";

        private static MethodReference CreateConsoleWriteLine(ModuleDefinition module, TypeSystem ts)
        {
            TypeReference? console = FindType(module, "System.Console");
            if (console is null)
            {
                throw new InvalidOperationException("Type reference 'System.Console' was not found in this assembly.");
            }

            return new MethodReference("WriteLine", ts.Void, console) { HasThis = false, Parameters = { new ParameterDefinition(ts.String) } };
        }

        private static FieldDefinition RequireField(TypeDefinition type, string name, bool isStatic)
        {
            for (TypeDefinition? current = type; current is not null; current = current.BaseType?.Resolve())
            {
                FieldDefinition? field = current.Fields.FirstOrDefault(candidate => candidate.Name == name && candidate.IsStatic == isStatic);
                if (field is not null)
                {
                    return field;
                }
            }

            throw new InvalidOperationException($"Field '{(isStatic ? "static " : string.Empty)}{type.FullName}.{name}' was not found in this assembly.");
        }

        private static MethodDefinition RequireMethod(TypeDefinition type, string name, string? returnType, TypeReference[] parameters)
        {
            for (TypeDefinition? current = type; current is not null; current = current.BaseType?.Resolve())
            {
                foreach (MethodDefinition method in current.Methods)
                {
                    if (method.Name != name || method.Parameters.Count != parameters.Length)
                    {
                        continue;
                    }

                    if (returnType is not null && method.ReturnType.FullName != returnType)
                    {
                        continue;
                    }

                    bool matches = true;
                    for (int i = 0; i < parameters.Length; i++)
                    {
                        if (method.Parameters[i].ParameterType.FullName != parameters[i].FullName)
                        {
                            matches = false;
                            break;
                        }
                    }

                    if (matches)
                    {
                        return method;
                    }
                }
            }

            throw new InvalidOperationException($"Method '{type.FullName}::{name}' was not found in this assembly.");
        }

        public static TypeReference? FindType(ModuleDefinition module, string fullName)
        {
            TypeDefinition? definition = module.GetType(fullName);
            if (definition is not null)
            {
                return definition;
            }

            foreach (TypeReference reference in module.GetTypeReferences())
            {
                if (reference.FullName == fullName)
                {
                    return reference;
                }
            }

            return null;
        }
    }
}
