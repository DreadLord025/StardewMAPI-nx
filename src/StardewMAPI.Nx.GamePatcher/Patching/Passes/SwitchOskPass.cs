using Mono.Cecil;
using Mono.Cecil.Cil;

namespace StardewMAPI.Nx.GamePatcher.Patching.Passes;

/// <summary>
/// Opt-in pass: shows the Nintendo Switch system on-screen keyboard (libnx <c>swkbd</c> library applet) for the
/// game's text input fields instead of the game's own in-game keyboard (<c>TextEntryMenu</c>).
/// <para>
/// In Stardew Valley 1.6.15 every text field is a <c>StardewValley.Menus.TextBox</c> (or its
/// <c>ChatTextBox</c> subclass) and every path that opens the in-game keyboard funnels through one static method,
/// <c>StardewValley.Game1.showTextEntry(TextBox)</c> (called from <c>TextBox.Update()</c> when the player selects
/// a box on gamepad controls, and from the chat key handling). The pass adds one helper type,
/// <c>StardewMAPI.Nx.Diagnostics.OskBridge</c> (no new assembly reference: <c>System.Runtime.InteropServices.Marshal</c>,
/// <c>System.Text.Encoding</c>, <c>System.String</c>, <c>System.Console</c> and <c>System.Exception</c> members are
/// already referenced by the game; the helper is AOT-compiled with the game assembly like the
/// <c>save-timing</c>/<c>fps-profile</c> helpers), with:
/// </para>
/// <list type="bullet">
/// <item><description><c>stmapi_show_keyboard</c>: a direct P/Invoke into the launcher
/// (<c>src/native/switch_osk.c</c>, library <c>"mgruntime"</c>, the same link-time resolution as
/// <c>stmapi_thread_pin</c> in SaveSerialization). All parameters are blittable (<c>IntPtr</c>/<c>int</c>/<c>uint</c>),
/// so no marshal-ilgen stubs or custom attributes are needed;</description></item>
/// <item><description><c>Show(TextBox box)</c>: returns <see langword="true"/> when the system keyboard handled the
/// field (OK or Cancel; the in-game keyboard must not open) and <see langword="false"/> when the caller should run
/// the original <c>showTextEntry</c> body (desktop host, NeXium, any native failure - the vanilla in-game keyboard
/// then opens unchanged). On OK the text is applied and submitted exactly like <c>TextEntryMenu.OnSubmit()</c>
/// (<c>box.RecieveCommandInput('\r')</c>); Cancel leaves the box text untouched;</description></item>
/// <item><description><c>ApplyResult(TextBox box, string result)</c>: writes the text into <c>TextBox.Text</c>
/// (which filters dirty words and truncates to the pixel width) or, for <c>ChatTextBox</c>, feeds
/// <c>RecieveTextInput(char)</c> per character so the chat width check truncates like the in-game keyboard, then
/// raises the normal submit path.</description></item>
/// </list>
/// <para>
/// The hook is four instructions at the entry of <c>Game1.showTextEntry</c>:
/// <c>ldarg.0; call bool OskBridge::Show(TextBox); brfalse &lt;original first instruction&gt;; ret</c>.
/// When <c>Show</c> returns false the original instructions run unchanged and create the game's
/// <c>TextEntryMenu</c>. Opt-in: <c>--switch-osk</c> (or <c>--pass switch-osk</c>); requires the launcher symbol
/// <c>stmapi_show_keyboard</c> at link time (see docs/research/switch-osk.md).
/// </para>
/// </summary>
internal sealed class SwitchOskPass : IOptInPatchPass
{
    internal const string Game1TypeName = "StardewValley.Game1";
    internal const string ShowTextEntryMethodName = "showTextEntry";
    internal const string TextBoxTypeName = "StardewValley.Menus.TextBox";
    internal const string ChatTextBoxTypeName = "StardewValley.Menus.ChatTextBox";
    internal const string HelperNamespace = "StardewMAPI.Nx.Diagnostics";
    internal const string HelperTypeName = HelperNamespace + ".OskBridge";
    internal const string ShowMethodName = "Show";
    internal const string ApplyResultMethodName = "ApplyResult";
    internal const string NativeMethodName = "stmapi_show_keyboard";

    /// <summary>Library name of the direct P/Invoke: resolved at link time from the launcher object (like <c>stmapi_thread_pin</c>).</summary>
    internal const string NativeLibraryName = GamePatchCatalog.LauncherNativeLibraryName;

    /// <summary>Native entry point in <c>src/native/switch_osk.c</c> (libnx <c>swkbdShow</c> wrapper).</summary>
    internal const string NativeEntryPoint = GamePatchCatalog.ShowKeyboardEntryPoint;

    internal const int OutCapacity = 2048;
    internal const int DefaultMaxLength = 64;
    internal const int MaxLengthCap = 500;
    internal const int NativeStatusOk = 0;
    internal const int NativeStatusCancelled = 1;
    internal const int FlagPassword = 1;
    internal const int FlagNumeric = 2;

    private const string UnavailableMessage = "switch-osk: system keyboard unavailable; using the in-game keyboard";
    private const string FailureMessagePrefix = "switch-osk: system keyboard unavailable: ";

    public GamePatchDefinition Definition { get; } = new(
        GamePatchCatalog.SwitchOskId,
        "Show the Nintendo Switch system keyboard for text input fields (opt-in)",
        "Adds a StardewMAPI.Nx.Diagnostics.OskBridge helper type (P/Invoke mgruntime::stmapi_show_keyboard -> libnx swkbdShow, plus ApplyResult(TextBox, string)) and hooks Game1.showTextEntry(TextBox): on Switch the launcher's system keyboard opens with the box's current text, TitleText header and textLimit (PasswordBox -> password mode, numbersOnly -> NumPad); OK writes the result into the box (TextBox.Text, or per-character ChatTextBox.RecieveTextInput so the chat width check truncates like the in-game keyboard) and submits it with RecieveCommandInput('\\r'); Cancel leaves the text unchanged. If the native keyboard is unavailable or fails (desktop host, NeXium), Show returns false and the original method creates the game's TextEntryMenu unchanged. Covers every field that opens the in-game keyboard (farmer/farm/favorite-thing/pet/horse/child/animal names, signs, chat, number/seed entry and options text boxes).",
        "StardewValley.Game1::showTextEntry(StardewValley.Menus.TextBox); adds StardewMAPI.Nx.Diagnostics.OskBridge (Show, ApplyResult, Utf8Alloc, Utf8Read, Free, GetMaxLength, GetFlags and the P/Invoke stmapi_show_keyboard) using StardewValley.Menus.TextBox/ChatTextBox fields and methods",
        GamePatchRisk.Medium,
        "Opt-in: selected only with --switch-osk / stage_patch.sh --switch-osk (or --pass switch-osk); never part of the default pass set. Requires the launcher symbol stmapi_show_keyboard (src/native/switch_osk.c, linked into the NRO next to main.o) and the native-stubs policy keeping library 'mgruntime' real-linked (the generated --monogame-dll policy does; a stubbed stmapi_show_keyboard would be a duplicate link symbol). Falls back to the in-game keyboard when the native call throws or returns UNAVAILABLE.");

    public GamePatchResult Execute(GamePatchExecution execution)
    {
        ArgumentNullException.ThrowIfNull(execution);
        ModuleDefinition module = execution.Module;
        if (module.GetType(HelperTypeName) is not null)
        {
            return execution.Skipped($"Already patched: '{HelperTypeName}' is already present in this assembly.");
        }

        TypeDefinition? game1 = module.GetType(Game1TypeName);
        MethodDefinition? showTextEntry = game1 is null
            ? null
            : CecilMatch.FindMethod(game1, ShowTextEntryMethodName, static method => method.IsStatic
                && !method.HasThis
                && method.ReturnType.FullName == "System.Void"
                && method.Parameters.Count == 1
                && method.Parameters[0].ParameterType.FullName == TextBoxTypeName);
        if (showTextEntry is null || !showTextEntry.HasBody)
        {
            return execution.Unsupported($"Expected '{Game1TypeName}::{ShowTextEntryMethodName}({TextBoxTypeName})' with an IL body was not found; refusing to patch.");
        }

        Mono.Collections.Generic.Collection<Instruction> instructions = showTextEntry.Body.Instructions;
        if (instructions.Count == 0 || instructions[^1].OpCode.Code != Code.Ret)
        {
            return execution.Unsupported($"{IlFormatting.MethodDisplayName(showTextEntry)} does not end with a ret; refusing to patch.");
        }

        if (instructions[0].OpCode.Code == Code.Ret)
        {
            return execution.Unsupported($"{IlFormatting.MethodDisplayName(showTextEntry)} body is a single ret; refusing to patch.");
        }

        if (HasUnsafeInsertionRole(showTextEntry, instructions[0]))
        {
            return execution.Unsupported($"{IlFormatting.MethodDisplayName(showTextEntry)} starts with an exception-handler boundary; refusing to patch.");
        }

        TypeDefinition? textBox = module.GetType(TextBoxTypeName);
        TypeDefinition? chatTextBox = module.GetType(ChatTextBoxTypeName);
        MethodDefinition? getText = FindMethod(textBox, "get_Text", "System.String", []);
        MethodDefinition? setText = FindMethod(textBox, "set_Text", "System.Void", ["System.String"]);
        MethodDefinition? getTitleText = FindMethod(textBox, "get_TitleText", "System.String", []);
        MethodDefinition? getPasswordBox = FindMethod(textBox, "get_PasswordBox", "System.Boolean", []);
        MethodDefinition? receiveCommandInput = FindMethod(textBox, "RecieveCommandInput", "System.Void", ["System.Char"]);
        FieldDefinition? textLimit = textBox?.Fields.FirstOrDefault(static field => field.Name == "textLimit" && field.FieldType.FullName == "System.Int32");
        FieldDefinition? numbersOnly = textBox?.Fields.FirstOrDefault(static field => field.Name == "numbersOnly" && field.FieldType.FullName == "System.Boolean");
        MethodDefinition? chatReceiveTextInputChar = FindMethod(chatTextBox, "RecieveTextInput", "System.Void", ["System.Char"]);
        if (textBox is null || chatTextBox is null || getText is null || setText is null || getTitleText is null || getPasswordBox is null
            || receiveCommandInput is null || textLimit is null || numbersOnly is null || chatReceiveTextInputChar is null)
        {
            return execution.Unsupported(
                $"{TextBoxTypeName}/{ChatTextBoxTypeName} members required by the system-keyboard helper were not found "
                + "(Text/TitleText/PasswordBox accessors, textLimit, numbersOnly, RecieveCommandInput(char), ChatTextBox.RecieveTextInput(char)); refusing to patch.");
        }

        // Resolve every helper dependency before editing anything.
        var refs = new OskReferences(module, textBox, chatTextBox, getText, setText, getTitleText, getPasswordBox, receiveCommandInput, textLimit, numbersOnly, chatReceiveTextInputChar);

        // Build and add the helper type (new code generated here, like the fps-profile/save-timing helpers), then
        // hook Game1.showTextEntry: if OskBridge.Show(box) handled the field (system keyboard shown), return before
        // the in-game TextEntryMenu is created; otherwise fall through to the original body unchanged.
        MethodDefinition show = EnsureHelperType(module, execution, refs);
        execution.CommitEdit(showTextEntry, "call OskBridge.Show(TextBox) at entry: return when the system keyboard handled the field, else fall through to the in-game TextEntryMenu", editor =>
        {
            IList<Instruction> live = editor.Instructions;
            Instruction originalFirst = live[0];
            live.Insert(0, Instruction.Create(OpCodes.Ldarg_0));
            live.Insert(1, Instruction.Create(OpCodes.Call, show));
            live.Insert(2, Instruction.Create(OpCodes.Brfalse, originalFirst));
            live.Insert(3, Instruction.Create(OpCodes.Ret));
            if (editor.Method.Body.MaxStackSize < 2)
            {
                editor.Method.Body.MaxStackSize = 2;
            }
        });

        execution.AddDetail(
            "Hook: Game1.showTextEntry(TextBox) now starts with 'ldarg.0; call bool StardewMAPI.Nx.Diagnostics.OskBridge::Show(TextBox); brfalse <original first instruction>; ret'. "
            + "Show returns true when the system keyboard was shown and closed (OK applies the text and calls RecieveCommandInput('\\r'); Cancel keeps the old text); both skip the in-game TextEntryMenu. "
            + "Show returns false when the native keyboard is unavailable or throws (desktop host, NeXium, applet launch failure), so the original body creates TextEntryMenu as before. "
            + "Native contract: mgruntime::stmapi_show_keyboard(initial, out, 2048, maxLength, header, flags) -> 0 OK, 1 cancelled, -1 unavailable, -2 bad input; maxLength = textLimit or "
            + DefaultMaxLength + " (capped at " + MaxLengthCap + "); flags: 1 = PasswordBox (password mode), 2 = numbersOnly (NumPad). "
            + "The first unavailable native result or exception latches s_Unavailable and logs one line starting with 'switch-osk:' to stdout (launcher log).");
        return execution.Applied(
            $"Routes text input to the Switch system keyboard: '{HelperTypeName}.{ShowMethodName}({TextBoxTypeName})' (P/Invoke {NativeLibraryName}::{NativeEntryPoint}) installed and called at the entry of '{IlFormatting.MethodDisplayName(showTextEntry)}'; falls back to the game's in-game keyboard when the native keyboard is unavailable. Opt-in.");
    }

    private static bool HasUnsafeInsertionRole(MethodDefinition method, Instruction candidate)
    {
        foreach (ExceptionHandler handler in method.Body.ExceptionHandlers)
        {
            if (ReferenceEquals(handler.HandlerStart, candidate) || ReferenceEquals(handler.FilterStart, candidate))
            {
                return true;
            }
        }

        return false;
    }

    private static MethodDefinition? FindMethod(TypeDefinition? type, string name, string returnType, string[] parameterTypes)
    {
        if (type is null)
        {
            return null;
        }

        return type.Methods.FirstOrDefault(method =>
        {
            if (method.Name != name || method.ReturnType.FullName != returnType || method.Parameters.Count != parameterTypes.Length)
            {
                return false;
            }

            for (int i = 0; i < parameterTypes.Length; i++)
            {
                if (method.Parameters[i].ParameterType.FullName != parameterTypes[i])
                {
                    return false;
                }
            }

            return true;
        });
    }

    private static ModuleReference AddModuleReference(ModuleDefinition module, string name)
    {
        var reference = new ModuleReference(name);
        module.ModuleReferences.Add(reference);
        return reference;
    }

    // ---------------------------------------------------------------------------------------------------
    // Helper type generation: StardewMAPI.Nx.Diagnostics.OskBridge
    // ---------------------------------------------------------------------------------------------------

    private sealed class OskReferences
    {
        private readonly Dictionary<string, MethodReference> _methods = new(StringComparer.Ordinal);
        private readonly Dictionary<string, FieldReference> _fields = new(StringComparer.Ordinal);

        public OskReferences(
            ModuleDefinition module,
            TypeDefinition textBox,
            TypeDefinition chatTextBox,
            MethodDefinition getText,
            MethodDefinition setText,
            MethodDefinition getTitleText,
            MethodDefinition getPasswordBox,
            MethodDefinition receiveCommandInput,
            FieldDefinition textLimit,
            FieldDefinition numbersOnly,
            MethodDefinition chatReceiveTextInputChar)
        {
            foreach (MemberReference member in module.GetMemberReferences())
            {
                switch (member)
                {
                    case MethodReference method:
                        _methods.TryAdd(MethodKey(method), method);
                        break;
                    case FieldReference field:
                        _fields.TryAdd(FieldKey(field), field);
                        break;
                }
            }

            TextBoxType = textBox;
            ChatTextBoxType = chatTextBox;
            GetText = getText;
            SetText = setText;
            GetTitleText = getTitleText;
            GetPasswordBox = getPasswordBox;
            RecieveCommandInput = receiveCommandInput;
            TextLimit = textLimit;
            NumbersOnly = numbersOnly;
            ChatRecieveTextInputChar = chatReceiveTextInputChar;

            ExceptionType = module.GetTypeReferences().FirstOrDefault(static type => type.FullName == "System.Exception")
                ?? throw new InvalidOperationException("Type reference 'System.Exception' was not found in this game assembly.");

            MarshalAllocHGlobal = RequireMethod("System.Runtime.InteropServices.Marshal::AllocHGlobal(System.Int32)");
            MarshalCopyToNative = RequireMethod("System.Runtime.InteropServices.Marshal::Copy(System.Byte[],System.Int32,System.IntPtr,System.Int32)");
            MarshalCopyFromNative = RequireMethod("System.Runtime.InteropServices.Marshal::Copy(System.IntPtr,System.Byte[],System.Int32,System.Int32)");
            MarshalWriteByte = RequireMethod("System.Runtime.InteropServices.Marshal::WriteByte(System.IntPtr,System.Int32,System.Byte)");
            MarshalReadByte = RequireMethod("System.Runtime.InteropServices.Marshal::ReadByte(System.IntPtr,System.Int32)");
            MarshalFreeHGlobal = RequireMethod("System.Runtime.InteropServices.Marshal::FreeHGlobal(System.IntPtr)");
            EncodingGetUtf8 = RequireMethod("System.Text.Encoding::get_UTF8()");
            EncodingGetBytes = RequireMethod("System.Text.Encoding::GetBytes(System.String)");
            EncodingGetString = RequireMethod("System.Text.Encoding::GetString(System.Byte[],System.Int32,System.Int32)");
            StringConcat2 = RequireMethod("System.String::Concat(System.String,System.String)");
            StringGetLength = RequireMethod("System.String::get_Length()");
            StringGetChars = RequireMethod("System.String::get_Chars(System.Int32)");
            ConsoleWriteLine = RequireMethod("System.Console::WriteLine(System.String)");
            ExceptionGetMessage = RequireMethod("System.Exception::get_Message()");
            IntPtrZero = _fields.TryGetValue("System.IntPtr::Zero", out FieldReference? zero)
                ? zero
                : throw new InvalidOperationException("Field reference 'System.IntPtr::Zero' was not found in this game assembly.");
        }

        public TypeReference ExceptionType { get; }

        public TypeDefinition TextBoxType { get; }

        public TypeDefinition ChatTextBoxType { get; }

        public MethodReference GetText { get; }

        public MethodReference SetText { get; }

        public MethodReference GetTitleText { get; }

        public MethodReference GetPasswordBox { get; }

        public MethodReference RecieveCommandInput { get; }

        public FieldReference TextLimit { get; }

        public FieldReference NumbersOnly { get; }

        public MethodReference ChatRecieveTextInputChar { get; }

        public MethodReference MarshalAllocHGlobal { get; }

        public MethodReference MarshalCopyToNative { get; }

        public MethodReference MarshalCopyFromNative { get; }

        public MethodReference MarshalWriteByte { get; }

        public MethodReference MarshalReadByte { get; }

        public MethodReference MarshalFreeHGlobal { get; }

        public MethodReference EncodingGetUtf8 { get; }

        public MethodReference EncodingGetBytes { get; }

        public MethodReference EncodingGetString { get; }

        public MethodReference StringConcat2 { get; }

        public MethodReference StringGetLength { get; }

        public MethodReference StringGetChars { get; }

        public MethodReference ConsoleWriteLine { get; }

        public MethodReference ExceptionGetMessage { get; }

        public FieldReference IntPtrZero { get; }

        private static string MethodKey(MethodReference method) =>
            $"{method.DeclaringType.FullName}::{method.Name}({string.Join(",", method.Parameters.Select(static parameter => parameter.ParameterType.FullName))})";

        private static string FieldKey(FieldReference field) => $"{field.DeclaringType.FullName}::{field.Name}";

        private MethodReference RequireMethod(string key) =>
            _methods.TryGetValue(key, out MethodReference? method)
                ? method
                : throw new InvalidOperationException($"Required method reference '{key}' was not found in this game assembly.");
    }

    private static MethodDefinition EnsureHelperType(ModuleDefinition module, GamePatchExecution execution, OskReferences refs)
    {
        TypeSystem ts = module.TypeSystem;
        var helperType = new TypeDefinition(
            HelperNamespace,
            "OskBridge",
            TypeAttributes.Public | TypeAttributes.Abstract | TypeAttributes.Sealed | TypeAttributes.BeforeFieldInit,
            ts.Object);
        module.Types.Add(helperType);

        var unavailable = new FieldDefinition("s_Unavailable", FieldAttributes.Private | FieldAttributes.Static, ts.Boolean);
        var busy = new FieldDefinition("s_Busy", FieldAttributes.Private | FieldAttributes.Static, ts.Boolean);
        helperType.Fields.Add(unavailable);
        helperType.Fields.Add(busy);

        // [DllImport("mgruntime", EntryPoint = "stmapi_show_keyboard", ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
        // private static extern int stmapi_show_keyboard(IntPtr initialUtf8, IntPtr outUtf8, int outCapacity, int maxLength, IntPtr headerUtf8, uint flags);
        ModuleReference nativeLibrary = module.ModuleReferences.FirstOrDefault(static reference => reference.Name == NativeLibraryName)
            ?? AddModuleReference(module, NativeLibraryName);
        var native = new MethodDefinition(
            NativeMethodName,
            MethodAttributes.Private | MethodAttributes.Static | MethodAttributes.PInvokeImpl | MethodAttributes.HideBySig,
            ts.Int32)
        {
            ImplAttributes = MethodImplAttributes.PreserveSig,
            PInvokeInfo = new PInvokeInfo(PInvokeAttributes.NoMangle | PInvokeAttributes.CallConvCdecl, NativeEntryPoint, nativeLibrary),
        };
        native.Parameters.Add(new ParameterDefinition("initialUtf8", ParameterAttributes.None, ts.IntPtr));
        native.Parameters.Add(new ParameterDefinition("outUtf8", ParameterAttributes.None, ts.IntPtr));
        native.Parameters.Add(new ParameterDefinition("outCapacity", ParameterAttributes.None, ts.Int32));
        native.Parameters.Add(new ParameterDefinition("maxLength", ParameterAttributes.None, ts.Int32));
        native.Parameters.Add(new ParameterDefinition("headerUtf8", ParameterAttributes.None, ts.IntPtr));
        native.Parameters.Add(new ParameterDefinition("flags", ParameterAttributes.None, ts.UInt32));
        helperType.Methods.Add(native);

        MethodDefinition utf8Alloc = AddStaticMethod(execution, helperType, "Utf8Alloc", ts.IntPtr, MethodAttributes.Private, ("value", ts.String));
        EmitUtf8Alloc(utf8Alloc, module, refs);
        CommitHelperMethod(execution, helperType, utf8Alloc);
        MethodDefinition utf8Read = AddStaticMethod(execution, helperType, "Utf8Read", ts.String, MethodAttributes.Private, ("buffer", ts.IntPtr));
        EmitUtf8Read(utf8Read, refs);
        CommitHelperMethod(execution, helperType, utf8Read);
        MethodDefinition getMaxLength = AddStaticMethod(execution, helperType, "GetMaxLength", ts.Int32, MethodAttributes.Private, ("box", refs.TextBoxType));
        EmitGetMaxLength(getMaxLength, module, refs);
        CommitHelperMethod(execution, helperType, getMaxLength);
        MethodDefinition getFlags = AddStaticMethod(execution, helperType, "GetFlags", ts.Int32, MethodAttributes.Private, ("box", refs.TextBoxType));
        EmitGetFlags(getFlags, refs);
        CommitHelperMethod(execution, helperType, getFlags);
        MethodDefinition free = AddStaticMethod(execution, helperType, "Free", ts.Void, MethodAttributes.Private, ("buffer", ts.IntPtr));
        EmitFree(free, refs);
        CommitHelperMethod(execution, helperType, free);
        MethodDefinition applyResult = AddStaticMethod(execution, helperType, ApplyResultMethodName, ts.Void, MethodAttributes.Public, ("box", refs.TextBoxType), ("result", ts.String));
        EmitApplyResult(applyResult, module, refs);
        CommitHelperMethod(execution, helperType, applyResult);

        var show = AddStaticMethod(execution, helperType, ShowMethodName, ts.Boolean, MethodAttributes.Public, ("box", refs.TextBoxType));
        EmitShow(show, module, refs, native, utf8Alloc, utf8Read, getMaxLength, getFlags, free, applyResult, unavailable, busy);
        CommitHelperMethod(execution, helperType, show);
        return show;
    }

    private static MethodDefinition AddStaticMethod(GamePatchExecution execution, TypeDefinition type, string name, TypeReference returnType, MethodAttributes visibility, params (string Name, TypeReference Type)[] parameters)
    {
        var method = new MethodDefinition(name, visibility | MethodAttributes.Static | MethodAttributes.HideBySig, returnType);
        method.Body = new MethodBody(method) { InitLocals = true, MaxStackSize = 8 };
        foreach ((string parameterName, TypeReference parameterType) in parameters)
        {
            method.Parameters.Add(new ParameterDefinition(parameterName, ParameterAttributes.None, parameterType));
        }

        // Attach before emission so emitters can use method.Module; CommitMethodAddition verifies the
        // completed body (and records the addition for final output verification) once emission finishes.
        type.Methods.Add(method);
        return method;
    }

    private static void CommitHelperMethod(GamePatchExecution execution, TypeDefinition type, MethodDefinition method)
    {
        execution.CommitMethodAddition(type, method, $"add generated helper method {type.FullName}::{method.Name}");
    }

    // private static IntPtr Utf8Alloc(string value)
    private static void EmitUtf8Alloc(MethodDefinition method, ModuleDefinition module, OskReferences refs)
    {
        TypeSystem ts = module.TypeSystem;
        ILProcessor il = method.Body.GetILProcessor();
        var bytes = new VariableDefinition(new ArrayType(ts.Byte));
        var length = new VariableDefinition(ts.Int32);
        var buffer = new VariableDefinition(ts.IntPtr);
        method.Body.Variables.Add(bytes);
        method.Body.Variables.Add(length);
        method.Body.Variables.Add(buffer);

        Instruction nonNull = Instruction.Create(OpCodes.Call, refs.EncodingGetUtf8);
        Instruction nonEmpty = Instruction.Create(OpCodes.Ldloc, length);
        Instruction allocate = Instruction.Create(OpCodes.Ldloc, length);

        // if (value == null) return IntPtr.Zero;
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Brtrue, nonNull);
        il.Emit(OpCodes.Ldsfld, refs.IntPtrZero);
        il.Emit(OpCodes.Ret);

        // byte[] bytes = Encoding.UTF8.GetBytes(value); int length = bytes.Length;
        il.Append(nonNull);
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Callvirt, refs.EncodingGetBytes);
        il.Emit(OpCodes.Stloc, bytes);
        il.Emit(OpCodes.Ldloc, bytes);
        il.Emit(OpCodes.Ldlen);
        il.Emit(OpCodes.Conv_I4);
        il.Emit(OpCodes.Stloc, length);

        // if (length == 0) return IntPtr.Zero;
        il.Append(nonEmpty);
        il.Emit(OpCodes.Brtrue, allocate);
        il.Emit(OpCodes.Ldsfld, refs.IntPtrZero);
        il.Emit(OpCodes.Ret);

        // IntPtr buffer = Marshal.AllocHGlobal(length + 1);
        // Marshal.Copy(bytes, 0, buffer, length); Marshal.WriteByte(buffer, length, 0); return buffer;
        il.Append(allocate);
        il.Emit(OpCodes.Ldc_I4_1);
        il.Emit(OpCodes.Add);
        il.Emit(OpCodes.Call, refs.MarshalAllocHGlobal);
        il.Emit(OpCodes.Stloc, buffer);
        il.Emit(OpCodes.Ldloc, bytes);
        il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Ldloc, buffer);
        il.Emit(OpCodes.Ldloc, length);
        il.Emit(OpCodes.Call, refs.MarshalCopyToNative);
        il.Emit(OpCodes.Ldloc, buffer);
        il.Emit(OpCodes.Ldloc, length);
        il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Call, refs.MarshalWriteByte);
        il.Emit(OpCodes.Ldloc, buffer);
        il.Emit(OpCodes.Ret);
        method.Body.MaxStackSize = 4;
    }

    // private static string Utf8Read(IntPtr buffer)
    private static void EmitUtf8Read(MethodDefinition method, OskReferences refs)
    {
        TypeSystem ts = method.Module.TypeSystem;
        ILProcessor il = method.Body.GetILProcessor();
        var length = new VariableDefinition(ts.Int32);
        var bytes = new VariableDefinition(new ArrayType(ts.Byte));
        method.Body.Variables.Add(length);
        method.Body.Variables.Add(bytes);

        Instruction loop = Instruction.Create(OpCodes.Ldarg_0);
        Instruction condition = Instruction.Create(OpCodes.Ldloc, length);
        Instruction done = Instruction.Create(OpCodes.Ldloc, length);

        // int length = 0; while (length < OutCapacity - 1 && Marshal.ReadByte(buffer, length) != 0) length++;
        il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Stloc, length);
        il.Emit(OpCodes.Br, condition);

        il.Append(loop);
        il.Emit(OpCodes.Ldloc, length);
        il.Emit(OpCodes.Call, refs.MarshalReadByte);
        il.Emit(OpCodes.Brfalse, done);
        il.Emit(OpCodes.Ldloc, length);
        il.Emit(OpCodes.Ldc_I4_1);
        il.Emit(OpCodes.Add);
        il.Emit(OpCodes.Stloc, length);

        il.Append(condition);
        il.Emit(OpCodes.Ldc_I4, OutCapacity - 1);
        il.Emit(OpCodes.Blt, loop);

        // byte[] bytes = new byte[length]; Marshal.Copy(buffer, bytes, 0, length);
        // return Encoding.UTF8.GetString(bytes, 0, length);
        il.Append(done);
        il.Emit(OpCodes.Newarr, ts.Byte);
        il.Emit(OpCodes.Stloc, bytes);
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldloc, bytes);
        il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Ldloc, length);
        il.Emit(OpCodes.Call, refs.MarshalCopyFromNative);
        il.Emit(OpCodes.Call, refs.EncodingGetUtf8);
        il.Emit(OpCodes.Ldloc, bytes);
        il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Ldloc, length);
        il.Emit(OpCodes.Callvirt, refs.EncodingGetString);
        il.Emit(OpCodes.Ret);
        method.Body.MaxStackSize = 4;
    }

    // private static int GetMaxLength(TextBox box)
    private static void EmitGetMaxLength(MethodDefinition method, ModuleDefinition module, OskReferences refs)
    {
        ILProcessor il = method.Body.GetILProcessor();
        var limit = new VariableDefinition(module.TypeSystem.Int32);
        method.Body.Variables.Add(limit);

        Instruction useDefault = Instruction.Create(OpCodes.Ldc_I4, DefaultMaxLength);
        Instruction useCap = Instruction.Create(OpCodes.Ldc_I4, MaxLengthCap);

        // int limit = box.textLimit;
        // if (limit <= 0) return DefaultMaxLength; if (limit > MaxLengthCap) return MaxLengthCap; return limit;
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldfld, refs.TextLimit);
        il.Emit(OpCodes.Stloc, limit);
        il.Emit(OpCodes.Ldloc, limit);
        il.Emit(OpCodes.Ldc_I4_1);
        il.Emit(OpCodes.Blt, useDefault);
        il.Emit(OpCodes.Ldloc, limit);
        il.Emit(OpCodes.Ldc_I4, MaxLengthCap);
        il.Emit(OpCodes.Bgt, useCap);
        il.Emit(OpCodes.Ldloc, limit);
        il.Emit(OpCodes.Ret);

        il.Append(useDefault);
        il.Emit(OpCodes.Ret);
        il.Append(useCap);
        il.Emit(OpCodes.Ret);
        method.Body.MaxStackSize = 2;
    }

    // private static int GetFlags(TextBox box)
    private static void EmitGetFlags(MethodDefinition method, OskReferences refs)
    {
        ILProcessor il = method.Body.GetILProcessor();
        var flags = new VariableDefinition(method.Module.TypeSystem.Int32);
        method.Body.Variables.Add(flags);

        Instruction afterPassword = Instruction.Create(OpCodes.Ldarg_0);
        Instruction afterNumeric = Instruction.Create(OpCodes.Ldloc, flags);

        // int flags = 0; if (box.PasswordBox) flags |= FlagPassword; if (box.numbersOnly) flags |= FlagNumeric; return flags;
        il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Stloc, flags);
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Call, refs.GetPasswordBox);
        il.Emit(OpCodes.Brfalse, afterPassword);
        il.Emit(OpCodes.Ldloc, flags);
        il.Emit(OpCodes.Ldc_I4, FlagPassword);
        il.Emit(OpCodes.Or);
        il.Emit(OpCodes.Stloc, flags);

        il.Append(afterPassword);
        il.Emit(OpCodes.Ldfld, refs.NumbersOnly);
        il.Emit(OpCodes.Brfalse, afterNumeric);
        il.Emit(OpCodes.Ldloc, flags);
        il.Emit(OpCodes.Ldc_I4, FlagNumeric);
        il.Emit(OpCodes.Or);
        il.Emit(OpCodes.Stloc, flags);

        il.Append(afterNumeric);
        il.Emit(OpCodes.Ret);
        method.Body.MaxStackSize = 2;
    }

    // private static void Free(IntPtr buffer)
    private static void EmitFree(MethodDefinition method, OskReferences refs)
    {
        ILProcessor il = method.Body.GetILProcessor();
        Instruction done = Instruction.Create(OpCodes.Ret);

        // if (buffer != IntPtr.Zero) Marshal.FreeHGlobal(buffer);
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Brfalse, done);
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Call, refs.MarshalFreeHGlobal);
        il.Append(done);
        method.Body.MaxStackSize = 1;
    }

    // public static void ApplyResult(TextBox box, string result)
    private static void EmitApplyResult(MethodDefinition method, ModuleDefinition module, OskReferences refs)
    {
        TypeSystem ts = module.TypeSystem;
        ILProcessor il = method.Body.GetILProcessor();
        var text = new VariableDefinition(ts.String);
        var index = new VariableDefinition(ts.Int32);
        var chat = new VariableDefinition(refs.ChatTextBoxType);
        method.Body.Variables.Add(text);
        method.Body.Variables.Add(index);
        method.Body.Variables.Add(chat);

        Instruction hasBox = Instruction.Create(OpCodes.Ldarg_1);
        Instruction nonNullResult = Instruction.Create(OpCodes.Ldarg_1);
        Instruction haveText = Instruction.Create(OpCodes.Ldarg_0);
        Instruction plain = Instruction.Create(OpCodes.Ldarg_0);
        Instruction condition = Instruction.Create(OpCodes.Ldloc, index);
        Instruction loop = Instruction.Create(OpCodes.Ldloc, chat);
        Instruction submit = Instruction.Create(OpCodes.Ldarg_0);

        // if (box == null) return;
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Brtrue, hasBox);
        il.Emit(OpCodes.Ret);

        // string text = result ?? "";
        il.Append(hasBox);
        il.Emit(OpCodes.Brtrue, nonNullResult);
        il.Emit(OpCodes.Ldstr, string.Empty);
        il.Emit(OpCodes.Stloc, text);
        il.Emit(OpCodes.Br, haveText);

        il.Append(nonNullResult);
        il.Emit(OpCodes.Stloc, text);

        // if (box is ChatTextBox chat) { for (int i = 0; i < text.Length; i++) chat.RecieveTextInput(text[i]); }
        il.Append(haveText);
        il.Emit(OpCodes.Isinst, refs.ChatTextBoxType);
        il.Emit(OpCodes.Stloc, chat);
        il.Emit(OpCodes.Ldloc, chat);
        il.Emit(OpCodes.Brfalse, plain);
        il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Stloc, index);
        il.Emit(OpCodes.Br, condition);

        il.Append(loop);
        il.Emit(OpCodes.Ldloc, text);
        il.Emit(OpCodes.Ldloc, index);
        il.Emit(OpCodes.Callvirt, refs.StringGetChars);
        il.Emit(OpCodes.Callvirt, refs.ChatRecieveTextInputChar);
        il.Emit(OpCodes.Ldloc, index);
        il.Emit(OpCodes.Ldc_I4_1);
        il.Emit(OpCodes.Add);
        il.Emit(OpCodes.Stloc, index);

        il.Append(condition);
        il.Emit(OpCodes.Ldloc, text);
        il.Emit(OpCodes.Callvirt, refs.StringGetLength);
        il.Emit(OpCodes.Blt, loop);
        il.Emit(OpCodes.Br, submit);

        // else box.Text = text;
        il.Append(plain);
        il.Emit(OpCodes.Ldloc, text);
        il.Emit(OpCodes.Callvirt, refs.SetText);

        // box.RecieveCommandInput('\r');
        il.Append(submit);
        il.Emit(OpCodes.Ldc_I4_S, (sbyte)'\r');
        il.Emit(OpCodes.Callvirt, refs.RecieveCommandInput);
        il.Emit(OpCodes.Ret);
        method.Body.MaxStackSize = 4;
    }

    // public static bool Show(TextBox box)
    private static void EmitShow(
        MethodDefinition method,
        ModuleDefinition module,
        OskReferences refs,
        MethodDefinition native,
        MethodDefinition utf8Alloc,
        MethodDefinition utf8Read,
        MethodDefinition getMaxLength,
        MethodDefinition getFlags,
        MethodDefinition free,
        MethodDefinition applyResult,
        FieldDefinition unavailable,
        FieldDefinition busy)
    {
        TypeSystem ts = module.TypeSystem;
        ILProcessor il = method.Body.GetILProcessor();
        var handled = new VariableDefinition(ts.Boolean);
        var initial = new VariableDefinition(ts.IntPtr);
        var header = new VariableDefinition(ts.IntPtr);
        var outBuffer = new VariableDefinition(ts.IntPtr);
        var status = new VariableDefinition(ts.Int32);
        var exception = new VariableDefinition(refs.ExceptionType);
        method.Body.Variables.Add(handled);
        method.Body.Variables.Add(initial);
        method.Body.Variables.Add(header);
        method.Body.Variables.Add(outBuffer);
        method.Body.Variables.Add(status);
        method.Body.Variables.Add(exception);

        Instruction hasBox = Instruction.Create(OpCodes.Ldsfld, unavailable);
        Instruction returnFalse = Instruction.Create(OpCodes.Ldc_I4_0);
        Instruction go = Instruction.Create(OpCodes.Ldc_I4_1);
        Instruction tryStart = Instruction.Create(OpCodes.Ldarg_0);
        Instruction notOk = Instruction.Create(OpCodes.Ldloc, status);
        Instruction failed = Instruction.Create(OpCodes.Ldc_I4_1);
        Instruction handlerStart = Instruction.Create(OpCodes.Stloc, exception);
        Instruction afterTry = Instruction.Create(OpCodes.Ldloc, initial);

        // if (box == null || s_Unavailable || s_Busy) return false;
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Brtrue, hasBox);
        il.Emit(OpCodes.Br, returnFalse);
        il.Append(hasBox);
        il.Emit(OpCodes.Brtrue, returnFalse);
        il.Emit(OpCodes.Ldsfld, busy);
        il.Emit(OpCodes.Brfalse, go);
        il.Append(returnFalse);
        il.Emit(OpCodes.Ret);

        // s_Busy = true; bool handled = false; IntPtr initial = header = outBuffer = IntPtr.Zero;
        il.Append(go);
        il.Emit(OpCodes.Stsfld, busy);
        il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Stloc, handled);
        il.Emit(OpCodes.Ldsfld, refs.IntPtrZero);
        il.Emit(OpCodes.Stloc, initial);
        il.Emit(OpCodes.Ldsfld, refs.IntPtrZero);
        il.Emit(OpCodes.Stloc, header);
        il.Emit(OpCodes.Ldsfld, refs.IntPtrZero);
        il.Emit(OpCodes.Stloc, outBuffer);

        // try { ... } catch (Exception ex) { ... }
        //   initial  = Utf8Alloc(box.Text);
        //   header   = Utf8Alloc(box.TitleText);
        //   outBuffer = Marshal.AllocHGlobal(OutCapacity);
        //   int status = NativeShowKeyboard(initial, outBuffer, OutCapacity, GetMaxLength(box), header, (uint)GetFlags(box));
        //   if (status == 0) { ApplyResult(box, Utf8Read(outBuffer)); handled = true; }
        //   else if (status == 1) { handled = true; }
        //   else { s_Unavailable = true; Console.WriteLine(UnavailableMessage); }
        il.Append(tryStart);
        il.Emit(OpCodes.Callvirt, refs.GetText);
        il.Emit(OpCodes.Call, utf8Alloc);
        il.Emit(OpCodes.Stloc, initial);
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Callvirt, refs.GetTitleText);
        il.Emit(OpCodes.Call, utf8Alloc);
        il.Emit(OpCodes.Stloc, header);
        il.Emit(OpCodes.Ldc_I4, OutCapacity);
        il.Emit(OpCodes.Call, refs.MarshalAllocHGlobal);
        il.Emit(OpCodes.Stloc, outBuffer);

        il.Emit(OpCodes.Ldloc, initial);
        il.Emit(OpCodes.Ldloc, outBuffer);
        il.Emit(OpCodes.Ldc_I4, OutCapacity);
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Call, getMaxLength);
        il.Emit(OpCodes.Ldloc, header);
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Call, getFlags);
        il.Emit(OpCodes.Call, native);
        il.Emit(OpCodes.Stloc, status);

        il.Emit(OpCodes.Ldloc, status);
        il.Emit(OpCodes.Brtrue, notOk);

        // status == OK
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldloc, outBuffer);
        il.Emit(OpCodes.Call, utf8Read);
        il.Emit(OpCodes.Call, applyResult);
        il.Emit(OpCodes.Ldc_I4_1);
        il.Emit(OpCodes.Stloc, handled);
        il.Emit(OpCodes.Leave, afterTry);

        // status != OK
        il.Append(notOk);
        il.Emit(OpCodes.Ldc_I4, NativeStatusCancelled);
        il.Emit(OpCodes.Bne_Un, failed);
        il.Emit(OpCodes.Ldc_I4_1);
        il.Emit(OpCodes.Stloc, handled);
        il.Emit(OpCodes.Leave, afterTry);

        il.Append(failed);
        il.Emit(OpCodes.Stsfld, unavailable);
        il.Emit(OpCodes.Ldstr, UnavailableMessage);
        il.Emit(OpCodes.Call, refs.ConsoleWriteLine);
        il.Emit(OpCodes.Leave, afterTry);

        // catch (Exception ex) { s_Unavailable = true; Console.WriteLine(FailureMessagePrefix + ex.Message); }
        il.Append(handlerStart);
        il.Emit(OpCodes.Ldc_I4_1);
        il.Emit(OpCodes.Stsfld, unavailable);
        il.Emit(OpCodes.Ldstr, FailureMessagePrefix);
        il.Emit(OpCodes.Ldloc, exception);
        il.Emit(OpCodes.Callvirt, refs.ExceptionGetMessage);
        il.Emit(OpCodes.Call, refs.StringConcat2);
        il.Emit(OpCodes.Call, refs.ConsoleWriteLine);
        il.Emit(OpCodes.Leave, afterTry);

        // Free(initial); Free(header); Free(outBuffer); s_Busy = false; return handled;
        il.Append(afterTry);
        il.Emit(OpCodes.Call, free);
        il.Emit(OpCodes.Ldloc, header);
        il.Emit(OpCodes.Call, free);
        il.Emit(OpCodes.Ldloc, outBuffer);
        il.Emit(OpCodes.Call, free);
        il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Stsfld, busy);
        il.Emit(OpCodes.Ldloc, handled);
        il.Emit(OpCodes.Ret);

        method.Body.ExceptionHandlers.Add(new ExceptionHandler(ExceptionHandlerType.Catch)
        {
            CatchType = refs.ExceptionType,
            TryStart = tryStart,
            TryEnd = handlerStart,
            HandlerStart = handlerStart,
            HandlerEnd = afterTry,
        });
        method.Body.MaxStackSize = 8;
    }
}
