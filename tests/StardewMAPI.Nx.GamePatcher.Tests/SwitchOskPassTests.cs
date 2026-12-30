using System.Globalization;
using Mono.Cecil;
using Mono.Cecil.Cil;
using StardewMAPI.Nx.GamePatcher;
using StardewMAPI.Nx.GamePatcher.Cli;
using Xunit;
using Assembly = System.Reflection.Assembly;
using BindingFlags = System.Reflection.BindingFlags;
using FieldInfo = System.Reflection.FieldInfo;
using MethodInfo = System.Reflection.MethodInfo;

namespace StardewMAPI.Nx.GamePatcher.Tests;

public sealed class SwitchOskPassTests
{
    private const string PassId = GamePatchCatalog.SwitchOskId;
    private const string HelperTypeName = "StardewMAPI.Nx.Diagnostics.OskBridge";
    private const string ShowTextEntryDisplayName = "StardewValley.Game1::showTextEntry(StardewValley.Menus.TextBox)";

    private static (int ExitCode, string StdOut, string StdErr) Run(params string[] args)
    {
        using var stdout = new StringWriter(CultureInfo.InvariantCulture);
        using var stderr = new StringWriter(CultureInfo.InvariantCulture);
        int exitCode = CliApplication.Execute(args, stdout, stderr);
        return (exitCode, stdout.ToString(), stderr.ToString());
    }

    [Fact]
    public void Scan_DefaultPassSet_ExcludesSwitchOsk_AndOptionEnablesOnlyIt()
    {
        using var workspace = new TestWorkspace();
        string input = workspace.CopyFixtureToGameDirectory();

        GamePatchReport without = GamePatcher.Scan(input);
        Assert.Empty(without.Errors);
        Assert.Equal(12, without.Passes.Count);
        Assert.DoesNotContain(without.Passes, pass => pass.Id == PassId);

        // Other opt-in switches must not pull in the switch-osk pass.
        GamePatchReport withProfile = GamePatcher.Scan(input, new GamePatcherApplyOptions { FpsProfile = true });
        Assert.Empty(withProfile.Errors);
        Assert.Equal(13, withProfile.Passes.Count);
        Assert.DoesNotContain(withProfile.Passes, pass => pass.Id == PassId);

        // The small fixture has no Game1.showTextEntry(TextBox), so the pass reports Unsupported (validated before any edit).
        GamePatchReport withOsk = GamePatcher.Scan(input, new GamePatcherApplyOptions { SwitchOsk = true });
        Assert.Empty(withOsk.Errors);
        Assert.Equal(13, withOsk.Passes.Count);
        Assert.DoesNotContain(withOsk.Passes, pass => pass.Id == GamePatchCatalog.FpsProfileId);
        GamePatchResult osk = TestAssert.Pass(withOsk, PassId);
        Assert.Equal(GamePatchStatus.Unsupported, osk.Status);
        Assert.Contains("refusing to patch", osk.Reason, StringComparison.Ordinal);
        Assert.Empty(osk.Changes);
    }

    [Fact]
    public void Cli_HelpAndList_MentionSwitchOsk()
    {
        (int exitCode, string stdout, string stderr) = Run("--help");
        Assert.Equal(0, exitCode);
        Assert.Equal(string.Empty, stderr);
        Assert.Contains("--switch-osk", stdout, StringComparison.Ordinal);
        Assert.Contains("stmapi_show_keyboard", stdout, StringComparison.Ordinal);
        Assert.Contains("switch-osk", stdout, StringComparison.Ordinal);

        (int listExit, string listOut, _) = Run("list");
        Assert.Equal(0, listExit);
        Assert.Contains(PassId, listOut, StringComparison.Ordinal);
        Assert.Contains("Show the Nintendo Switch system keyboard", listOut, StringComparison.Ordinal);
    }

    [Fact]
    public void Definition_IsMediumRiskOptIn_WithDocumentedLabels()
    {
        GamePatchDefinition definition = GamePatcher.Passes.Single(pass => pass.Id == PassId);
        Assert.Equal(GamePatchRisk.Medium, definition.Risk);
        Assert.Null(definition.TargetAssembly);
        Assert.Contains("OskBridge", definition.Description, StringComparison.Ordinal);
        Assert.Contains("StardewValley.Game1::showTextEntry(StardewValley.Menus.TextBox)", definition.Target, StringComparison.Ordinal);
        Assert.Contains("Opt-in", definition.Notes, StringComparison.Ordinal);
        Assert.Contains("mgruntime", definition.Notes, StringComparison.Ordinal);
    }

    [Fact]
    public void Apply_OnFixtureWithoutTargets_FailsCleanlyWithoutWritingBrokenOutput()
    {
        using var workspace = new TestWorkspace();
        string input = workspace.CopyFixtureToGameDirectory();
        string inputHash = TestWorkspace.Sha256OfFile(input);

        GamePatchReport report = GamePatcher.Apply(input, workspace.PathOf("out"), new GamePatcherApplyOptions { PassIds = [PassId] });

        GamePatchResult pass = TestAssert.Pass(report, PassId);
        Assert.Equal(GamePatchStatus.Unsupported, pass.Status);
        Assert.Empty(pass.Changes);
        Assert.Equal(inputHash, TestWorkspace.Sha256OfFile(input));
    }

    [Fact]
    public void Apply_OnSyntheticShowTextEntry_HooksEntryAndAddsHelperWithNativePInvoke()
    {
        using var workspace = new TestWorkspace();
        string gameDir = workspace.PathOf("game");
        Directory.CreateDirectory(gameDir);
        string dllPath = Path.Combine(gameDir, "Stardew Valley.dll");
        SyntheticShowTextEntryFixture.Build(dllPath);
        string inputHash = TestWorkspace.Sha256OfFile(dllPath);

        GamePatchReport report = GamePatcher.Apply(dllPath, workspace.PathOf("out"), new GamePatcherApplyOptions { PassIds = [PassId] });
        Assert.Empty(report.Errors);
        Assert.Empty(report.Warnings);
        GamePatchResult pass = TestAssert.Pass(report, PassId);
        Assert.Equal(GamePatchStatus.Applied, pass.Status);
        GamePatchChange change = pass.Changes.Single(candidate => candidate.Method == ShowTextEntryDisplayName);
        Assert.Equal(4, change.InstructionsAfter - change.InstructionsBefore);
        Assert.Contains(pass.Changes, candidate => candidate.Method.Contains("OskBridge::Show(", StringComparison.Ordinal));
        Assert.Contains(pass.Changes, candidate => candidate.Method.Contains("OskBridge::Utf8Alloc(", StringComparison.Ordinal));
        Assert.Contains(pass.Details, detail => detail.Contains("OskBridge::Show", StringComparison.Ordinal));
        Assert.True(report.Output!.Verified);
        Assert.Equal(inputHash, TestWorkspace.Sha256OfFile(dllPath));
        Assert.NotEqual(inputHash, report.Output.Sha256);

        using (ModuleDefinition output = ModuleDefinition.ReadModule(report.Output.AssemblyPath, new ReaderParameters { InMemory = true }))
        {
            // The launcher library module reference is present and the native import is a real P/Invoke declaration.
            Assert.Contains(output.ModuleReferences, reference => reference.Name == GamePatchCatalog.LauncherNativeLibraryName);
            TypeDefinition helper = output.GetType(HelperTypeName) ?? throw new InvalidOperationException("helper type missing");
            Assert.True(helper.IsAbstract && helper.IsSealed);
            Assert.NotNull(helper.Fields.SingleOrDefault(field => field.Name == "s_Unavailable" && field.IsStatic && field.FieldType.FullName == "System.Boolean"));
            Assert.NotNull(helper.Fields.SingleOrDefault(field => field.Name == "s_Busy" && field.IsStatic && field.FieldType.FullName == "System.Boolean"));
            foreach (MethodDefinition helperMethod in helper.Methods.Where(method => method.HasBody))
            {
                Assert.Empty(StardewMAPI.Nx.CecilIl.IlVerifier.Verify(helperMethod));
                Assert.Empty(StardewMAPI.Nx.CecilIl.IlTypeVerifier.Verify(helperMethod));
            }

            MethodDefinition show = helper.Methods.Single(method => method.Name == "Show");
            Assert.True(show.IsPublic && show.IsStatic);
            Assert.Equal("System.Boolean", show.ReturnType.FullName);
            ParameterDefinition showBox = Assert.Single(show.Parameters);
            Assert.Equal("StardewValley.Menus.TextBox", showBox.ParameterType.FullName);
            Assert.True(show.HasBody);
            Assert.Single(show.Body.ExceptionHandlers);

            MethodDefinition applyResult = helper.Methods.Single(method => method.Name == "ApplyResult");
            Assert.True(applyResult.IsPublic && applyResult.IsStatic);
            Assert.Equal("System.Void", applyResult.ReturnType.FullName);
            Assert.Equal(["StardewValley.Menus.TextBox", "System.String"], applyResult.Parameters.Select(parameter => parameter.ParameterType.FullName).ToArray());

            MethodDefinition native = helper.Methods.Single(method => method.Name == "stmapi_show_keyboard");
            Assert.True(native.IsPInvokeImpl);
            Assert.False(native.HasBody);
            Assert.Equal(MethodImplAttributes.PreserveSig, native.ImplAttributes);
            Assert.NotNull(native.PInvokeInfo);
            Assert.Equal("stmapi_show_keyboard", native.PInvokeInfo!.EntryPoint);
            Assert.Equal("mgruntime", native.PInvokeInfo.Module.Name);
            Assert.Equal(PInvokeAttributes.NoMangle | PInvokeAttributes.CallConvCdecl, native.PInvokeInfo.Attributes);
            Assert.Equal("System.Int32", native.ReturnType.FullName);
            Assert.Equal(
                ["System.IntPtr", "System.IntPtr", "System.Int32", "System.Int32", "System.IntPtr", "System.UInt32"],
                native.Parameters.Select(parameter => parameter.ParameterType.FullName).ToArray());

            // Hook: ldarg.0; call Show; brfalse <original first instruction>; ret; <original body unchanged>
            MethodDefinition showTextEntry = output.GetType("StardewValley.Game1")!.Methods.Single(method => method.Name == "showTextEntry");
            Mono.Collections.Generic.Collection<Instruction> il = showTextEntry.Body.Instructions;
            Assert.Equal(8, il.Count);
            Assert.Equal(Code.Ldarg_0, il[0].OpCode.Code);
            Assert.Equal(Code.Call, il[1].OpCode.Code);
            var called = (MethodReference)il[1].Operand!;
            Assert.Equal(HelperTypeName, called.DeclaringType.FullName);
            Assert.Equal("Show", called.Name);
            Assert.Equal(Code.Brfalse, il[2].OpCode.Code);
            Assert.Same(il[4], il[2].Operand);
            Assert.Equal(Code.Ret, il[3].OpCode.Code);
            Assert.Equal(Code.Ldarg_0, il[4].OpCode.Code);
            Assert.Equal(Code.Newobj, il[5].OpCode.Code);
            Assert.Equal(Code.Pop, il[6].OpCode.Code);
            Assert.Equal(Code.Ret, il[7].OpCode.Code);

            // Re-apply on the already-patched output skips cleanly (no double hook, no second helper).
            GamePatchReport second = GamePatcher.Apply(report.Output.AssemblyPath, workspace.PathOf("out2"), new GamePatcherApplyOptions { PassIds = [PassId] });
            Assert.Empty(second.Errors);
            GamePatchResult secondPass = Assert.Single(second.Passes);
            Assert.Equal(GamePatchStatus.Skipped, secondPass.Status);
            Assert.Contains("Already patched", secondPass.Reason, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void PatchedHelper_OnDesktopHost_FallsBackToVanillaKeyboard_AndApplyResultWritesTextAndSubmits()
    {
        using var workspace = new TestWorkspace();
        string gameDir = workspace.PathOf("game");
        Directory.CreateDirectory(gameDir);
        string dllPath = Path.Combine(gameDir, "Stardew Valley.dll");
        SyntheticShowTextEntryFixture.Build(dllPath);

        GamePatchReport report = GamePatcher.Apply(dllPath, workspace.PathOf("out"), new GamePatcherApplyOptions { PassIds = [PassId] });
        Assert.Empty(report.Errors);
        Assert.Equal(GamePatchStatus.Applied, TestAssert.Pass(report, PassId).Status);

        // Execute the patched assembly in this process. There is no "mgruntime" native library on the desktop host,
        // so OskBridge.Show must catch the DllNotFoundException and let Game1.showTextEntry run the original body.
        Assembly patched = Assembly.LoadFrom(report.Output!.AssemblyPath);
        Type game1 = patched.GetType("StardewValley.Game1") ?? throw new InvalidOperationException("Game1 missing");
        Type textBoxType = patched.GetType("StardewValley.Menus.TextBox") ?? throw new InvalidOperationException("TextBox missing");
        Type chatTextBoxType = patched.GetType("StardewValley.Menus.ChatTextBox") ?? throw new InvalidOperationException("ChatTextBox missing");
        Type entryMenuType = patched.GetType("StardewValley.Menus.TextEntryMenu") ?? throw new InvalidOperationException("TextEntryMenu missing");
        Type helper = patched.GetType(HelperTypeName) ?? throw new InvalidOperationException("helper type missing");
        MethodInfo showTextEntry = game1.GetMethod("showTextEntry", BindingFlags.Public | BindingFlags.Static)!;
        MethodInfo show = helper.GetMethod("Show", BindingFlags.Public | BindingFlags.Static)!;
        MethodInfo applyResult = helper.GetMethod("ApplyResult", BindingFlags.Public | BindingFlags.Static)!;
        FieldInfo openedCount = entryMenuType.GetField("openCount", BindingFlags.Public | BindingFlags.Static)!;
        FieldInfo submitCount = textBoxType.GetField("submitCount", BindingFlags.Public | BindingFlags.Static)!;
        FieldInfo lastCommand = textBoxType.GetField("lastCommand", BindingFlags.Public | BindingFlags.Instance)!;

        object box = Activator.CreateInstance(textBoxType)!;
        textBoxType.GetProperty("Text")!.SetValue(box, "Default");
        Assert.Equal(0, (int)openedCount.GetValue(null)!);

        TextWriter originalOut = Console.Out;
        using var capture = new StringWriter(CultureInfo.InvariantCulture);
        try
        {
            Console.SetOut(capture);

            // First call: native library missing -> caught, logged, Show returns false -> vanilla TextEntryMenu opens.
            showTextEntry.Invoke(null, [box]);
            Assert.Equal(1, (int)openedCount.GetValue(null)!);
            Assert.Equal("Default", textBoxType.GetProperty("Text")!.GetValue(box));
            Assert.Equal(0, (int)submitCount.GetValue(null)!);

            // The failure is latched: later Show calls return false without touching the native path or the vanilla body.
            Assert.Equal(false, show.Invoke(null, [box]));
            Assert.Equal(false, show.Invoke(null, [null]));
            Assert.Equal(1, (int)openedCount.GetValue(null)!);
            showTextEntry.Invoke(null, [box]);
            Assert.Equal(2, (int)openedCount.GetValue(null)!);
        }
        finally
        {
            Console.SetOut(originalOut);
        }

        string log = capture.ToString();
        Assert.Contains("switch-osk: system keyboard unavailable: ", log, StringComparison.Ordinal);
        Assert.DoesNotContain("using the in-game keyboard", log, StringComparison.Ordinal); // the exception path logs prefix + ex.Message

        // ApplyResult is the OK path of Show: it writes the text and raises the normal submit command.
        applyResult.Invoke(null, [box, "Abigail"]);
        Assert.Equal("Abigail", textBoxType.GetProperty("Text")!.GetValue(box));
        Assert.Equal(1, (int)submitCount.GetValue(null)!);
        Assert.Equal('\r', (char)lastCommand.GetValue(box)!);

        // ChatTextBox: text goes through RecieveTextInput(char) per character (the chat width check lives there),
        // the base Text property is left alone and the submit command still fires.
        object chat = Activator.CreateInstance(chatTextBoxType)!;
        textBoxType.GetProperty("Text")!.SetValue(chat, "");
        applyResult.Invoke(null, [chat, "Hello"]);
        Assert.Equal("Hello", chatTextBoxType.GetField("receivedText")!.GetValue(chat));
        Assert.Equal(string.Empty, textBoxType.GetProperty("Text")!.GetValue(chat));
        Assert.Equal(2, (int)submitCount.GetValue(null)!);
        Assert.Equal('\r', (char)lastCommand.GetValue(chat)!);

        // A null result is treated as an empty string (clears the box) and still submits; null box is ignored.
        applyResult.Invoke(null, [box, null]);
        Assert.Equal(string.Empty, textBoxType.GetProperty("Text")!.GetValue(box));
        Assert.Equal(3, (int)submitCount.GetValue(null)!);
        applyResult.Invoke(null, [null, "ignored"]);
        Assert.Equal(3, (int)submitCount.GetValue(null)!);
    }

    [Fact]
    public void Apply_RealGameDll_AppliesSwitchOskAtShowTextEntry()
    {
        string? realPath = FindRealGameAssembly();
        if (realPath is null)
        {
            return;
        }

        using var workspace = new TestWorkspace();
        string input = CopyRealGameToWorkspace(realPath, workspace);
        string inputHash = TestWorkspace.Sha256OfFile(input);

        GamePatchReport report = GamePatcher.Apply(input, workspace.PathOf("out"), new GamePatcherApplyOptions { PassIds = [PassId] });

        Assert.Empty(report.Errors);
        Assert.Empty(report.Warnings);
        GamePatchResult pass = TestAssert.Pass(report, PassId);
        Assert.Equal(GamePatchStatus.Applied, pass.Status);
        GamePatchChange change = pass.Changes.Single(candidate => candidate.Method == ShowTextEntryDisplayName);
        Assert.Equal(change.InstructionsBefore + 4, change.InstructionsAfter);
        Assert.Contains("OskBridge.Show", change.Edit, StringComparison.Ordinal);
        Assert.True(report.Output!.Verified);
        Assert.Equal(inputHash, TestWorkspace.Sha256OfFile(input));

        using (ModuleDefinition output = ModuleDefinition.ReadModule(report.Output.AssemblyPath, new ReaderParameters { InMemory = true }))
        {
            TypeDefinition helper = output.GetType(HelperTypeName) ?? throw new InvalidOperationException("helper type missing");
            MethodDefinition native = helper.Methods.Single(method => method.Name == "stmapi_show_keyboard");
            Assert.True(native.IsPInvokeImpl);
            Assert.Equal("stmapi_show_keyboard", native.PInvokeInfo!.EntryPoint);
            Assert.Equal("mgruntime", native.PInvokeInfo.Module.Name);
            Assert.Contains(output.ModuleReferences, reference => reference.Name == "mgruntime");

            MethodDefinition showTextEntry = output.GetType("StardewValley.Game1")!.Methods.Single(method => method.Name == "showTextEntry");
            Mono.Collections.Generic.Collection<Instruction> il = showTextEntry.Body.Instructions;
            Assert.Equal(Code.Ldarg_0, il[0].OpCode.Code);
            Assert.Equal(Code.Call, il[1].OpCode.Code);
            Assert.Equal(HelperTypeName, ((MethodReference)il[1].Operand!).DeclaringType.FullName);
            Assert.Equal(Code.Brfalse, il[2].OpCode.Code);
            Assert.Same(il[4], il[2].Operand);
            Assert.Equal(Code.Ret, il[3].OpCode.Code);
            Assert.Equal(Code.Ldc_I4_0, il[4].OpCode.Code); // original first instruction: timerUntilMouseFade = 0
            Assert.Equal(Code.Stsfld, il[5].OpCode.Code);

            // The other text input entry points are untouched: the hook is the single showTextEntry choke point.
            TypeDefinition textBox = output.GetType("StardewValley.Menus.TextBox")!;
            MethodDefinition update = textBox.Methods.Single(method => method.Name == "Update");
            Assert.Contains(update.Body.Instructions, instruction => instruction.OpCode.Code == Code.Call && instruction.Operand is MethodReference called && called.Name == "showTextEntry");
        }

        // Idempotent: a second apply on the patched output skips the pass and keeps the bytes.
        GamePatchReport second = GamePatcher.Apply(report.Output.AssemblyPath, workspace.PathOf("out2"), new GamePatcherApplyOptions { PassIds = [PassId] });
        Assert.Empty(second.Errors);
        Assert.Equal(GamePatchStatus.Skipped, Assert.Single(second.Passes).Status);
    }

    private static string CopyRealGameToWorkspace(string realPath, TestWorkspace workspace)
    {
        string input = workspace.PathOf("game/Stardew Valley.dll");
        string gameDir = Path.GetDirectoryName(input)!;
        Directory.CreateDirectory(gameDir);
        File.Copy(realPath, input);

        // Cecil resolves the declaring types of the game's existing P/Invoke declarations when writing the patched
        // assembly, so the referenced game assemblies must sit next to the copy (same as ZlibSavesRealDllTests).
        using AssemblyDefinition assembly = AssemblyDefinition.ReadAssembly(realPath, new ReaderParameters { ReadingMode = ReadingMode.Deferred, ReadSymbols = false, InMemory = true });
        foreach (AssemblyNameReference reference in assembly.MainModule.AssemblyReferences)
        {
            string dependency = Path.Combine(Path.GetDirectoryName(realPath)!, reference.Name + ".dll");
            string destination = Path.Combine(gameDir, reference.Name + ".dll");
            if (File.Exists(dependency) && !File.Exists(destination))
            {
                File.Copy(dependency, destination);
            }
        }

        return input;
    }

    private static string? FindRealGameAssembly()
    {
        string? overridePath = Environment.GetEnvironmentVariable("STARDEWMAPI_NX_GAME_DLL");
        if (!string.IsNullOrWhiteSpace(overridePath) && File.Exists(overridePath))
        {
            return overridePath;
        }

        const string steamPath = @"C:\Program Files (x86)\Steam\steamapps\common\Stardew Valley\Stardew Valley.dll";
        return File.Exists(steamPath) ? steamPath : null;
    }

    /// <summary>
    /// Builds a minimal synthetic "Stardew Valley.dll" with the types the switch-osk pass touches: TextBox/ChatTextBox
    /// stubs with the members OskBridge calls, a TextEntryMenu that counts in-game keyboard opens, Game1.showTextEntry
    /// creating TextEntryMenu, and a BclRefs method carrying the BCL member references the helper reuses.
    /// </summary>
    private static class SyntheticShowTextEntryFixture
    {
        public static void Build(string path)
        {
            using ModuleDefinition module = ModuleDefinition.CreateModule("Stardew Valley SwitchOsk Fixture", ModuleKind.Dll);
            TypeSystem ts = module.TypeSystem;

            MethodReference objectCtor = new(".ctor", ts.Void, ts.Object) { HasThis = true };
            MethodReference stringConcat = module.ImportReference(typeof(string).GetMethod(nameof(string.Concat), [typeof(string), typeof(string)])!);
            MethodReference charToString = module.ImportReference(typeof(char).GetMethod(nameof(char.ToString), Type.EmptyTypes)!);

            // --- StardewValley.Menus.TextBox -------------------------------------------------------------
            TypeDefinition textBox = AddClass(module, "StardewValley.Menus", "TextBox", ts.Object);
            FieldDefinition numbersOnly = AddField(textBox, "numbersOnly", FieldAttributes.Public, ts.Boolean);
            FieldDefinition textLimit = AddField(textBox, "textLimit", FieldAttributes.Public, ts.Int32);
            FieldDefinition textField = AddField(textBox, "_text", FieldAttributes.Private, ts.String);
            FieldDefinition titleField = AddField(textBox, "_title", FieldAttributes.Private, ts.String);
            FieldDefinition passwordField = AddField(textBox, "_password", FieldAttributes.Private, ts.Boolean);
            FieldDefinition lastCommand = AddField(textBox, "lastCommand", FieldAttributes.Public, ts.Char);
            FieldDefinition submitCount = AddField(textBox, "submitCount", FieldAttributes.Public | FieldAttributes.Static, ts.Int32);

            AddCtor(textBox, objectCtor);
            MethodDefinition getText = AddAccessor(textBox, "get_Text", ts.String, il =>
            {
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Ldfld, textField);
                il.Emit(OpCodes.Ret);
            });
            MethodDefinition setText = AddAccessor(textBox, "set_Text", ts.Void, il =>
            {
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Ldarg_1);
                il.Emit(OpCodes.Stfld, textField);
                il.Emit(OpCodes.Ret);
            }, ts.String);
            MethodDefinition getTitleText = AddAccessor(textBox, "get_TitleText", ts.String, il =>
            {
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Ldfld, titleField);
                il.Emit(OpCodes.Ret);
            });
            MethodDefinition getPasswordBox = AddAccessor(textBox, "get_PasswordBox", ts.Boolean, il =>
            {
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Ldfld, passwordField);
                il.Emit(OpCodes.Ret);
            });
            AddProperty(textBox, "Text", ts.String, getText, setText);
            AddProperty(textBox, "TitleText", ts.String, getTitleText, null);
            AddProperty(textBox, "PasswordBox", ts.Boolean, getPasswordBox, null);
            MethodDefinition receiveCommand = AddMethod(textBox, "RecieveCommandInput", ts.Void, MethodAttributes.Public | MethodAttributes.Virtual | MethodAttributes.NewSlot, ("command", ts.Char));
            {
                ILProcessor il = receiveCommand.Body.GetILProcessor();
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Ldarg_1);
                il.Emit(OpCodes.Stfld, lastCommand);
                il.Emit(OpCodes.Ldsfld, submitCount);
                il.Emit(OpCodes.Ldc_I4_1);
                il.Emit(OpCodes.Add);
                il.Emit(OpCodes.Stsfld, submitCount);
                il.Emit(OpCodes.Ret);
            }

            // --- StardewValley.Menus.ChatTextBox : TextBox ----------------------------------------------
            TypeDefinition chatTextBox = AddClass(module, "StardewValley.Menus", "ChatTextBox", textBox);
            FieldDefinition receivedText = AddField(chatTextBox, "receivedText", FieldAttributes.Public, ts.String);
            AddBaseCtor(chatTextBox, textBox);
            MethodDefinition chatReceiveChar = AddMethod(chatTextBox, "RecieveTextInput", ts.Void, MethodAttributes.Public | MethodAttributes.Virtual, ("inputChar", ts.Char));
            {
                ILProcessor il = chatReceiveChar.Body.GetILProcessor();
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Ldfld, receivedText);
                il.Emit(OpCodes.Ldarga_S, chatReceiveChar.Parameters[0]);
                il.Emit(OpCodes.Call, charToString);
                il.Emit(OpCodes.Call, stringConcat);
                il.Emit(OpCodes.Stfld, receivedText);
                il.Emit(OpCodes.Ret);
            }

            // --- StardewValley.Menus.TextEntryMenu ------------------------------------------------------
            TypeDefinition entryMenu = AddClass(module, "StardewValley.Menus", "TextEntryMenu", ts.Object);
            FieldDefinition openCount = AddField(entryMenu, "openCount", FieldAttributes.Public | FieldAttributes.Static, ts.Int32);
            MethodDefinition entryCtor = AddMethod(entryMenu, ".ctor", ts.Void, MethodAttributes.Public | MethodAttributes.HideBySig | MethodAttributes.SpecialName | MethodAttributes.RTSpecialName, ("target", textBox));
            {
                ILProcessor il = entryCtor.Body.GetILProcessor();
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Call, objectCtor);
                il.Emit(OpCodes.Ldsfld, openCount);
                il.Emit(OpCodes.Ldc_I4_1);
                il.Emit(OpCodes.Add);
                il.Emit(OpCodes.Stsfld, openCount);
                il.Emit(OpCodes.Ret);
            }

            // --- StardewValley.Game1.showTextEntry(TextBox) ---------------------------------------------
            TypeDefinition game1 = AddClass(module, "StardewValley", "Game1", ts.Object);
            MethodDefinition showTextEntry = AddMethod(game1, "showTextEntry", ts.Void, MethodAttributes.Public | MethodAttributes.Static, ("text_box", textBox));
            {
                ILProcessor il = showTextEntry.Body.GetILProcessor();
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Newobj, entryCtor);
                il.Emit(OpCodes.Pop);
                il.Emit(OpCodes.Ret);
            }

            // Keep the fields alive for the compiler (they are referenced by reflection in the behavior test).
            _ = numbersOnly;
            _ = textLimit;
            _ = passwordField;

            // --- Fixture.BclRefs.Touch(): carries the BCL member references the helper reuses -----------
            TypeDefinition bclRefs = AddClass(module, "Fixture", "BclRefs", ts.Object);
            MethodDefinition touch = AddMethod(bclRefs, "Touch", ts.Void, MethodAttributes.Public | MethodAttributes.Static);
            {
                ILProcessor il = touch.Body.GetILProcessor();
                MethodReference Import(Type type, string name, params Type[] parameters) => module.ImportReference(type.GetMethod(name, parameters)!);

                // IntPtr.Zero
                il.Emit(OpCodes.Ldsfld, module.ImportReference(typeof(IntPtr).GetField(nameof(IntPtr.Zero))!));
                il.Emit(OpCodes.Pop);
                // Marshal.AllocHGlobal(int), FreeHGlobal(IntPtr), ReadByte(IntPtr, int), WriteByte(IntPtr, int, byte)
                EmitCall(il, Import(typeof(System.Runtime.InteropServices.Marshal), nameof(System.Runtime.InteropServices.Marshal.AllocHGlobal), typeof(int)), OpCodes.Call, [typeof(int)]);
                EmitCall(il, Import(typeof(System.Runtime.InteropServices.Marshal), nameof(System.Runtime.InteropServices.Marshal.FreeHGlobal), typeof(IntPtr)), OpCodes.Call, [typeof(IntPtr)]);
                EmitCall(il, Import(typeof(System.Runtime.InteropServices.Marshal), nameof(System.Runtime.InteropServices.Marshal.ReadByte), typeof(IntPtr), typeof(int)), OpCodes.Call, [typeof(IntPtr), typeof(int)]);
                EmitCall(il, Import(typeof(System.Runtime.InteropServices.Marshal), nameof(System.Runtime.InteropServices.Marshal.WriteByte), typeof(IntPtr), typeof(int), typeof(byte)), OpCodes.Call, [typeof(IntPtr), typeof(int), typeof(byte)]);
                // Marshal.Copy(byte[], int, IntPtr, int) and Marshal.Copy(IntPtr, byte[], int, int)
                EmitCall(il, Import(typeof(System.Runtime.InteropServices.Marshal), nameof(System.Runtime.InteropServices.Marshal.Copy), typeof(byte[]), typeof(int), typeof(IntPtr), typeof(int)), OpCodes.Call, [typeof(byte[]), typeof(int), typeof(IntPtr), typeof(int)]);
                EmitCall(il, Import(typeof(System.Runtime.InteropServices.Marshal), nameof(System.Runtime.InteropServices.Marshal.Copy), typeof(IntPtr), typeof(byte[]), typeof(int), typeof(int)), OpCodes.Call, [typeof(IntPtr), typeof(byte[]), typeof(int), typeof(int)]);
                // Encoding.UTF8, GetBytes(string), GetString(byte[], int, int)
                MethodReference getUtf8 = module.ImportReference(typeof(System.Text.Encoding).GetProperty(nameof(System.Text.Encoding.UTF8))!.GetMethod!);
                MethodReference getBytes = module.ImportReference(typeof(System.Text.Encoding).GetMethod(nameof(System.Text.Encoding.GetBytes), [typeof(string)])!);
                MethodReference getString = module.ImportReference(typeof(System.Text.Encoding).GetMethod(nameof(System.Text.Encoding.GetString), [typeof(byte[]), typeof(int), typeof(int)])!);
                il.Emit(OpCodes.Call, getUtf8);
                il.Emit(OpCodes.Pop);
                il.Emit(OpCodes.Call, getUtf8);
                il.Emit(OpCodes.Ldstr, "x");
                il.Emit(OpCodes.Callvirt, getBytes);
                il.Emit(OpCodes.Pop);
                il.Emit(OpCodes.Call, getUtf8);
                il.Emit(OpCodes.Ldc_I4_0);
                il.Emit(OpCodes.Newarr, ts.Byte);
                il.Emit(OpCodes.Ldc_I4_0);
                il.Emit(OpCodes.Ldc_I4_0);
                il.Emit(OpCodes.Callvirt, getString);
                il.Emit(OpCodes.Pop);
                // string.Concat(string, string), Length, Chars[int]
                il.Emit(OpCodes.Ldstr, "a");
                il.Emit(OpCodes.Ldstr, "b");
                il.Emit(OpCodes.Call, stringConcat);
                il.Emit(OpCodes.Pop);
                il.Emit(OpCodes.Ldstr, "ab");
                il.Emit(OpCodes.Callvirt, module.ImportReference(typeof(string).GetProperty(nameof(string.Length))!.GetMethod!));
                il.Emit(OpCodes.Pop);
                il.Emit(OpCodes.Ldstr, "ab");
                il.Emit(OpCodes.Ldc_I4_0);
                il.Emit(OpCodes.Callvirt, module.ImportReference(typeof(string).GetProperty("Chars")!.GetMethod!));
                il.Emit(OpCodes.Pop);
                // Console.WriteLine(string); Exception.Message
                il.Emit(OpCodes.Ldstr, "touch");
                il.Emit(OpCodes.Call, module.ImportReference(typeof(Console).GetMethod(nameof(Console.WriteLine), [typeof(string)])!));
                MethodReference exceptionCtor = module.ImportReference(typeof(Exception).GetConstructor(Type.EmptyTypes)!);
                il.Emit(OpCodes.Newobj, exceptionCtor);
                il.Emit(OpCodes.Callvirt, module.ImportReference(typeof(Exception).GetProperty(nameof(Exception.Message))!.GetMethod!));
                il.Emit(OpCodes.Pop);
                il.Emit(OpCodes.Ret);

                static void EmitCall(ILProcessor il, MethodReference method, OpCode call, Type[] parameters)
                {
                    foreach (Type parameter in parameters)
                    {
                        if (parameter == typeof(int))
                        {
                            il.Emit(OpCodes.Ldc_I4_0);
                        }
                        else if (parameter == typeof(byte))
                        {
                            il.Emit(OpCodes.Ldc_I4_0);
                        }
                        else if (parameter == typeof(IntPtr))
                        {
                            il.Emit(OpCodes.Ldsfld, method.Module.ImportReference(typeof(IntPtr).GetField(nameof(IntPtr.Zero))!));
                        }
                        else if (parameter == typeof(byte[]))
                        {
                            il.Emit(OpCodes.Ldc_I4_0);
                            il.Emit(OpCodes.Newarr, method.Module.TypeSystem.Byte);
                        }
                        else
                        {
                            throw new NotSupportedException(parameter.FullName);
                        }
                    }

                    il.Emit(call, method);
                    if (method.ReturnType.FullName != "System.Void")
                    {
                        il.Emit(OpCodes.Pop);
                    }
                }
            }

            module.Write(path);
        }

        private static TypeDefinition AddClass(ModuleDefinition module, string ns, string name, TypeReference baseType)
        {
            var type = new TypeDefinition(ns, name, TypeAttributes.Public | TypeAttributes.Class | TypeAttributes.BeforeFieldInit, baseType);
            module.Types.Add(type);
            return type;
        }

        private static FieldDefinition AddField(TypeDefinition type, string name, FieldAttributes attributes, TypeReference fieldType)
        {
            var field = new FieldDefinition(name, attributes, fieldType);
            type.Fields.Add(field);
            return field;
        }

        private static MethodDefinition AddMethod(TypeDefinition type, string name, TypeReference returnType, MethodAttributes attributes, params (string Name, TypeReference Type)[] parameters)
        {
            var method = new MethodDefinition(name, attributes | MethodAttributes.HideBySig, returnType);
            method.Body = new MethodBody(method) { InitLocals = true, MaxStackSize = 8 };
            foreach ((string parameterName, TypeReference parameterType) in parameters)
            {
                method.Parameters.Add(new ParameterDefinition(parameterName, ParameterAttributes.None, parameterType));
            }

            type.Methods.Add(method);
            return method;
        }

        private static void AddCtor(TypeDefinition type, MethodReference objectCtor)
        {
            MethodDefinition ctor = AddMethod(type, ".ctor", type.Module.TypeSystem.Void, MethodAttributes.Public | MethodAttributes.HideBySig | MethodAttributes.SpecialName | MethodAttributes.RTSpecialName);
            ILProcessor il = ctor.Body.GetILProcessor();
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Call, objectCtor);
            il.Emit(OpCodes.Ret);
        }

        private static void AddBaseCtor(TypeDefinition type, TypeDefinition baseType)
        {
            MethodReference baseCtor = baseType.Methods.Single(method => method.Name == ".ctor" && method.Parameters.Count == 0);
            MethodDefinition ctor = AddMethod(type, ".ctor", type.Module.TypeSystem.Void, MethodAttributes.Public | MethodAttributes.HideBySig | MethodAttributes.SpecialName | MethodAttributes.RTSpecialName);
            ILProcessor il = ctor.Body.GetILProcessor();
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Call, baseCtor);
            il.Emit(OpCodes.Ret);
        }

        private static MethodDefinition AddAccessor(TypeDefinition type, string name, TypeReference returnType, Action<ILProcessor> emitBody, params TypeReference[] parameterTypes)
        {
            var method = new MethodDefinition(name, MethodAttributes.Public | MethodAttributes.HideBySig | MethodAttributes.SpecialName, returnType);
            method.Body = new MethodBody(method) { InitLocals = true, MaxStackSize = 4 };
            for (int i = 0; i < parameterTypes.Length; i++)
            {
                method.Parameters.Add(new ParameterDefinition("value" + i, ParameterAttributes.None, parameterTypes[i]));
            }

            ILProcessor il = method.Body.GetILProcessor();
            emitBody(il);
            type.Methods.Add(method);
            return method;
        }

        private static void AddProperty(TypeDefinition type, string name, TypeReference propertyType, MethodDefinition? getter, MethodDefinition? setter)
        {
            var property = new PropertyDefinition(name, PropertyAttributes.None, propertyType) { GetMethod = getter, SetMethod = setter };
            type.Properties.Add(property);
        }
    }
}
