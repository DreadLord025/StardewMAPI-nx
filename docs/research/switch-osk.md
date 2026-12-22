# Nintendo Switch system on-screen keyboard for Stardew Valley text input fields (`switch-osk` pass + `stmapi_show_keyboard`)

Date: 2026-12-22
Author: research/implementation subagent (Tier C), branch `work/switch-osk` (from main `02af8b6`)
Scope: Stardew Valley 1.6.15.24356 text input on the Switch build (Mono AOT, no JIT, MonoGame
mgruntime + SDL2, libnx). The game's own in-game keyboard (`StardewValley.Menus.TextEntryMenu`) opens for
text fields today; this work routes every field that opens it to the Nintendo Switch system keyboard (libnx
`swkbd` library applet) through the native launcher.
Status: research + native helper (`src/native/switch_osk.c/.h`) + opt-in GamePatcher pass `switch-osk`
(`StardewMAPI.Nx.Diagnostics.OskBridge`) + CLI/stage_patch wiring + tests **implemented and verified on the
host** (GamePatcher 186/186 tests, real 1.6.15 DLL apply/verify, native compile checks in local devkitA64
gcc 16.1.0 and the pinned toolchain image gcc 15.2.0). **Not done here:** full AOT/link/NRO/NSP build and
real-hardware/NeXium run (the coordinator builds and tests on device; steps in §8).

---

## 0. TL;DR

* In 1.6.15 every text field is a `StardewValley.Menus.TextBox` (or its subclass `ChatTextBox`) and **every
  path that opens the in-game keyboard funnels through one static method**,
  `StardewValley.Game1.showTextEntry(TextBox)` — called from `TextBox.Update()` (gamepad controls only) and
  from the chat key handling (`Game1.Update`: `showTextEntry(chatBox.chatBox)`). `showTextEntry` only does
  `textEntry = new TextEntryMenu(text_box)`.
* `TextEntryMenu` is the in-game keyboard: letters write directly into the `TextBox` through
  `RecieveTextInput`; its OK button (`OnSubmit`) calls `_target.RecieveCommandInput('\r')` then `Close()` ->
  `Game1.closeTextEntry()`; B/Delete closes without submitting.
* The bridge is a **4-instruction hook at the entry of `Game1.showTextEntry`**:
  `ldarg.0; call bool StardewMAPI.Nx.Diagnostics.OskBridge::Show(TextBox); brfalse <original first
  instruction>; ret`. `Show` returns `true` when the system keyboard handled the field (OK or Cancel) and
  `false` when the caller should run the original body (in-game `TextEntryMenu`) — i.e. desktop host,
  NeXium or any native failure falls back to the vanilla in-game keyboard unchanged.
* `OskBridge` (injected into `Stardew Valley.dll` as one new type, no new assembly reference, like the
  `save-timing`/`fps-profile` helpers) P/Invokes `mgruntime::stmapi_show_keyboard` — the same link-time
  direct-P/Invoke mechanism as `stmapi_thread_pin` in SaveSerialization. `src/native/switch_osk.c` (new
  launcher source, added to `LAUNCHER_SOURCES`) wraps libnx `swkbdShow` (UTF-8 in/out).
* OK: result is written into the box (`TextBox.Text` setter, which filters dirty words and truncates to the
  pixel width; for `ChatTextBox` the characters are fed one-by-one into `RecieveTextInput(char)` so the chat
  width check truncates like the in-game keyboard) and submitted with `box.RecieveCommandInput('\r')` —
  the exact sequence of `TextEntryMenu.OnSubmit()`. Cancel: the box keeps its previous text and nothing is
  submitted. No `TextEntryMenu` is created, so the two keyboards never appear together; `TextBox._showKeyboard`
  is cleared by `TextBox.Update()` right after the call, so there is no re-open loop.
* Opt-in everywhere: `GamePatcher` pass id `switch-osk` (`--switch-osk` or `--pass switch-osk`),
  `stage_patch.sh --switch-osk` (recorded as `switchOsk` in `patch.json`), never in the default pass set.

---

## 1. Stardew Valley 1.6.15 text input flow (decompiled evidence)

Source: `ilspycmd` decompilation of the desktop `Stardew Valley.dll` 1.6.15.24356 (scratch copy at
`%TEMP%\opencode\osk-research\sv`; desktop and Switch builds share the same managed 1.6.15 code).

### 1.1 The choke point: `Game1.showTextEntry(TextBox)`

```csharp
public static void showTextEntry(TextBox text_box)   // IL: 8 instructions, no branches/EH
{
    timerUntilMouseFade = 0;
    PushUIMode();
    textEntry = new TextEntryMenu(text_box);
    PopUIMode();
}

public static void closeTextEntry()
{
    if (textEntry != null) textEntry = null;
    if (activeClickableMenu != null && options.SnappyMenus) { ...snapCursorToCurrentSnappedComponent(); }
}
```

Decompiled IL of the unpatched method (Cecil):

```text
IL_0000: ldc.i4.0
IL_0001: stsfld int32 StardewValley.Game1::timerUntilMouseFade
IL_0006: call void StardewValley.Game1::PushUIMode()
IL_000B: ldarg.0
IL_000C: newobj void StardewValley.Menus.TextEntryMenu::.ctor(StardewValley.Menus.TextBox)
IL_0011: call void StardewValley.Game1::set_textEntry(StardewValley.Menus.TextEntryMenu)
IL_0016: call void StardewValley.Game1::PopUIMode()
IL_001B: ret
```

There are exactly **two** callers of `showTextEntry` in the whole assembly (grep over all 948 decompiled
types):

1. `StardewValley.Menus.TextBox::Update()`:

   ```csharp
   Point value = new Point(Game1.getMouseX(), Game1.getMouseY());     // virtual cursor under gamepadControls
   if (new Rectangle(X, Y, Width, Height).Contains(value)) Selected = true; else Selected = false;
   if (_showKeyboard)                                                // set when Selected flips false -> true
   {
       if (Game1.options.gamepadControls && !Game1.lastCursorMotionWasMouse)
           Game1.showTextEntry(this);
       _showKeyboard = false;
   }
   ```

   `Selected = true` also does `Game1.keyboardDispatcher.Subscriber = this; _showKeyboard = true;`
   (`Selected = false` cancels a Steam helper keyboard if any and unsubscribes). Because `_showKeyboard` is
   only set on a `Selected` false->true transition and is cleared right after `showTextEntry`, the system
   keyboard cannot loop even if a stale A press leaks into the next frame (see §9).
2. `Game1.Update` chat handling (~line 12458): with `IsChatting` and `chatBox.isActive()` (its `chatBox.Selected`),
   pressing A calls `showTextEntry(chatBox.chatBox)` when `textEntry == null`.

`Game1.updateTextEntry(GameTime)` and the `textEntry != null` branches in `Game1.Update` only run while a
`TextEntryMenu` exists; when `OskBridge.Show` handles the field no `TextEntryMenu` is created and those paths
stay idle. `Game1.activeClickableMenu` setter calls `closeTextEntry()` only `if (textEntry != null)`.

### 1.2 `TextEntryMenu` (the in-game keyboard)

`TextEntryMenu : IClickableMenu` (672x352 panel, 3 letter maps: digits/qwerty/symbols). Relevant behaviour:

* `ShowKeyboard(index)` swaps the letter map; `OnLetter(letter)` -> `_target.RecieveTextInput(letter[0])`;
  `OnSpaceBar()` -> `_target.RecieveTextInput(' ')`; `OnBackSpace()` -> `_target.RecieveCommandInput('\b')`.
* `OnSubmit()` (OK button, Start button): **`_target.RecieveCommandInput('\r'); Close();`**
* `Close()`: `Game1.playSound("bigDeSelect"); Game1.closeTextEntry();`
* Gamepad: `Y` space, `X` backspace, `B` `Close()` (cancel, no submit), `Start` `OnSubmit()`; `receiveKeyPress(Keys.Delete)` closes.
* `update(time)`: closes when `_target == null || !_target.Selected`.

### 1.3 `TextBox` / `ChatTextBox`

`StardewValley.Menus.TextBox` fields/members used by the helper (all public):

| Member | Behaviour |
| --- | --- |
| `string Text { get; set; }` | setter: `null` -> `""`; non-empty -> `Utility.FilterDirtyWordsIfStrictPlatform`, then if `limitWidth` and `_font.MeasureString(_text).X > Width - 21` truncates one char at a time (`Text = _text.Substring(0, _text.Length - 1)`) until it fits. |
| `string TitleText { get; set; }` | "Displayed as the title for virtual keyboards." Only `ChatBox` sets it (`"Chat"`); null elsewhere. |
| `bool PasswordBox { get; set; }` | password masking (not set anywhere in game code; supported by the bridge anyway). |
| `bool numbersOnly` | `RecieveTextInput(char)` only accepts digits; `RecieveTextInput(string)` requires `int.TryParse`. Set by `NumberSelectionMenu` and `AdvancedGameOptions` random seed (with `textLimit = 9`). |
| `int textLimit` | default `-1` (no limit); `TitleTextInputMenu` (signs) sets 60, `NumberSelectionMenu` sets digits-of-max, seed sets 9. |
| `bool limitWidth` | default `true`; `TitleTextInputMenu` sets `false`. |
| `RecieveTextInput(char)`, `RecieveTextInput(string)`, `RecieveCommandInput(char)` | `'\r'` -> `OnEnterPressed?.Invoke(this)`; `'\t'` -> `OnTabPressed`; `'\b'` -> `OnBackspacePressed` or removes last char. All check `if (!Selected) return;`. |

`StardewValley.Menus.ChatTextBox : TextBox` overrides the input methods to fill its own `finalText` list
(`ChatSnippet`s) instead of `Text`; it never uses the base `Text` for display. `RecieveTextInput(string)`
appends the **whole** string only if `currentWidth + ChatBox.messageFont(lang).MeasureString(text).X < Width - 16`,
otherwise it drops it; `RecieveTextInput(char)` calls `RecieveTextInput(char.ToString())`, so per-character
feeding truncates at the chat box width (same as the in-game keyboard, which sends one char at a time).
`ChatBox.textBoxEnter(TextBox)` reads `finalText`, sends the message/command, resets and calls `clickAway()`.

### 1.4 Every `TextBox` in the game (coverage)

`new TextBox(...)` / `new ChatTextBox(...)` / `new OptionsTextEntry(...)` sites found in 1.6.15 and what an
OK submit does:

| Screen / field | Type / construction | Opened via `showTextEntry` | On `RecieveCommandInput('\r')` | How the text is consumed |
| --- | --- | --- | --- | --- |
| Character creation: farmer name, farm name, favourite thing (`CharacterCustomization` nameBox / farmnameBox / favThingBox) | `TextBox` + `SelectMe()` | yes (click/A on the box -> `Update()`) | no `OnEnterPressed` handler (no-op) | `Text` read when the menu's OK is pressed (`Game1.player.Name = nameBox.Text.Trim()`, farmName, favoriteThing) -> **set `Text` only** |
| Pet name (intro event, `PetLicense`, `Event`), horse name (`Horse`), baby name (`BirthingEvent`, `PlayerCoupleBirthingEvent`), hatched animal (`QuestionEvent`) | `NamingMenu` with default/random name, `textLimit = -1`, `minLength = 1` | yes | `textBoxEnter`: if `Text.Length >= minLength` -> `doneNaming(FilterDirtyWords(Text))`, `textBox.Selected = false` (menu closes/advances); shorter text does nothing | submit path |
| Animal purchase name (`PurchaseAnimalsMenu`) | `TextBox`, `OnEnterPressed += textBoxEvent` while naming | yes | applies the entered name | submit path |
| Animal rename (`AnimalQueryMenu`) | `TextBox` | yes | no handler | `Text` read on OK |
| Signs (`Object.CheckForActionOnTextSign` -> `TitleTextInputMenu : NamingMenu`) | `TextBox`, `limitWidth = false`, `textLimit = 60`, `minLength = 0`, title = `Strings\UI:TextSignEntry` | yes | `NamingMenu.textBoxEnter` -> `doneNaming` closure trims, stores `signText`, exits menu | submit path |
| Chat (`ChatBox` -> `ChatTextBox`, `TitleText = "Chat"`) | `ChatTextBox` | yes (`Game1.Update` chat A-button path) | `ChatBox.textBoxEnter`: sends chat / runs `/command`, resets, `clickAway()` | special: per-char `RecieveTextInput(char)` then submit |
| Number selection (`NumberSelectionMenu`, e.g. amount dialogs) | `TextBox { numbersOnly = true, textLimit = digits }` + `SelectMe()` | yes | no handler | `Text` read on OK |
| Advanced game options random seed (`AdvancedGameOptions` -> `OptionsTextEntry`) | `TextBox { numbersOnly = true, textLimit = 9 }` | yes | no handler | `applySettingCallbacks` reads `textBox.Text` on `CloseAndApply()` |
| Options text entry (`OptionsPage` / `OptionsMenu` `OptionsTextEntry`) | `TextBox` | yes | no handler | read on menu close/OK |

Because the hook is at `Game1.showTextEntry` (the single opener of `TextEntryMenu`), the system keyboard
replaces the in-game keyboard in **all** of these screens without per-menu patches. Screens that never open
`TextEntryMenu` keep their vanilla behaviour.

---

## 2. Runtime / input context (why there is no OSK today)

* `Game1.Initialize` creates `KeyboardDispatcher`, which (on `PlatformID.Unix`, which mono-nx reports)
  subscribes to `GameWindow.TextInput`; the SDL backend delivers `SDL_TEXTINPUT` there. The
  `disable-keyboard-dispatcher` patch only makes the Win32 `KeyboardInput.Initialize` (Imm32/user32 hook) a
  no-op; it does not touch text input.
* On the Switch build MonoGame (mgruntime) reads controller/keyboard state through SDL2 (`switch-sdl2`
  video driver sets `StartTextInput = SWITCH_StartTextInput`); nothing in our runtime launches libnx
  `swkbd`, and the game's own fallback for gamepad text entry is `TextEntryMenu` (1.6.15). Result on device:
  the in-game letter-grid keyboard appears and is driven by `Game1.updateTextEntry` (gamepad) / mouse.
* The launcher already uses libnx applet services (`application_initialize` -> focus handling,
  `application_terminate` exit path), runs in *application mode* (title takeover / NSP) or *applet mode*
  (hbmenu from the album; `core.c` detects it via `appletGetAppletType`), and links `-lnx`.

---

## 3. libnx `swkbd` API notes (devkitPro toolchain)

Checked in both toolchains: local `C:\UnityProjects\DevKitPro\libnx\include\switch\applets\swkbd.h` and the
pinned Docker image `stardewmapi-nx-toolchain:20260219-rel3-sdk-v9023`
(`/opt/devkitpro/libnx/include/switch/applets/swkbd.h`): identical API (UTF-8 variant of `swkbdShow`;
`swkbd.c` unchanged in libnx since 2023). `libnx.a` defines `swkbdCreate`, `swkbdShow`, etc.

Synchronous wrapper (`swkbdConfig` + `swkbdShow`), verified against the libnx source of `nx/source/applets/swkbd.c`:

| Function | Notes |
| --- | --- |
| `Result swkbdCreate(SwkbdConfig *c, s32 max_dictwords)` | zeroes the config, picks the protocol version from `hosversionGet()` (0x8000D on 8.0+), allocates the 0x1000-byte work buffer (`max_dictwords = 0`). |
| `swkbdConfigMakePresetDefault(c)` | `SwkbdType_QWERTY`, cursor at end (`initialCursorPos = 1`), return-button flag 1, blur background 1 (Box draw type pre-5.0). |
| `swkbdConfigSetType(c, SwkbdType)` | `Normal` (full), `QWERTY`, `NumPad`, ...; the bridge uses `SwkbdType_NumPad` for `numbersOnly`. |
| `swkbdConfigSetInitialText(c, const char *utf8)` | copied into the work buffer as UTF-16, cursor placed after it (max 500 units). |
| `swkbdConfigSetHeaderText/SubText/GuideText/OkButtonText` | UTF-8 in, converted to UTF-16 (`headerText` 130 bytes = 64 chars; header is drawn in the Line draw mode, i.e. for `stringLenMax` 1..32 on 5.0+). |
| `swkbdConfigSetStringLenMax/Min(c, u32)` | max accepted length / min length (OK disabled below min when non-zero). Max supported length is 500. |
| `swkbdConfigSetPasswordFlag(c, u32)` | password masking. |
| `swkbdConfigSetReturnButtonFlag(c, u16)` | 0 disables the newline/return key — keep 0 so names/signs/chat never receive `'\n'`. |
| `swkbdConfigSetKeySetDisableBitmask`, `swkbdConfigSetDicFlag`, `swkbdConfigSetBlurBackground` | as named. |
| `Result swkbdShow(SwkbdConfig *c, char *out_string, size_t out_string_size)` | `appletCreateLibraryApplet(..., AppletId_LibraryAppletSwkbd, LibAppletMode_AllForeground)`, pushes args + work-buffer transfer memory, `appletHolderStart`, loops `appletHolderWaitInteractiveOut` (text-check callback), `appletHolderJoin`, then reads the output storage: `u32 CloseResult` (non-zero -> `LibnxError_LibAppletBadExit`) and the UTF-16 buffer converted to UTF-8 into `out_string`. Blocks until the applet exits. |
| `swkbdClose(c)` | frees the work buffer. |

Result semantics used by the bridge (`swkbdShow` returns `Result` = `u32`):

* **OK** -> `R_SUCCEEDED(rc)`, `out_string` = UTF-8 result (may be empty if the player cleared the text and
  confirmed).
* **Cancel** -> `R_FAILED(rc)` with `R_VALUE(rc) == MAKERESULT(Module_Libnx, LibnxError_LibAppletBadExit)`
  (user Cancel gives a non-zero `CloseResult`, applet-cancel/abnormal exit maps to the same error).
* **Launch/other failure** (e.g. applet not launchable in the current environment) -> `R_FAILED` with any
  other libnx error -> treated as *unavailable* so the managed helper falls back to the in-game keyboard.

Threading / initialisation:

* `swkbdShow` is blocking; call it from the **main thread** (the game calls `showTextEntry` from
  `Game1.Update`/menu click handling, i.e. the game loop's main thread). The game simply pauses while the
  applet is foreground.
* libnx initialises the applet service lazily through its service guard (`appletCreateLibraryApplet`), and
  the launcher already called applet APIs in `application_initialize`; no explicit `applet`/`hid`
  initialisation is required. Both *application mode* (title takeover, `appletOE`) and *applet mode*
  (album hbmenu, `appletAE`) are supported by libnx's library-applet launch path; if the OS refuses the
  launch the return code is not `LibAppletBadExit`, so the bridge reports *unavailable* and falls back (§9).

---

## 4. Bridge design

### 4.1 Native helper: `src/native/switch_osk.c` / `switch_osk.h`

```c
/* returns STMAPI_OSK_OK (0), STMAPI_OSK_CANCELLED (1), STMAPI_OSK_UNAVAILABLE (-1), STMAPI_OSK_BAD_INPUT (-2) */
int stmapi_show_keyboard(const char *initial_utf8, char *out_utf8, int out_capacity,
                         int max_length, const char *header_utf8, uint32_t flags);
/* flags: STMAPI_OSK_FLAG_PASSWORD = 0x1, STMAPI_OSK_FLAG_NUMERIC = 0x2; STMAPI_OSK_MAX_LENGTH = 500 */
```

Implementation: validates args, clamps `max_length` to 1..500 (0 or >500 -> 500), `swkbdCreate`,
`swkbdConfigMakePresetDefault`, `swkbdConfigSetReturnButtonFlag(0)`, `SetStringLenMax(max_length)`,
`SetStringLenMin(0)`, `SetInitialCursorPos(1)`, `SetBlurBackground(1)`, password flag / `SwkbdType_NumPad`
from `flags`, `SetHeaderText(header)` and `SetInitialText(initial)` when non-empty, then
`swkbdShow(&config, out_utf8, out_capacity)`, `swkbdClose`. Logs one `switch-osk:` line per call via
`io_debugf()` (launcher log): `opening system keyboard (max=.. flags=..)`, `accepted (.. bytes)`,
`cancelled (..)` or `failed: <result>`.

Integration: `src/native/Makefile` `LAUNCHER_SOURCES := main.c switch_saves.c switch_osk.c` (compiled into
`main.o`'s sibling object `obj/switch_osk.o`, linked unconditionally into every NRO/NSP). No `main.c` change.
Compile flags: the launcher's `-std=gnu17 -Wall -Wextra -Wpedantic` set; `<switch.h>` is a system header
(`-isystem $(DEVKITPRO)/libnx/include`), `libnx` is already on the link line (`-lnx`).

### 4.2 Managed helper: `StardewMAPI.Nx.Diagnostics.OskBridge` (generated by `SwitchOskPass`)

One new type added to `Stardew Valley.dll` by `src/StardewMAPI.Nx.GamePatcher/Patching/Passes/SwitchOskPass.cs`
(in-memory Cecil, no new assembly reference; only BCL member references that the game assembly already
carries are reused: `Marshal.AllocHGlobal/Copy/WriteByte/ReadByte/FreeHGlobal`, `Encoding.UTF8/GetBytes/GetString`,
`string.Concat/get_Length/get_Chars`, `Console.WriteLine`, `Exception.get_Message`, `IntPtr.Zero`,
`System.Exception`):

```csharp
namespace StardewMAPI.Nx.Diagnostics
{
    public static class OskBridge
    {
        private static bool s_Unavailable;   // latched after the first native failure / exception
        private static bool s_Busy;          // re-entrancy guard while the applet is open

        [DllImport("mgruntime", EntryPoint = "stmapi_show_keyboard", ExactSpelling = true,
                   CallingConvention = CallingConvention.Cdecl)]          // PInvokeInfo: NoMangle | CallConvCdecl
        private static extern int stmapi_show_keyboard(IntPtr initialUtf8, IntPtr outUtf8, int outCapacity,
                                                       int maxLength, IntPtr headerUtf8, uint flags);

        private static IntPtr Utf8Alloc(string value);   // Encoding.UTF8.GetBytes -> AllocHGlobal(len+1) -> Copy -> NUL
        private static string Utf8Read(IntPtr buffer);   // ReadByte scan (< 2047) -> Copy -> Encoding.UTF8.GetString
        private static int GetMaxLength(TextBox box);    // textLimit in 1..500 ? textLimit : (textLimit > 500 ? 500 : 64)
        private static int GetFlags(TextBox box);        // (PasswordBox ? 1 : 0) | (numbersOnly ? 2 : 0)
        private static void Free(IntPtr buffer);         // if (buffer != Zero) Marshal.FreeHGlobal(buffer)

        public static void ApplyResult(TextBox box, string result);
        public static bool Show(TextBox box);
    }
}
```

`Show(box)` (generated IL, decompiled back with `ilspycmd` to confirm):

```csharp
if (box == null || s_Unavailable || s_Busy) return false;
s_Busy = true;
bool handled = false;
IntPtr initial = IntPtr.Zero, header = IntPtr.Zero, outBuffer = IntPtr.Zero;
try {
    initial = Utf8Alloc(box.Text);
    header = Utf8Alloc(box.TitleText);
    outBuffer = Marshal.AllocHGlobal(2048);
    switch (stmapi_show_keyboard(initial, outBuffer, 2048, GetMaxLength(box), header, (uint)GetFlags(box))) {
        case 0: ApplyResult(box, Utf8Read(outBuffer)); handled = true; break;      // OK
        case 1: handled = true; break;                                            // Cancel: keep old text
        default:
            s_Unavailable = true;
            Console.WriteLine("switch-osk: system keyboard unavailable; using the in-game keyboard");
            break;                                                                 // fall through to in-game keyboard
    }
} catch (Exception ex) {
    s_Unavailable = true;
    Console.WriteLine("switch-osk: system keyboard unavailable: " + ex.Message);   // e.g. DllNotFoundException on desktop
}
Free(initial); Free(header); Free(outBuffer);
s_Busy = false;
return handled;
```

`ApplyResult(box, result)`:

```csharp
if (box == null) return;
string text = result ?? "";
if (box is ChatTextBox chat)
    for (int i = 0; i < text.Length; i++) chat.RecieveTextInput(text[i]);   // chat width check truncates per char
else
    box.Text = text;                                                          // dirty-word filter + pixel-width truncation
box.RecieveCommandInput('\r');                                               // same submit as TextEntryMenu.OnSubmit()
```

Notes:

* All P/Invoke parameters are blittable (`IntPtr`, `int`, `uint`) — no `DllImportAttribute` custom attribute,
  no array/string marshalling, no marshal-ilgen stubs; memory is managed with `Marshal.AllocHGlobal` /
  `FreeHGlobal`. The P/Invoke is declared by `PInvokeInfo` (`PInvokeImpl` flag, `PreserveSig`, `NoMangle |
  CallConvCdecl`, module ref `mgruntime`, entry point `stmapi_show_keyboard`).
* The helper is rooted by `Game1.showTextEntry` (reachable from `Main`), so ILLink keeps the type, its
  methods and the P/Invoke method; `mono-aot-cross` with `direct-pinvoke` compiles the call into a reference
  to the symbol `stmapi_show_keyboard`, resolved at link time from `main.o`/`switch_osk.o` (identical to
  `[DllImport("mgruntime", EntryPoint = "stmapi_thread_pin")]` in SaveSerialization and `MGP_*` in
  MonoGame). On a desktop host the DllImport throws `DllNotFoundException` -> caught -> `Show` returns false
  -> in-game keyboard.
* `s_Unavailable` latches the first failure so the game does not retry a failing applet on every field
  (one `switch-osk:` log line in the launcher log / ErrorLogs console instead).
* No `TextBox.Selected`/`Game1.textEntry` state is touched by the helper; `TextBox.Update()` clears
  `_showKeyboard` after the call and `Game1.textEntry` stays null, so the in-game keyboard never appears on
  top of the system keyboard and is not left half-open.

### 4.3 The hook in `Game1.showTextEntry(TextBox)`

`SwitchOskPass.Execute` validates the target and all referenced members **before** editing, creates the
helper type, then `CommitEdit`s on `Game1.showTextEntry`:

```text
ldarg.0                                         // TextBox text_box
call bool StardewMAPI.Nx.Diagnostics.OskBridge::Show(StardewValley.Menus.TextBox)
brfalse <original IL_0000: ldc.i4.0>            // false -> run the original body (in-game TextEntryMenu)
ret                                             // true  -> handled by the system keyboard
<original 8 instructions unchanged>
```

Result (decompiled from the patched real DLL):

```csharp
public static void showTextEntry(TextBox text_box)
{
    if (!OskBridge.Show(text_box))
    {
        timerUntilMouseFade = 0;
        PushUIMode();
        textEntry = new TextEntryMenu(text_box);
        PopUIMode();
    }
}
```

Pass behaviour: `Applied` records one `GamePatchChange` (`StardewValley.Game1::showTextEntry(StardewValley.Menus.TextBox)`,
+4 instructions) plus a detail string listing the hook, the native contract and the covered screens. If
the helper type is already present the pass returns `Skipped` ("Already patched"); if `showTextEntry` or a
required `TextBox`/`ChatTextBox` member is missing it returns `Unsupported` with "refusing to patch" and
edits nothing.

---

## 5. Semantics summary

| Situation | Behaviour |
| --- | --- |
| Field opened on Switch (system keyboard available) | libnx `swkbd` applet opens foreground with the box's current text (cursor at end), header = `Text.TitleText` (e.g. "Chat"; empty for most), max length = `textLimit` clamped to 1..500, or 64 when `textLimit == -1`; `numbersOnly` -> NumPad; `PasswordBox` -> password mode; single line (no Return key). No in-game `TextEntryMenu`. |
| Player confirms (OK) | result written into the box (see §4.2), then `RecieveCommandInput('\r')`: NamingMenu / signs / animal purchase -> `OnEnterPressed` (name saved, menu advances/closes; names shorter than `minLength` are not accepted, same as vanilla OK); chat -> message/command sent and chat closes; CharacterCustomization / OptionsTextEntry / NumberSelectionMenu / AnimalQueryMenu -> text updated, applied by the screen's own OK as before. |
| Player cancels (Cancel / B) | nothing is written or submitted; the box keeps its previous text; game resumes. (Vanilla in-game keyboard keeps characters typed so far; with the system keyboard the edit is discarded on Cancel, which is the standard OSK contract.) |
| Native keyboard unavailable (desktop host, NeXium without swkbd, applet refused/failed) | `Show` returns false (latched), `Game1.showTextEntry` runs the original body -> in-game `TextEntryMenu` exactly as before; one `switch-osk: system keyboard unavailable...` line is logged. |
| Nested/re-entrant `Show` while applet open | impossible on the single game main thread; `s_Busy` guards it anyway. |
| `box == null` | `Show` returns false -> original body runs with null as before. |

---

## 6. Build / pipeline integration

Already wired in this branch:

| File | Change |
| --- | --- |
| `src/native/switch_osk.c`, `switch_osk.h` | new native helper (`stmapi_show_keyboard`). |
| `src/native/Makefile` | `LAUNCHER_SOURCES := main.c switch_saves.c switch_osk.c`. |
| `src/native/README.md` | file listing row + "System keyboard helper" section. |
| `src/StardewMAPI.Nx.GamePatcher/GamePatchCatalog.cs` | `SwitchOskId = "switch-osk"`, `LauncherNativeLibraryName = "mgruntime"`, `ShowKeyboardEntryPoint = "stmapi_show_keyboard"`. |
| `src/StardewMAPI.Nx.GamePatcher/Patching/Passes/SwitchOskPass.cs` | new opt-in pass (`IOptInPatchPass`), helper type + hook. |
| `src/StardewMAPI.Nx.GamePatcher/GamePatcher.cs` | pass registered after `FpsProfilePass`; `IsOptInPassEnabled` maps `switch-osk` -> `options.SwitchOsk`. |
| `src/StardewMAPI.Nx.GamePatcher/Models/GamePatcherApplyOptions.cs` | `bool SwitchOsk { get; init; }`. |
| `src/StardewMAPI.Nx.GamePatcher/Cli/CliApplication.cs` | `--switch-osk` flag (adds the pass on top of `--pass` lists, or joins the default set), help text, usage line. |
| `scripts/stage_patch.sh` | `--switch-osk` option -> `GamePatcher.Cli apply --switch-osk`; help, dry-run line, `patch.json` `switchOsk { mode, pass, nativeEntryPoint, nativeSource }` + notes entry. |
| `tests/StardewMAPI.Nx.GamePatcher.Tests/SwitchOskPassTests.cs` | 7 new tests (synthetic fixture + host execution + real DLL). |
| `tests/StardewMAPI.Nx.GamePatcher.Tests/{CatalogAndJsonTests,CliTests,JsonSavesPassTests,ZlibSavesPassTests}.cs` | catalog pass order / pass count strings updated for the 19th pass (18 -> 19). |

Build recipe for a Switch build with the system keyboard (from the usual pipeline, coordinator side):

1. Build the patcher + native-stubs CLIs into the repo (already the pipeline step):
   `dotnet build src/StardewMAPI.Nx.GamePatcher/Cli/StardewMAPI.Nx.GamePatcher.Cli.csproj -c Release`
   (and `src/StardewMAPI.Nx.NativeStubs/Cli/...`).
2. Patch with the flag:
   `scripts/stage_patch.sh --workdir <work> ... --monogame-dll <mgruntime MonoGame.Framework.dll> --switch-osk`
   (plus the usual `--content-root`, `--json-saves`, etc.).
   Expected in `<patch>/game/managed/Stardew Valley.dll`: `game-patch-report.json` lists
   `[Applied] switch-osk: ... StardewMAPI.Nx.Diagnostics.OskBridge.Show(...) (P/Invoke mgruntime::stmapi_show_keyboard) ...
   StardewValley.Game1::showTextEntry((StardewValley.Menus.TextBox)) (8 -> 12 instr, 4 changed)`;
   `patch.json` has `"switchOsk": { "mode": "enabled", "pass": "switch-osk", ... }`.
3. Native stubs: the generated `<patch>/native-stubs-policy.json` (used when `--monogame-dll` is passed)
   already lists `"mgruntime"` in `realLibraries`, so the scanner leaves the new `mgruntime` P/Invoke for
   the real link (`switch_osk.o`). Check `<patch>/native-stubs/pinvoke-report.json`: `stmapi_show_keyboard`
   must **not** appear among the stubbed symbols. If an explicit `--nativestubs-policy`/`STARDEWMAPI_NX_NATIVESTUBS_POLICY`
   is used, add `"mgruntime"` to `realLibraries` (or `stmapi_show_keyboard` to `excludeSymbols`); with the
   default policy (no MonoGame swap) it would be stubbed and the link would fail with a duplicate
   `stmapi_show_keyboard` definition (loud, not silent).
4. AOT stage (`scripts/stage_aot.sh`) as usual: the trimmed `Stardew Valley.dll` keeps `OskBridge`
   (called from `Game1.showTextEntry`) and the P/Invoke; `mono-aot-cross` default flags
   `full,static,direct-icalls,direct-pinvoke` compile the call to a reference on `stmapi_show_keyboard`.
   No new assembly, no stage_aot/stage_link/stage_nsp option is needed.
5. Link stage (`scripts/stage_link.sh`): `obj/switch_osk.o` is compiled from the updated
   `LAUNCHER_SOURCES`; check `<link>/out/StardewMAPI-nx.map` (or
   `aarch64-none-elf-nm <link>/out/StardewMAPI-nx.elf | grep stmapi_show_keyboard`): `stmapi_show_keyboard`
   must be a defined `T` in `main.o`/`switch_osk.o` and the ELF must have 0 undefined symbols as usual. If
   the lockfile-based pipeline copies `src/native/*` from the branch, `switch_osk.c/.h` and the Makefile
   change are the only native deltas.

---

## 7. Verification done on the host

All commands run from the worktree `C:\Users\DreadLord\AppData\Local\Temp\opencode\wt-switch-osk`
(`work/switch-osk`).

1. **Native compile (local devkitA64, gcc 16.1.0)** — same flags as `src/native/Makefile`:
   `aarch64-none-elf-gcc ... -std=gnu17 -march=armv8-a+crc+crypto -mtune=cortex-a57 -mtp=soft -fPIE -D__SWITCH__
   -Wall -Wextra -Wpedantic -I. -Ishared -isystem <devkitPro>/libnx/include -c switch_osk.c` -> exit 0, no
   warnings; `nm` shows `T stmapi_show_keyboard`, undefined `io_debugf`, `strlen`, `swkbdCreate`,
   `swkbdShow`, `swkbdClose`, `swkbdConfigMakePresetDefault`, `swkbdConfigSetHeaderText`,
   `swkbdConfigSetInitialText` (all provided by libnx `-lnx` / `io_util.o`).
2. **Native compile (pinned Docker image `stardewmapi-nx-toolchain:20260219-rel3-sdk-v9023`, gcc 15.2.0)** —
   same result: `COMPILE_OK`, `T stmapi_show_keyboard`; `nm /opt/devkitpro/libnx/lib/libnx.a` confirms
   `T swkbdCreate` and `T swkbdShow`.
3. **GamePatcher tests**: `dotnet test tests/StardewMAPI.Nx.GamePatcher.Tests -c Release` ->
   **186 passed, 0 failed** (179 existing + 7 new in `SwitchOskPassTests`):
   * default scan excludes `switch-osk` (10 default passes; other opt-ins do not pull it in); `SwitchOsk = true`
     on the small fixture -> `Unsupported` "refusing to patch"; `--help`/`list` mention `--switch-osk`/
     `stmapi_show_keyboard`; definition is Medium risk / opt-in / no target assembly.
   * synthetic fixture (`Game1.showTextEntry(TextBox)` creating a counting `TextEntryMenu`; stub
     `TextBox`/`ChatTextBox`): apply `Applied`, 1 change `8 -> 12` instructions, helper fields/methods/IL
     checked, P/Invoke method has `PInvokeInfo` (`stmapi_show_keyboard`, module `mgruntime`, `NoMangle |
     CallConvCdecl`, `PreserveSig`, no body), `ModuleReferences` contains `mgruntime`, hook instructions
     `ldarg.0 / call Show / brfalse <original ldc.i4.0> / ret` with the original body intact, second apply
     `Skipped` "Already patched".
   * **host execution** of the patched synthetic assembly (`Assembly.LoadFrom`): `Game1.showTextEntry(box)`
     -> `OskBridge.Show` hits `DllNotFoundException` for `mgruntime`, logs
     `switch-osk: system keyboard unavailable: ...`, returns false, the vanilla `TextEntryMenu` opens
     (`openCount == 1`), box text unchanged; the failure is latched (`Show` returns false afterwards);
     `OskBridge.ApplyResult(box, "Abigail")` sets `Text`, `RecieveCommandInput('\r')` recorded;
     `ApplyResult(chatTextBox, "Hello")` feeds `RecieveTextInput(char)` per character (`receivedText ==
     "Hello"`, base `Text` untouched) and submits; `null` result -> empty string + submit; `null` box ignored.
   * real `Stardew Valley.dll` 1.6.15.24356 (copied to a workspace with its referenced DLLs, like
     `ZlibSavesRealDllTests`): `Apply --pass switch-osk` -> `Applied`, verified output, 1 change
     `StardewValley.Game1::showTextEntry(StardewValley.Menus.TextBox) 8 -> 12`, helper + P/Invoke present,
     `TextBox.Update` still calls `showTextEntry` (the single hook), second apply `Skipped`.
4. **CLI on the real game DLL**: `GamePatcher.Cli apply --game-dir "<Steam>\Stardew Valley\Stardew Valley.dll"
   --output-dir <tmp> --pass switch-osk` -> `[Applied] switch-osk ... (8 -> 12 instr, 4 changed)`,
   `verified=True` (output 5,395,968 B vs 5,393,920 B for a single default pass, i.e. +2 KiB for the helper).
5. **Decompiled patched output** (`ilspycmd -t StardewMAPI.Nx.Diagnostics.OskBridge` and `-t StardewValley.Game1`):
   helper source matches §4.2 (`[DllImport("mgruntime", CallingConvention = CallingConvention.Cdecl,
   ExactSpelling = true)] private static extern int stmapi_show_keyboard(IntPtr initialUtf8, IntPtr outUtf8,
   int outCapacity, int maxLength, IntPtr headerUtf8, uint flags);`), `Game1.showTextEntry` matches §4.3.
6. **`scripts/stage_patch.sh`**: `bash -n` clean; `--help` lists `--switch-osk`. A full
   `stage_patch.sh --dry-run --switch-osk` was not run (needs a prepared workdir); the CLI option itself was
   exercised on the real DLL (item 4).

---

## 8. Hardware test steps (coordinator)

Prerequisites: build the branch through patch (`--switch-osk`, `--monogame-dll` as usual) -> AOT -> link ->
package (NRO for hbmenu/title takeover or NSP), confirm the link checks from §6 step 5. Run on the Switch V2
(and optionally NeXium for the fallback path).

1. **Name entry (new game)**: Title -> New -> create a new farm -> in `CharacterCustomization` move the cursor to
   the farmer name box, press A. **Expect:** the Nintendo Switch system keyboard (dark HOS keyboard) appears
   with the current name (random default or `Game1.player.Name`) prefilled, cursor at the end; NO game
   in-game letter grid. Type a name, press **OK/+**: keyboard closes, the box shows the new name, the
   character screen stays (name applied when pressing OK on the menu; the farmer name in-game / on save is the
   new one). Repeat for **Farm Name** and **Favourite Thing**.
2. **Cancel on a name field**: open the farmer name box, press **B/Cancel** in the system keyboard. **Expect:**
   keyboard closes, the box keeps its previous text, no submit, the menu is still responsive. Repeat on farm
   name. (`CharacterCustomization` is the critical cancel test: the text must NOT be cleared.)
3. **Pet / horse / baby / animal names (`NamingMenu`)**: start a new game or load a farm and trigger a pet
   naming (e.g. Marnie's pet event / `PetLicense`), horse naming, or buy an animal in `PurchaseAnimalsMenu`.
   **Expect:** system keyboard opens with the default/random name, header text if the OSK draw mode shows it;
   **OK** submits and advances the event/menu (text length >= 1); **Cancel** leaves the naming menu on screen
   with the old name intact, and pressing A on the box again (after deselecting/reselecting with the d-pad
   if needed) re-opens the system keyboard.
4. **Signs (`TitleTextInputMenu`)**: place a text sign, face it, press A (interact) -> sign menu opens; press A
   on the text box. **Expect:** system keyboard opens with the current sign text, max length 60; OK stores
   the trimmed text on the sign (interact again to confirm the text); Cancel keeps the old sign text.
5. **Chat (`ChatTextBox`)**: load a save, press the chat button, press A on the chat line. **Expect:** system
   keyboard opens (header "Chat" when shown), empty initial text; type a message, **OK** sends it and closes
   the chat bar; **Cancel** closes the system keyboard, the chat bar stays active, B closes it. Type a
   message longer than the chat box width: characters beyond the width are dropped (same as vanilla), no
   crash, the visible part is sent.
6. **Number / seed entry**: New Game -> Advanced Options -> Random Seed box (NumPad keyboard, 9 digits max);
   any `NumberSelectionMenu` (e.g. split/amount dialogs) -> NumPad, `textLimit` digits; OK sets the value and
   it is applied when the menu is confirmed; Cancel keeps the old value.
7. **Re-open / no double keyboard**: after OK or Cancel on any field, verify the in-game `TextEntryMenu`
   never appears, and that a single A press on the box opens exactly one system keyboard (no immediate
   re-open loop, no second keyboard after the first closes). Verify that while the system keyboard is open
   the game does not process held buttons (the applet is foreground) and that after closing, the A press
   used to confirm does not trigger an unintended action in the menu underneath (e.g. pressing A on the
   name box's OK button / random button). If a stale A edge does click something, note it with the screen.
8. **Log check**: launcher log (`sdmc:/switch/StardewMAPI-nx/logs/launcher/launcher-*.log`) contains per
   field `switch-osk: opening system keyboard (max=.. flags=..)` and one of `accepted (.. bytes)`,
   `cancelled (....)` or `failed: <result>`; no `switch-osk: system keyboard unavailable...` line on hardware
   (that line means the fallback ran).
9. **Fallback / desktop / emulator (expected unchanged)**: run the patched DLL on the desktop host (or a
   NeXium build if its applet implementation refuses swkbd): first text field logs
   `switch-osk: system keyboard unavailable: ...` and opens the game's in-game `TextEntryMenu` as before;
   the latch prevents further native attempts.
10. **Modes**: test in *application mode* (title takeover hbmenu / NSP install) and, if the build supports it,
    *applet mode* (album hbmenu; limited memory). If applet mode refuses the library applet, the log shows
    `switch-osk: system keyboard failed: <result>` and the in-game keyboard opens instead (safe fallback);
    record the result code.

Expected pass criteria: steps 1-6 show the system keyboard with correct prefill/limits; OK applies and
submits in every screen of the table in §1.4 (names advance/close, chat sends, signs store, options/number
fields keep the value); Cancel never changes text or submits; the in-game keyboard never appears on
hardware; one `switch-osk:` log pair per field; desktop/fallback still works.

---

## 9. Risks and open questions

* **Cancel result code**: the mapping Cancel -> `R_VALUE(rc) == MAKERESULT(Module_Libnx, LibnxError_LibAppletBadExit)`
  comes from the libnx `swkbdShow` implementation (non-zero `CloseResult` -> `LibAppletBadExit`). If a HOS
  version instead reports Cancel as `R_SUCCEEDED` with an empty string, Cancel on `CharacterCustomization`
  would clear the name box (text set to `""`); the hardware test step 2 checks this first and the fix would
  be a Cancel-specific mapping in `_swkbdProcessOutput`/`switch_osk.c`. Conversely any real applet failure
  is reported as *unavailable* and falls back to the in-game keyboard.
* **Applet mode (album hbmenu)**: library-applet launch from a homebrew applet may be refused by the OS or
  constrained by applet memory; the bridge treats any non-cancel error as unavailable and falls back
  (step 10). Application mode / NSP is the primary target.
* **Header text visibility**: `swkbd` only draws the header/sub text in its Line draw mode (`stringLenMax`
  1..32 on HOS 5.0+); `NamingMenu` fields have no `TitleText`, chat has `"Chat"`, signs use
  `Strings\UI:TextSignEntry` (long, may be truncated by the 64-char header buffer). Cosmetic only.
* **Input edge after the blocking applet**: the game captures its `oldPadState` before the OSK opens; if
  the A press that confirms the OSK is still held when the game resumes, the next frame can see a fresh
  pressed-button edge on whatever the virtual cursor points at. It cannot re-open the OSK (`_showKeyboard`
  is only set on a `Selected` false->true transition), but it could click a button under the cursor in the
  same menu. Step 7 checks this; if observed, the remedy is clearing the game's keyboard/pad state after OK
  (small IL addition) or documenting it.
* **Max length default**: `textLimit == -1` fields (names, chat, CharacterCustomization) use 64 as the
  swkbd limit; the `TextBox.Text` setter still truncates to the field's pixel width on OK, and chat
  truncates per character, so no visual overflow is possible, but text longer than 64 characters cannot be
  entered in those fields via the system keyboard (vanilla allowed arbitrary length limited only by width).
  Raise `DefaultMaxLength` in `SwitchOskPass` if this is ever needed.
* **ChatTextBox per-char feeding**: dirty-word filtering runs after each appended character (the full
  accumulated message is re-filtered each time, like the in-game keyboard), so multi-character words are
  covered. If `Utility.FilterDirtyWordsIfStrictPlatform` behaves differently for whole-string vs per-char
  (unlikely), chat text could differ slightly from paste; `ChatBox.textBoxEnter` also filters through
  `Program.sdk.FilterDirtyWords` at send time.
* **AOT/ILLink**: the pass was verified with Cecil/ILVerifier and on the host runtime, not through
  `ILLink` + `mono-aot-cross` + link. Expectation is that the helper is rooted by `showTextEntry` and the
  direct P/Invoke resolves to `stmapi_show_keyboard`; if the trimmer/AOT stage complains about the injected
  P/Invoke or the helper, check that `stmapi_show_keyboard` appears in the AOT object's undefined symbols
  and that `native-stubs` did not stub it (§6 step 3-5).
* **Duplicate symbol if `mgruntime` is stubbed**: with the default native-stubs policy (no
  `--monogame-dll`), `pinvoke_stubs.c` would define `stmapi_show_keyboard` and the link would fail with a
  multiple-definition error against `switch_osk.o`; the Switch pipeline always passes `--monogame-dll`
  (generated policy includes `mgruntime`), and explicit policies must keep it (§6 step 3).
* **NeXium**: whether its applet emulation implements `swkbd` is untested here; either the emulator shows a
  keyboard (fine) or the call fails and the in-game keyboard opens via the fallback (fine).

---

## 10. Not done here / next steps for the coordinator

1. Rebase/merge `work/switch-osk` on current main and run the full pipeline build (patch with
   `--switch-osk`, AOT, link, NRO/NSP package). Confirm from the link map that `stmapi_show_keyboard` is
   defined from `src/native/switch_osk.o`, the ELF has 0 undefined symbols, and `pinvoke-report.json` does
   not stub it.
2. Run the hardware test steps of §8 on the Switch V2 (application mode first, then applet mode) and record
   the `switch-osk:` log lines and results per screen; decide whether `switch-osk` becomes a default patch
   for Switch builds or stays opt-in.
3. Optional polish after hardware feedback: localized guide/header text for common fields, `DefaultMaxLength`
   tuning, clearing the game's pad state after the OSK closes if step 7 shows a leaked A click, Cancel
   mapping adjustment if the hardware reports cancel differently (§9).

---

## 11. Evidence / scratch map

| Path | What |
| --- | --- |
| `C:\Users\DreadLord\AppData\Local\Temp\opencode\wt-switch-osk` | git worktree, branch `work/switch-osk` (from `02af8b6`). |
| `%TEMP%\opencode\osk-research\sv` | full `ilspycmd` decompilation of desktop `Stardew Valley.dll` 1.6.15.24356 (948 types); `Game1.cs` (showTextEntry ~4455, updateTextEntry ~5155, chat ~12458), `StardewValley.Menus\{TextBox,ChatTextBox,TextEntryMenu,NamingMenu,TitleTextInputMenu,ChatBox,CharacterCustomization,OptionsTextEntry,NumberSelectionMenu,PurchaseAnimalsMenu,AnimalQueryMenu}.cs`, `StardewValley\{KeyboardDispatcher,KeyboardInput}.cs`. |
| `%TEMP%\opencode\osk-probe\real-out\Stardew Valley.dll` | patched real DLL from `GamePatcher.Cli apply --pass switch-osk` (decompiled with `ilspycmd` for §4.2-4.3). |
| `%TEMP%\opencode\osk-probe\check_in_docker.sh` | script used to compile `switch_osk.c` in the pinned Docker toolchain. |
| `%TEMP%\opencode\osk-probe` | throwaway Cecil probe project (member-ref / IL inspection). |
| `src/StardewMAPI.Nx.GamePatcher/Patching/Passes/SwitchOskPass.cs` | the pass (helper generation + hook). |
| `src/native/switch_osk.c`, `switch_osk.h` | native helper. |
| `tests/StardewMAPI.Nx.GamePatcher.Tests/SwitchOskPassTests.cs` | 7 tests (synthetic fixture + host fallback/ApplyResult + real DLL). |
