using Mono.Cecil;
using Mono.Cecil.Cil;

namespace StardewMAPI.Nx.GamePatcher.Patching.Passes;

/// <summary>
/// Draws a loading status screen ("LOADING STARDEW VALLEY" / "LOADING FARM") by calling
/// <c>StardewMAPI.Nx.ModContent.LoadingScreen.Show(Game, string, string)</c> at the entry of
/// <c>Game1.LoadContent()</c> (the multi-minute content/mod load at startup) and
/// <c>Game1.loadForNewGame(bool)</c> (the long world/map creation after confirming a new
/// character or loading a save). The helper renders one frame with a black background, a
/// message and a small built-in 5x7 pixel font, presents it, and returns; the blocking load
/// then runs while the presented frame stays on screen, and the next game draw replaces it.
/// </summary>
internal sealed class LoadingScreenPass : IGamePatchPass
{
    internal const string Game1TypeName = "StardewValley.Game1";
    internal const string LoadContentMethodName = "LoadContent";
    internal const string LoadForNewGameMethodName = "loadForNewGame";
    internal const string HelperAssemblyName = "StardewMAPI.Nx.ModContent";
    internal const string HelperTypeName = "StardewMAPI.Nx.ModContent.LoadingScreen";
    internal const string HelperMethodName = "Show";
    internal const string HelperHideMethodName = "Hide";
    internal const string HelperOverlayMethodName = "DrawOverlay";
    internal const string DrawMethodName = "Draw";
    internal const string GameTimeTypeName = "Microsoft.Xna.Framework.GameTime";
    internal const string GameTypeName = "Microsoft.Xna.Framework.Game";
    internal const string MonoGameAssemblyName = "MonoGame.Framework";

    internal const string LoadContentTitle = "LOADING STARDEW VALLEY";
    internal const string LoadContentSubtitle = "MODS, PATCHES AND CONTENT - PLEASE WAIT";
    internal const string NewGameTitle = "LOADING FARM";
    internal const string NewGameSubtitle = "PREPARING WORLD MAPS - PLEASE WAIT";

    public GamePatchDefinition Definition { get; } = new(
        GamePatchCatalog.LoadingScreenId,
        "Show an in-game loading status screen during long startup and farm loading, plus non-blocking error toasts",
        "Adds a call to [StardewMAPI.Nx.ModContent]LoadingScreen.Show(GraphicsDevice, string, string) at the entry of Game1.LoadContent() and Game1.loadForNewGame(bool), LoadingScreen.Hide() at the entry of Game1.Draw(GameTime), and LoadingScreen.DrawOverlay(GraphicsDevice) before the final return of Game1.Draw(GameTime). The helper draws a full-screen frame with a black background, title/subtitle, a progress bar and a built-in 5x7 pixel-font status line, then presents it; SMAPI and the content manager refresh it during blocking mod/content/farm loads, and it tracks progress with a monotonic bar (done/total counts plus an elapsed-time estimate cached in /switch/StardewMAPI-nx/loading-stats.txt between runs). The next normal game draw ends the loading session, and the end-of-Draw overlay hook renders queued error/warning toasts in the top-left corner of every frame (non-blocking, auto-fading, never throws). The helpers swallow every exception and never alter game state.",
        "StardewValley.Game1::LoadContent(), StardewValley.Game1::loadForNewGame(System.Boolean) and StardewValley.Game1::Draw(Microsoft.Xna.Framework.GameTime); adds an assembly reference to StardewMAPI.Nx.ModContent (LoadingScreen.Show/Hide/DrawOverlay)",
        GamePatchRisk.Low,
        "Cosmetic only: removes the entry instruction sequences (one per load method and the draw entry hide) and adds a call before the final return of Draw. Safe for save compatibility; the helpers never modify game state.",
        null);

    public GamePatchResult Execute(GamePatchExecution execution)
    {
        ArgumentNullException.ThrowIfNull(execution);
        ModuleDefinition module = execution.Module;
        TypeDefinition? game1 = module.GetType(Game1TypeName);
        if (game1 is null)
        {
            return execution.Skipped($"Target type '{Game1TypeName}' was not found in this assembly.");
        }

        MethodDefinition? loadContent = game1.Methods.FirstOrDefault(static m =>
            m.Name == LoadContentMethodName && !m.IsStatic && m.Parameters.Count == 0 && m.ReturnType.MetadataType == MetadataType.Void);
        MethodDefinition? loadForNewGame = game1.Methods.FirstOrDefault(static m =>
            m.Name == LoadForNewGameMethodName && !m.IsStatic && m.Parameters.Count == 1 && m.Parameters[0].ParameterType.MetadataType == MetadataType.Boolean && m.ReturnType.MetadataType == MetadataType.Void);
        MethodDefinition? draw = game1.Methods.FirstOrDefault(static m =>
            m.Name == DrawMethodName && !m.IsStatic && m.Parameters.Count == 1 && m.Parameters[0].ParameterType.FullName == GameTimeTypeName && m.ReturnType.MetadataType == MetadataType.Void);
        if (loadContent is null || !loadContent.HasBody)
        {
            return execution.Unsupported($"Expected '{Game1TypeName}::{LoadContentMethodName}()' with an IL body was not found; refusing to patch.");
        }

        var targets = new List<(MethodDefinition Method, string Title, string Subtitle)>
        {
            (loadContent, LoadContentTitle, LoadContentSubtitle),
        };
        if (loadForNewGame is not null && loadForNewGame.HasBody)
        {
            targets.Add((loadForNewGame, NewGameTitle, NewGameSubtitle));
        }

        bool hasDraw = draw is not null && draw.HasBody;
        bool patchDrawHide = hasDraw && !HasHelperCall(draw!, HelperHideMethodName);
        bool patchDrawOverlay = hasDraw && !HasHelperCall(draw!, HelperOverlayMethodName);

        List<(MethodDefinition Method, string Title, string Subtitle)> pending = [.. targets
            .Where(t => !HasHelperCall(t.Method, HelperMethodName))];
        if (pending.Count == 0 && !patchDrawHide && !patchDrawOverlay)
        {
            return execution.Skipped("Already patched: Game1.LoadContent/loadForNewGame already start with LoadingScreen.Show and Game1.Draw hides the loading screen and draws the toast overlay.");
        }

        foreach ((MethodDefinition method, _, _) in pending)
        {
            if (method.Body.Instructions.Count == 0 || StartsExceptionHandler(method, method.Body.Instructions[0]))
            {
                return execution.Unsupported($"{IlFormatting.MethodDisplayName(method)} starts with an exception-handler boundary; refusing to patch.");
            }
        }

        int overlayInsertIndex = -1;
        if (patchDrawOverlay)
        {
            overlayInsertIndex = FindOverlayInsertIndex(draw!);
            if (overlayInsertIndex < 0)
            {
                return execution.Unsupported($"{IlFormatting.MethodDisplayName(draw!)} has no suitable final return instruction to insert LoadingScreen.DrawOverlay before; refusing to patch.");
            }
        }

        FieldDefinition? graphicsField = game1.Fields.FirstOrDefault(static f =>
            f.Name == "graphics" && f.IsStatic && f.FieldType.FullName == "Microsoft.Xna.Framework.GraphicsDeviceManager");
        if (graphicsField is null)
        {
            return execution.Unsupported($"Static field '{Game1TypeName}.graphics' (GraphicsDeviceManager) was not found; refusing to patch.");
        }

        TypeReference? deviceType = FindTypeReference(module, "Microsoft.Xna.Framework.Graphics.GraphicsDevice");
        if (deviceType is null)
        {
            return execution.Unsupported("Could not resolve/reference 'Microsoft.Xna.Framework.Graphics.GraphicsDevice'; refusing to patch.");
        }

        TypeReference graphicsManagerType = module.ImportReference(graphicsField.FieldType);
        var getGraphicsDevice = new MethodReference("get_GraphicsDevice", deviceType, graphicsManagerType)
        {
            HasThis = true,
            ExplicitThis = false,
        };

        AssemblyNameReference helperAssembly = FindOrAddAssemblyReference(module, HelperAssemblyName, new Version(0, 1, 0, 0));
        int separator = HelperTypeName.LastIndexOf('.');
        var helperType = new TypeReference(HelperTypeName[..separator], HelperTypeName[(separator + 1)..], module, helperAssembly);
        var show = new MethodReference(HelperMethodName, module.TypeSystem.Void, helperType)
        {
            HasThis = false,
            ExplicitThis = false,
        };
        show.Parameters.Add(new ParameterDefinition("device", ParameterAttributes.None, deviceType));
        show.Parameters.Add(new ParameterDefinition("title", ParameterAttributes.None, module.TypeSystem.String));
        show.Parameters.Add(new ParameterDefinition("subtitle", ParameterAttributes.None, module.TypeSystem.String));
        var hide = new MethodReference(HelperHideMethodName, module.TypeSystem.Void, helperType)
        {
            HasThis = false,
            ExplicitThis = false,
        };
        var drawOverlay = new MethodReference(HelperOverlayMethodName, module.TypeSystem.Void, helperType)
        {
            HasThis = false,
            ExplicitThis = false,
        };
        drawOverlay.Parameters.Add(new ParameterDefinition("device", ParameterAttributes.None, deviceType));

        int patched = 0;
        foreach ((MethodDefinition method, string title, string subtitle) in pending)
        {
            execution.CommitEdit(
                method,
                $"call {HelperTypeName}::{HelperMethodName}(Game1.graphics.GraphicsDevice, ...) at entry to show '{title} - {subtitle}' while the blocking load runs",
                editor =>
                {
                    IList<Instruction> live = editor.Instructions;
                    live.Insert(0, Instruction.Create(OpCodes.Ldsfld, graphicsField));
                    live.Insert(1, Instruction.Create(OpCodes.Callvirt, getGraphicsDevice));
                    live.Insert(2, Instruction.Create(OpCodes.Ldstr, title));
                    live.Insert(3, Instruction.Create(OpCodes.Ldstr, subtitle));
                    live.Insert(4, Instruction.Create(OpCodes.Call, show));
                    if (editor.Method.Body.MaxStackSize < 3)
                    {
                        editor.Method.Body.MaxStackSize = 3;
                    }
                });
            execution.AddDetail($"{IlFormatting.MethodDisplayName(method)} now shows the loading screen at entry.");
            patched++;
        }

        if (patchDrawHide)
        {
            execution.CommitEdit(
                draw!,
                $"call {HelperTypeName}::{HelperHideMethodName}() at entry of {DrawMethodName} so normal game drawing ends the loading screen session",
                editor =>
                {
                    editor.Instructions.Insert(0, Instruction.Create(OpCodes.Call, hide));
                });
            execution.AddDetail($"{IlFormatting.MethodDisplayName(draw!)} now hides the loading screen when normal drawing starts.");
            patched++;
        }

        if (patchDrawOverlay && overlayInsertIndex >= 0)
        {
            execution.CommitEdit(
                draw!,
                $"call {HelperTypeName}::{HelperOverlayMethodName}(Game1.graphics.GraphicsDevice) before the final return of {DrawMethodName} so non-blocking error toasts draw on every frame",
                editor =>
                {
                    IList<Instruction> live = editor.Instructions;
                    int insertAt = -1;
                    for (int i = live.Count - 1; i >= 0; i--)
                    {
                        if (live[i].OpCode.Code == Code.Ret)
                        {
                            insertAt = i;
                            break;
                        }
                    }

                    if (insertAt < 0)
                    {
                        insertAt = live.Count;
                    }

                    live.Insert(insertAt, Instruction.Create(OpCodes.Ldsfld, graphicsField));
                    live.Insert(insertAt + 1, Instruction.Create(OpCodes.Callvirt, getGraphicsDevice));
                    live.Insert(insertAt + 2, Instruction.Create(OpCodes.Call, drawOverlay));
                    if (editor.Method.Body.MaxStackSize < 1)
                    {
                        editor.Method.Body.MaxStackSize = 1;
                    }
                });
            execution.AddDetail($"{IlFormatting.MethodDisplayName(draw!)} now draws the toast overlay before returning.");
            patched++;
        }

        return execution.Applied($"{patched} Game1 load/draw edit(s) now display the loading status screen and error toast overlay during startup/runtime.");
    }

    private static TypeReference? FindTypeReference(ModuleDefinition module, string fullName)
    {
        foreach (TypeReference reference in module.GetTypeReferences())
        {
            if (reference.FullName == fullName)
            {
                return reference;
            }
        }

        return module.GetType(fullName);
    }

    private static bool HasHelperCall(MethodDefinition method, string helperMethod)
    {
        if (!method.HasBody)
        {
            return false;
        }

        foreach (Instruction instruction in method.Body.Instructions)
        {
            if (instruction.OpCode.Code == Code.Call && instruction.Operand is MethodReference reference &&
                reference.DeclaringType.FullName == HelperTypeName && reference.Name == helperMethod)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Find the index of the final return instruction to insert the toast overlay call before (skipping returns that sit on an exception-handler boundary).</summary>
    private static int FindOverlayInsertIndex(MethodDefinition method)
    {
        IList<Instruction> instructions = method.Body.Instructions;
        for (int i = instructions.Count - 1; i >= 0; i--)
        {
            Instruction instruction = instructions[i];
            if (instruction.OpCode.Code != Code.Ret)
            {
                continue;
            }

            if (StartsExceptionHandler(method, instruction))
            {
                continue;
            }

            // Ret in a filter/handler region: inserting immediately before it stays inside the same region.
            return i;
        }

        return -1;
    }

    private static bool StartsExceptionHandler(MethodDefinition method, Instruction instruction)
    {
        foreach (ExceptionHandler handler in method.Body.ExceptionHandlers)
        {
            if (ReferenceEquals(handler.TryStart, instruction) || ReferenceEquals(handler.HandlerStart, instruction) || ReferenceEquals(handler.FilterStart, instruction))
            {
                return true;
            }
        }

        return false;
    }

    private static AssemblyNameReference FindOrAddAssemblyReference(ModuleDefinition module, string name, Version version)
    {
        AssemblyNameReference? existing = module.AssemblyReferences.FirstOrDefault(reference => reference.Name == name);
        if (existing is not null)
        {
            return existing;
        }

        var added = new AssemblyNameReference(name, version);
        module.AssemblyReferences.Add(added);
        return added;
    }
}
