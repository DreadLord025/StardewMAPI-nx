# `XmlSerializer` under mono-nx full AOT — probe result

**Date:** 2026-12-20  
**status: WORKS** — on mono-nx SDK rel-3 (`MONO_AOT_MODE_FULL`, no JIT, no interpreter) the BCL
`System.Xml.Serialization.XmlSerializer` selects its `SerializationMode.ReflectionOnly` path
(`ReflectionXmlSerializationReader` / `ReflectionXmlSerializationWriter`) because Mono's AOT
intrinsic returns `RuntimeFeature.IsDynamicCodeSupported == false`. All Stardew-shaped serializer
patterns round-trip in NeXium 0.1.0 and produce **byte-identical XML to desktop .NET 9** (both the
default JIT/dynamic-code mode and a forced reflection-only desktop run). The only two failing probe
patterns are direct `Dictionary<TKey,TValue>` root/member serialization, which the BCL
`XmlSerializer` rejects on every platform (`IDictionary` is unsupported by design); Stardew's
`SerializableDictionary` wrapper pattern passes. **No workaround is required** for save/load,
startup `Options`/`Game1.InitializeSerializers`, `Vector2Serializer`, or `BmFont.FontLoader`.

Probe sources: `native/xml-probe/` (new, modeled on `native/hello/`).

---

## 1. Result

NeXium 0.1.0, isolated data root `...\Temp\opencode\xml-probe\nexium-data`, `out/xml-probe.nro`
(SHA-256 `3AA0219E4D0DE6D8A6F228BD92D05991D76DB85B45157EA862AF0F72BDB75F0F`), runtime `9.0.3`.

| # | Pattern | mono-nx full AOT (NeXium) | x64 .NET 9 dynamic | x64 .NET 9 forced ReflectionOnly | XML hash (all three runs) |
|---|---|---|---|---|---|
| 1 | `simple-attributes` | **OK** `ms=810` `xmlLen=1204` | OK | OK | `13634cf4b7e43890` |
| 2 | `extra-types` | **OK** `ms=36` `xmlLen=842` | OK | OK | `46de03fce40a4d8f` |
| 3 | `getserializer-type-variable` | **OK** `ms=9` `xmlLen=483` | OK | OK | `4d711693db205677` |
| 4 | `getserializer-cached-repeat` | **OK** `ms=10` options `483` / loc `239` | OK | OK | `4d711693db205677` / `c146bdf92a827d1c` |
| 5 | `vector2-subclass` | **OK** `ms=24` `xmlLen=197` | OK | OK | `ce5dc00580a4e2b7` |
| 6 | `dictionary-wrapper` | **OK** `ms=56` `xmlLen=492` / root `112` | OK | OK | `87815871fc0a7835` / `5063fd7047c4dbd5` |
| 7 | `dictionary-direct-root` | **FAIL** (expected, BCL limitation) | FAIL (same) | FAIL (same) | — |
| 8 | `dictionary-direct-member` | **FAIL** (expected, BCL limitation) | FAIL (same) | FAIL (same) | — |
| 9 | `farmer-extra-types` | **OK** `ms=15` `xmlLen=530` | OK | OK | `4c3048b656992fe6` |
| 10 | `background-thread` | **OK** `ms=362` `mainXmlLen=1204` | OK | OK | `13634cf4b7e43890` |

`XMLPROBE_SUMMARY pass=8 fail=2` / `XMLPROBE_DONE`. Runtime capability line:

```text
desktop .NET 9 (dynamic):  XMLPROBE_INFO IsDynamicCodeSupported=True  IsDynamicCodeCompiled=True  appContextSwitchDefined=False appContextSwitchValue=unset
desktop .NET 9 (Forced):   XMLPROBE_INFO IsDynamicCodeSupported=False IsDynamicCodeCompiled=False appContextSwitchDefined=True  appContextSwitchValue=False
mono-nx full AOT (NeXium): XMLPROBE_INFO IsDynamicCodeSupported=False IsDynamicCodeCompiled=False appContextSwitchDefined=False appContextSwitchValue=unset
```

(`IsDynamicCodeCompiled` follows `IsDynamicCodeSupported` in .NET 9: the CoreLib getter returns
`IsDynamicCodeSupported`, so it is `False` in both the desktop Forced run and on mono-nx; see the
recorded logs `final-xml-probe.log` and `x64-both.log`.)

Time in managed Main on NeXium: `mono_jit_exec` at `05:56:48.324` → `managed Main returned` at
`05:56:49.970` (~1.65 s emulated, Dynarmic CPU interpreter); the first serializer construction
(`simple-attributes`, ~12 types) takes ~0.8 s of that, everything after it is 4–56 ms except the
background-thread pattern (362 ms, two threads).

The two `dictionary-direct-*` failures are **not** AOT-related: the BCL `XmlSerializer` rejects
any type implementing `IDictionary` (`NotSupportedException: The type ... is not supported because
it implements IDictionary`). Desktop .NET 9 fails identically. Stardew serializes dictionaries via
wrapper types (covered by pattern 6: an `IXmlSerializable` `Dictionary` subclass, plus
`[XmlIgnore]` dictionaries), which works.

---

## 2. Probe design (`native/xml-probe/`)

`native/xml-probe` is a copy of `native/hello` with new app/assembly name (`xml-probe`), its own
launcher markers, RomFS config (`default_assembly = /xml-probe.dll`,
`file_io_redirect = sdmc:/switch/StardewMAPI-nx/xml-probe.log`, `exit_process_on_end = true`), and
the probe app:

| File | Purpose |
|---|---|
| `App/App.csproj` | `net9.0`, `OutputType Exe`, `AssemblyName xml-probe`, `RootNamespace XmlProbe`, `SupportedPlatform libnx` |
| `App/ProbeTypes.cs` | Type graph shaped like Stardew save types |
| `App/Program.cs` | 10 probe patterns, `XMLPROBE_*` logging, `SaveSerializer.GetSerializer(Type)` cache mirror, FNV-1a 64 XML hash for cross-runtime comparison |
| `illink.descriptors.xml` | `<assembly fullname="xml-probe"><type fullname="XmlProbe.*" preserve="all"/></assembly>` — preserves the serialized type graph from trimming (mirrors baked, untrimmed game assemblies; `XmlSerializer` is not annotated with `DynamicallyAccessedMembers`) |
| `build.sh` | Host re-exec in `stardewmapi-nx-toolchain:20260219-rel3` + container build (same 7 steps as `native/hello/build.sh`, plus ILLink descriptor and feature switch) |
| `main.c`, `aot_config.ini`, `global.json`, `shared/`, `README.md`, `.gitignore` | Copied/adapted from `native/hello` (attribution in `shared/LICENSE`, `shared/README.md`, `README.md`) |

Type graph (`ProbeTypes.cs`): `[XmlRoot]`/`[XmlType]`/`[XmlElement]`/`[XmlArray]`/`[XmlArrayItem]`/
`[XmlIgnore]`/`[XmlAttribute]`; public fields **and** properties; nested/derived classes; `List<T>`;
arrays (`string[]`, `int[]`); enums; nullable value types (`int?`, `bool?`, `Season?`, `double`/`float`);
`List<Entity>` with 5 derived types passed via `extraTypes[]` (SaveGame..cctor shape); a
`Vector2`-like struct (`ProbeVector2`) + `ProbeVector2Serializer : XmlSerializer` calling
`base(typeof(ProbeVector2))` with custom `CreateReader`/`CreateWriter`/`Serialize`/`Deserialize`
(Stardew `Vector2Serializer` shape); `SerializableDictionary<TKey,TValue> : Dictionary<TKey,TValue>,
IXmlSerializable` (used as member and as closed-generic root) + `[XmlIgnore] Dictionary<string,int>` +
`[XmlArray] List<FlagEntry>`; direct `Dictionary<string,int>`/`Dictionary<int,string>` root and
member (baseline); `ProbeOptions` (`Options` shape); `ProbeFarmer` with `new XmlSerializer(typeof(ProbeFarmer),
new[]{ typeof(Item), typeof(Tool) })`; background-thread serializer creation + round-trip while the main
thread serializes (mirrors `Game1.InitializeSerializers` via `DoThreadedInitTask`). Values are verified
after every deserialize (`Validate()` checks + `XmlIgnore` non-leak + XML root/element/attribute anchors).

Each pattern logs one line through `Run(...)`:
`XMLPROBE_OK pattern=<name> ms=<ticks> xmlLen=<n> hash=<fnv1a64> ...` or
`XMLPROBE_FAIL pattern=<name> ms=<n> <exception chain with type, message, 3 stack frames each>`.
`hash` is FNV-1a 64 over the serialized XML characters, so runs on different runtimes can be compared
for byte-identical output.

Optional workaround lever in the app: building with `-p:DefineConstants=XMLPROBE_FORCE_REFLECTION`
calls `AppContext.SetSwitch("System.Runtime.CompilerServices.RuntimeFeature.IsDynamicCodeSupported",
false)` before `RuntimeFeature` is first read (experiment W2, §7).

---

## 3. Build (`native/xml-probe/build.sh`)

Verified with `bash native/xml-probe/build.sh` from Git Bash on the host (re-execs the container,
`HOSTEXIT=0`, log `host-build.log`); the container side was also run directly with
`docker run --rm --platform linux/amd64 -v <native/xml-probe>:/work -w /work
stardewmapi-nx-toolchain:20260219-rel3 /bin/bash /work/build.sh`.

Steps (identical to `native/hello` except where noted): `dotnet build` (SDK 9.0.102, 0 warnings) →
ILLink (`-x` SDK descriptors + `-x illink.descriptors.xml`, `-d $MONO_DLL_DIR -d $FRAMEWORK_DLL_DIR
-d App/bin/Debug/net9.0`, `--feature System.Resources.UseSystemResourceKeys true`,
`--feature System.Xml.XmlResolver.IsNetworkingEnabledByDefault false`, `--trim-mode link`,
`-a App/bin/Debug/net9.0/xml-probe.dll`) → `mono-aot-cross --aot=full,static,direct-icalls,direct-pinvoke,...`
per trimmed DLL → RomFS staging → `mono_symbols.h` → launcher compile/link (`main.c` + `shared/`,
same libs as hello) → `nacptool` + `elf2nro`.

Two ILLink details discovered while bringing the probe up (both fixed in `build.sh`):

1. **Descriptor resolution.** `<assembly fullname="xml-probe">` in `illink.descriptors.xml` produced
   `warning IL2007: Could not resolve assembly 'xml-probe'` until the app output directory was added
   as a search path (`-d App/bin/Debug/net9.0`). With that, no descriptor warning and the probe DLL
   is preserved.
2. **Networking stack pulled by `System.Private.Xml`.** Without the feature switch, ILLink kept 32
   DLLs, including `System.Net.Http`, `System.Net.Security`, `System.Net.Sockets`,
   `System.Security.Cryptography`, `System.Formats.Asn1`, `System.Net.*` (pulled by
   `XmlUrlResolver` → `WebRequest`). `direct-pinvoke` then failed the **link** on OpenSSL P/Invokes
   in `System.Net.Security.dll.o` (`undefined reference to CryptoNative_SslCtxCreate` …
   `CryptoNative_EnsureOpenSslInitialized`, ~150+ undefined `CryptoNative_*` symbols). The libnx SDK
   native dir only ships `libSystem.Native.a`, `libSystem.Globalization.Native.a`,
   `libSystem.IO.Compression.Native.a`, and the probe never uses networking, so `build.sh` passes
   `--feature System.Xml.XmlResolver.IsNetworkingEnabledByDefault false` (the embedded
   `ILLink.Substitutions.xml` in `System.Private.Xml.dll` stubs
   `LocalAppContextSwitches.get_IsNetworkingEnabledByDefault()` to `false`). Result: **22 trimmed
   DLLs, 5,212,672 B total**, and the link succeeds. (Stardew's own link will have to deal with its
   own P/Invoke set; the SDK has no OpenSSL native lib for Switch.)

### 3.1 AOT modules (22)

From `build/aot/mono_aot.log`: each module prints `Compiled: n/m`; `build/aot/aot-times.txt` records
integer seconds per module. Total AOT wall time 39 s; total AOT object size 119,734,336 B.

| Assembly | `Compiled:` | AOT object (B) | AOT s |
|---|---|---|---|
| `System.Private.CoreLib.dll` | 30337/30840 | 44,086,216 | 14 |
| `System.Private.Xml.dll` | 11319/11319 | 16,821,264 | 6 |
| `System.Linq.Expressions.dll` | 11406/11406 | 15,388,600 | 4 |
| `System.Text.RegularExpressions.dll` | 5090/5090 | 8,566,232 | 3 |
| `System.Private.Uri.dll` | 3815/3815 | 6,217,528 | 2 |
| `System.Diagnostics.DiagnosticSource.dll` | 3832/3909 | 5,843,096 | 2 |
| `System.Collections.dll` | 3214/3214 | 5,039,600 | 2 |
| `xml-probe.dll` | 2969/2969 | 4,613,728 | 2 |
| `System.Collections.Concurrent.dll` | 2697/2697 | 4,241,864 | 1 |
| `System.Security.Cryptography.dll` | 2652/2652 | 4,103,032 | 1 |
| `System.Console.dll` | 2635/2635 | 4,055,304 | 1 |
| `System.Linq.dll` | 336/336 | 575,912 | 1 |
| `System.Collections.NonGeneric.dll` | 63/63 | 77,296 | 0 |
| `System.Diagnostics.TraceSource.dll` | 35/35 | 54,984 | 0 |
| `System.ComponentModel.Primitives.dll` | 3/3 | 10,552 | 0 |
| `System.Collections.Specialized.dll` | 3/3 | 9,616 | 0 |
| `System.Runtime.Serialization.Formatters.dll` | 1/1 | 7,656 | 0 |
| `System.Xml.XmlSerializer.dll` | 0/0 | 4,392 | 0 |
| `System.Xml.ReaderWriter.dll` | 0/0 | 4,384 | 0 |
| `System.Threading.Thread.dll` | 0/0 | 4,384 | 0 |
| `System.Threading.dll` | 0/0 | 4,352 | 0 |
| `System.Runtime.dll` | 0/0 | 4,344 | 0 |

Registration symbols (`build/mono_symbols.h`): CoreLib first
(`mono_aot_module_System_Private_CoreLib_info`), then the rest, ending with
`mono_aot_module_System_Private_Xml_info` and `mono_aot_module_xml_probe_info` (hyphen mapped to
underscore by `mono-aot-cross`). No AOT compile warnings/errors; the ~450 uncompiled CoreLib methods
and 77 uncompiled DiagnosticSource methods are the same kind of skipped generic/unsupported methods
as in the hello build.

### 3.2 Outputs

| Item | Value |
|---|---|
| Trimmed framework + app DLLs | 22 files, 5,212,672 B (`System.Private.CoreLib.dll` 2,788,864; `System.Private.Xml.dll` 1,345,024; `System.Linq.Expressions.dll` 474,624; `System.Text.RegularExpressions.dll` 196,608; `xml-probe.dll` 37,376; …) |
| RomFS | 37,110,912 B: 22 DLLs + `icudt77l.dat` 31,895,376 B + `aot_config.ini` 766 B |
| ELF | `build/xml-probe.elf` 142,204,440 B |
| NRO | `out/xml-probe.nro` **96,736,440 B** (92.3 MiB) |
| NRO SHA-256 | `3AA0219E4D0DE6D8A6F228BD92D05991D76DB85B45157EA862AF0F72BDB75F0F` |
| NRO body (NeXium loader) | `magic=0x304f524e, version=0, size=59609088, file_offset=16`; `text=[0x80, 0x2310080)`, `ro=[0x2310000, 0x3856000)`, `data=[0x3856000, 0x38d9000)`; `romfs (37110912 bytes) at file offset 0x38dd038` |

Size drivers: CoreLib + System.Private.Xml + System.Linq.Expressions + Regex + Uri AOT objects
(~91 MB of the 96.7 MB NRO is AOT objects + 32 MB ICU data). The NRO is ~35 MB larger than
`hello.nro` (61.5 MB); the extra is `System.Private.Xml` (16.8 MB object) and the `System.Linq.*`/
Regex/Pure.Uri/Diagnostics BCL pulled in by it. `System.Private.Xml.dll` compiled 11,319/11,319
methods, including the dead dynamic-codegen methods (`TempAssembly`, `XmlSerializationILGen`,
`CodeGenerator`); they are never executed at runtime (§5).

---

## 4. NeXium 0.1.0 run

Harness: `...\Temp\opencode\xml-probe\run-nexium-xmlprobe.ps1` (isolated `NEXIUM_DATA_ROOT`,
pre-created `sdmc\switch\StardewMAPI-nx`, `NEXIUM_DIAG=lite`, `NEXIUM_LOG_LEVEL=debug`, waits for
`XMLPROBE_DONE`/`managed Main returned` in the log, kills the emulator PID, deletes
`%APPDATA%\NeXium\NRO\xml-probe.nro` afterwards — verified empty after runs).

NeXium boot lines (log `...\xml-probe\nexium-data\logs\nexium-20261220-055645.log`, copied to
`final-nexium.log`):

```text
[05:56:47.625] [ INFO] [nexium::app] Auto-loaded NRO: C:\Users\DreadLord\Downloads\Nintendo\StardewMAPI-nx\native\xml-probe\out\xml-probe.nro (CPU: Dynarmic (C++))
[05:56:47.625] [ INFO] [nexium_runner::boot] Booting NRO: C:\Users\DreadLord\Downloads\Nintendo\StardewMAPI-nx\native\xml-probe\out\xml-probe.nro
[05:56:47.625] [DEBUG] [nexium_loader::nro] NRO: magic=0x304f524e, version=0, size=59609088, file_offset=16
[05:56:47.625] [DEBUG] [nexium_loader::nro] NRO: text=[0x80, 0x2310080), ro=[0x2310000, 0x3856000), data=[0x3856000, 0x38d9000)
[05:56:47.625] [ INFO] [nexium_loader::nro] NRO: romfs (37110912 bytes) at file offset 0x38dd038 (zero-copy slice)
[05:56:47.981] [DEBUG] [nexium_kernel::kernel::svc] OutputDebugString: xml-probe: registering AOT modules
[05:56:47.983] [DEBUG] [nexium_kernel::kernel::svc] OutputDebugString: xml-probe: mono_jit_init
[05:56:48.313] [DEBUG] [nexium_kernel::kernel::svc] OutputDebugString: xml-probe: Loading assembly /xml-probe.dll
[05:56:48.324] [DEBUG] [nexium_kernel::kernel::svc] OutputDebugString: xml-probe: mono_jit_exec
[05:56:49.970] [DEBUG] [nexium_kernel::kernel::svc] OutputDebugString: xml-probe: managed Main returned
[05:56:49.990] [DEBUG] [nexium_kernel::kernel::svc] OutputDebugString: Terminating application
[05:56:49.990] [DEBUG] [nexium_kernel::kernel::svc] OutputDebugString: mono_nx_jit_force_dispose enter
[05:56:49.990] [DEBUG] [nexium_kernel::kernel::svc] OutputDebugString: mono_nx_jit_force_dispose finished
```

After `managed Main returned` / `Terminating application` the guest sleeps in libnx's applet-exit
loop (`[watchdog-peek]` / `[spin-detected]` warnings, expected with `exit_process_on_end = true` in
NeXium 0.1.0 — see `docs/research/hello-aot-nro.md` §5.2); the harness kills the PID.

### 4.1 Exact `xml-probe.log` from the NeXium run (final build)

```text
--- starting log ---
libnx heap: 0x400000000-0x430000000 (768 MB)
mono heap: 0x430000000-0x460000000 (768 MB)
ICU initialized successfully. Default converter: UTF-8

CLDR version: 47.0.0.0

xml-probe: registering AOT modules
xml-probe: mono_jit_init
xml-probe: Loading assembly /xml-probe.dll
xml-probe: mono_jit_exec
XMLPROBE_BEGIN
XMLPROBE_INFO runtime=9.0.3 os=libnx
XMLPROBE_INFO IsDynamicCodeSupported=False IsDynamicCodeCompiled=False appContextSwitchDefined=False appContextSwitchValue=unset
XMLPROBE_OK pattern=simple-attributes ms=810 xmlLen=1204 hash=13634cf4b7e43890 root=SaveGame
XMLPROBE_OK pattern=extra-types ms=36 xmlLen=842 hash=46de03fce40a4d8f root=worldState
XMLPROBE_OK pattern=getserializer-type-variable ms=9 type=ProbeOptions xmlLen=483 hash=4d711693db205677 root=options
XMLPROBE_OK pattern=getserializer-cached-repeat ms=10 optionsXmlLen=483 optionsHash=4d711693db205677 locXmlLen=239 locHash=c146bdf92a827d1c
XMLPROBE_OK pattern=vector2-subclass ms=24 xmlLen=197 hash=ce5dc00580a4e2b7 head=<?xml version="1.0" encoding="utf-16"?> <ProbeVector2 xmlns:xsi="http://www.w3.o...
XMLPROBE_OK pattern=dictionary-wrapper ms=56 xmlLen=492 hash=87815871fc0a7835 rootXmlLen=112 rootHash=5063fd7047c4dbd5
XMLPROBE_FAIL pattern=dictionary-direct-root ms=10 System.InvalidOperationException: There was an error generating the XML document. [stack: at System.Xml.Serialization.XmlSerializer.Serialize(XmlWriter xmlWriter, Object o, XmlSerializerNamespaces namespaces, String encodingStyle, String id) at System.Xml.Serialization.XmlSerializer.Serialize(XmlWriter xmlWriter, Object o, XmlSerializerNamespaces namespaces, String encodingStyle) at System.Xml.Serialization.XmlSerializer.Serialize(XmlWriter xmlWriter, Object o, XmlSerializerNamespaces namespaces)] <- System.NotSupportedException: The type {0} is not supported because it implements IDictionary., System.Collections.Generic.Dictionary`2[[System.String, System.Private.CoreLib, Version=9.0.0.0, Culture=neutral, PublicKeyToken=7cec85d7bea7798e],[System.Int32, System.Private.CoreLib, Version=9.0.0.0, Culture=neutral, PublicKeyToken=7cec85d7bea7798e]] [stack: at System.Xml.Serialization.TypeScope.GetDefaultIndexer(Type , String ) at System.Xml.Serialization.TypeScope.GetCollectionElementType(Type , String ) at System.Xml.Serialization.TypeScope.ImportTypeDesc(Type , MemberInfo , Boolean )]
XMLPROBE_FAIL pattern=dictionary-direct-member ms=4 System.InvalidOperationException: There was an error generating the XML document. [stack: at System.Xml.Serialization.XmlSerializer.Serialize(XmlWriter xmlWriter, Object o, XmlSerializerNamespaces namespaces, String encodingStyle, String id) at System.Xml.Serialization.XmlSerializer.Serialize(XmlWriter xmlWriter, Object o, XmlSerializerNamespaces namespaces, String encodingStyle) at System.Xml.Serialization.XmlSerializer.Serialize(XmlWriter xmlWriter, Object o, XmlSerializerNamespaces namespaces)] <- System.InvalidOperationException: There was an error reflecting type '{0}'., XmlProbe.DirectDictionaryHolder [stack: at System.Xml.Serialization.XmlReflectionImporter.ImportTypeMapping(TypeModel , String , ImportContext , String , XmlAttributes , Boolean , Boolean , RecursionLimiter ) at System.Xml.Serialization.XmlReflectionImporter.ImportTypeMapping(TypeModel , String , ImportContext , String , XmlAttributes , RecursionLimiter ) at System.Xml.Serialization.XmlReflectionImporter.ImportElement(TypeModel , XmlRootAttribute , String , RecursionLimiter )] <- System.NotSupportedException: Cannot serialize member {0} of type {1}, because it implements IDictionary., XmlProbe.DirectDictionaryHolder.StringMap, System.Collections.Generic.Dictionary`2[[System.String, System.Private.CoreLib, Version=9.0.0.0, Culture=neutral, PublicKeyToken=7cec85d7bea7798e],[System.Int32, System.Private.CoreLib, Version=9.0.0.0, Culture=neutral, PublicKeyT... [stack: at System.Xml.Serialization.TypeScope.GetDefaultIndexer(Type , String ) at System.Xml.Serialization.TypeScope.GetCollectionElementType(Type , String ) at System.Xml.Serialization.TypeScope.ImportTypeDesc(Type , MemberInfo , Boolean )]
XMLPROBE_OK pattern=farmer-extra-types ms=15 xmlLen=530 hash=4c3048b656992fe6 root=Farmer
XMLPROBE_OK pattern=background-thread ms=362 mainXmlLen=1204 mainHash=13634cf4b7e43890
XMLPROBE_SUMMARY pass=8 fail=2
XMLPROBE_DONE
xml-probe: managed Main returned
Terminating application
```

(The `Head(..., 350)` helper in `XmlProbe.Program.DescribeException` truncates each exception message
to 350 characters, which is why the `dictionary-direct-member` `NotSupportedException` text ends in
`PublicKeyT...`; `final-xml-probe.log` holds the same line verbatim.)

Notes:
- All OK lines have the exact same `xmlLen`/`hash` as the two desktop runs (§6) — the reflection
  serializer emits character-for-character identical XML to the dynamic generated serializer.
- The `{0}`/`{1}` placeholders in the two mono-nx `NotSupportedException` messages are un-substituted
  format strings (a cosmetic SR/format difference on mono-nx; desktop prints the filled-in message).
  Exception types, nesting (`InvalidOperationException` → … → `NotSupportedException`) and failing
  member names match the desktop runs.
- No stack frame of the reflection serializer appears in the OK lines (no failure); the FAIL stack
  frames show `System.Private.Xml` method names in the same shape as desktop (`XmlSerializer.Serialize`,
  `TypeScope.*`, `XmlReflectionImporter.*`), i.e. `System.Private.Xml.dll` symbols are present in the
  AOT image and unwinding works.

---

## 5. Why it works — BCL and runtime analysis

### 5.1 The mono-nx BCL is dotnet/runtime's .NET 9 `System.Private.Xml`

`/opt/mono-nx-sdk/dotnet_runtime/artifacts/bin/runtime/net9.0-libnx-Debug-arm64/` contains 168
framework DLLs, including `System.Private.Xml.dll` (3,985,920 B), `System.Xml.XmlSerializer.dll`,
`System.Xml.ReaderWriter.dll`, etc. (facades). The type list of the libnx `System.Private.Xml.dll`
(1,361 types) contains dotnet/runtime's .NET 9 serializer implementation:
`System.Xml.Serialization.ReflectionXmlSerializationReader` (+ `ReflectionXmlSerializationWriter`),
`TempAssembly`, `Compiler`, `CodeGenerator`, `CodeGenerator+WhileState`, `ArgBuilder`,
`XmlSerializationILGen`-family helper types, etc. — i.e. the same implementation as desktop
.NET 9, including the `ReflectionXmlSerializationReader/Writer` fallback.

The SDK contains no Mono mcs class libraries and no `sgen`/pre-generated `XmlSerializers.dll`
(`find /opt/mono-nx-sdk -iname '*sgen*'` and `'*XmlSerial*'` only matched headers and
`System.Xml.XmlSerializer.dll`).

### 5.2 `XmlSerializer` picks `ReflectionOnly` when `RuntimeFeature.IsDynamicCodeSupported` is false

Decompiled from the SDK's libnx `System.Private.Xml.dll` with `ilspycmd 11.2`
(scratch `...\xml-probe\ilspy-xmlserializer.cs`, `ilspy-tempassembly.cs`, `ilspy-rxreader.cs`,
`ilspy-rxwriter.cs`):

- `ilspy-xmlserializer.cs:68`: `private static SerializationMode s_mode = SerializationMode.ReflectionAsBackup;`
- `ilspy-xmlserializer.cs:102-112`:

  ```csharp
  internal static SerializationMode Mode
  {
      get { return (!RuntimeFeature.IsDynamicCodeSupported) ? SerializationMode.ReflectionOnly : s_mode; }
      set { s_mode = value; }
  }
  ```

- `XmlSerializer(Type, string)` (`:236-288`): builds the mapping; when
  `Mode == SerializationMode.ReflectionOnly` it returns at `:248-251` **before** touching
  `s_cache` / `TempAssembly`:

  ```csharp
  if (Mode == SerializationMode.ReflectionOnly)
  {
      return;
  }
  _tempAssembly = s_cache[defaultNamespace, type];
  ...
  ```
- `XmlSerializer(Type, XmlAttributeOverrides, Type[] extraTypes, XmlRootAttribute, string, string)`
  (`:291-301`, the `extraTypes[]` ctor used by `SaveGame..cctor`): always builds the mapping with
  `GenerateXmlTypeMapping` → `XmlReflectionImporter` (+ `IncludeType(extraTypes[i])` at `:304-315`),
  then only creates the temp assembly when not in reflection-only mode:

  ```csharp
  _mapping = GenerateXmlTypeMapping(type, overrides, extraTypes, root, defaultNamespace);
  if (Mode != SerializationMode.ReflectionOnly)
  {
      _tempAssembly = GenerateTempAssembly(_mapping, type, defaultNamespace, location);
  }
  ```
- `Serialize(...)` (`:386-422`) and `Deserialize(...)` (`:481-518`): the first non-primitive branch is
  `ShouldUseReflectionBasedSerialization(_mapping) || _isReflectionBasedSerializer` →
  `SerializeUsingReflection` (`new ReflectionXmlSerializationWriter(mapping, ...).WriteObject(o)`) /
  `DeserializeUsingReflection` (`new ReflectionXmlSerializationReader(mapping, ...).ReadObject()`).
  `ShouldUseReflectionBasedSerialization` (`:528-531`) is
  `Mode == SerializationMode.ReflectionOnly || (mapping?.IsSoap ?? false)`.
- The dynamic path that would require Reflection.Emit is `TempAssembly(XmlMapping[], Type[], ...)`
  (`ilspy-tempassembly.cs:63-92`): it unconditionally calls `GenerateRefEmitAssembly(xmlMappings,
  types)` (`:78`) → `CodeGenerator`/`XmlSerializationILGen` (`System.Reflection.Emit`). It is never
  reached when `IsDynamicCodeSupported == false`. `s_mode` stays `ReflectionAsBackup` but only
  matters when `IsDynamicCodeSupported` is true.

### 5.3 Mono's AOT runtime reports `IsDynamicCodeSupported == false` via an intrinsic

`System.Private.CoreLib.dll` in `mono/libnx.arm64.Debug` decompiles `RuntimeFeature` as:

```csharp
[FeatureSwitchDefinition("System.Runtime.CompilerServices.RuntimeFeature.IsDynamicCodeSupported")]
public static bool IsDynamicCodeSupported
{
    [Intrinsic]
    get;
} = !AppContext.TryGetSwitch("System.Runtime.CompilerServices.RuntimeFeature.IsDynamicCodeSupported", out var flag) || flag;
```

The IL initializer alone would yield `true` unless the AppContext switch is set — but on mono-nx the
probe logged `IsDynamicCodeSupported=False ... appContextSwitchDefined=False`. Mono's runtime
compiler handles the `[Intrinsic]` getter itself: the static archive
`artifacts/obj/mono/libnx.arm64.Debug/out/lib/libmonosgen-2.0.a` contains member
`intrinsics.c.obj`, whose string table embeds `RuntimeFeature`, `get_IsDynamicCodeSupported`,
`get_IsDynamicCodeCompiled`, `get_IsHardwareAccelerated` (the Mono intrinsics name table). On the
AOT-only libnx Mono runtime (`MONO_AOT_MODE_FULL`, no interpreter/JIT) the intrinsic evaluates to
`false`, so `RuntimeFeature.IsDynamicCodeSupported`/`IsDynamicCodeCompiled` are both `false` in the
probe. (Desktop CoreCLR evaluates both to `true`; a desktop x64 run with runtimeconfig
`"System.Runtime.CompilerServices.RuntimeFeature.IsDynamicCodeSupported": false` behaves like
mono-nx — §6.)

### 5.4 The reflection serializer path contains no dynamic code emission

Decompiled the reflection writer/reader from the same libnx `System.Private.Xml.dll`:

- `ReflectionXmlSerializationWriter` (1,238 decompiled lines): zero occurrences of
  `Reflection.Emit`, `TypeBuilder`, `AssemblyBuilder`, `DynamicMethod`, `Expression.` or `.Compile(`;
  it uses `XmlWriter` + `FieldInfo.GetValue`/`PropertyInfo.GetValue`/`MemberInfo` maps.
- `ReflectionXmlSerializationReader` (1,844 decompiled lines): same zero occurrences except one
  generic-method path at `ilspy-rxreader.cs:645`:

  ```csharp
  MethodInfo method = typeof(ReflectionXmlSerializationReaderHelper).GetMethod("GetSetMemberValueDelegateWithType", BindingFlags.Static | BindingFlags.Public);
  MethodInfo methodInfo = method.MakeGenericMethod(o.GetType(), type2);
  Func<MemberInfo, ReflectionXmlSerializationReaderHelper.SetMemberValueDelegate> func = methodInfo.CreateDelegate<...>();
  ```

  (`MakeGenericMethod` + `CreateDelegate` for member setters; no IL emission.) This ran for the
  probe's value-type/nullable/enum/struct members and succeeded under AOT (8/8 patterns).
- `TempAssembly.LoadGeneratedAssembly` (`ilspy-tempassembly.cs:113-190`) is only for pre-generated
  `*.XmlSerializers.dll` and is not called in `ReflectionOnly` mode.

---

## 6. Cross-runtime comparison (x64 baselines)

Same `xml-probe.dll` (SDK 9.0.102 build) run with the container's x64 .NET 9.0.1 runtime
(`x64-both.log`): default runtimeconfig (`IsDynamicCodeSupported=True`, dynamic `TempAssembly`
generation) and a copy whose runtimeconfig sets
`"System.Runtime.CompilerServices.RuntimeFeature.IsDynamicCodeSupported": false`
(`IsDynamicCodeSupported=False`, reflection-only, `appContextSwitchDefined=True`).

```text
=== x64 dynamic (default runtimeconfig) ===
XMLPROBE_INFO IsDynamicCodeSupported=True IsDynamicCodeCompiled=True appContextSwitchDefined=False appContextSwitchValue=unset
XMLPROBE_OK pattern=simple-attributes ms=80 xmlLen=1204 hash=13634cf4b7e43890 root=SaveGame
XMLPROBE_OK pattern=extra-types ms=20 xmlLen=842 hash=46de03fce40a4d8f root=worldState
XMLPROBE_OK pattern=getserializer-type-variable ms=8 type=ProbeOptions xmlLen=483 hash=4d711693db205677 root=options
XMLPROBE_OK pattern=getserializer-cached-repeat ms=8 optionsXmlLen=483 optionsHash=4d711693db205677 locXmlLen=239 locHash=c146bdf92a827d1c
XMLPROBE_OK pattern=vector2-subclass ms=4 xmlLen=197 hash=ce5dc00580a4e2b7 ...
XMLPROBE_OK pattern=dictionary-wrapper ms=12 xmlLen=492 hash=87815871fc0a7835 rootXmlLen=112 rootHash=5063fd7047c4dbd5
XMLPROBE_FAIL pattern=dictionary-direct-root ... System.NotSupportedException: The type System.Collections.Generic.Dictionary`2[...] is not supported because it implements IDictionary.
XMLPROBE_FAIL pattern=dictionary-direct-member ... System.InvalidOperationException: There was an error reflecting type 'XmlProbe.DirectDictionaryHolder'. <- ...
XMLPROBE_OK pattern=farmer-extra-types ms=12 xmlLen=530 hash=4c3048b656992fe6 root=Farmer
XMLPROBE_OK pattern=background-thread ms=0 mainXmlLen=1204 mainHash=13634cf4b7e43890
XMLPROBE_SUMMARY pass=8 fail=2

=== x64 reflection-only (runtimeconfig IsDynamicCodeSupported=false) ===
XMLPROBE_INFO IsDynamicCodeSupported=False IsDynamicCodeCompiled=False appContextSwitchDefined=True appContextSwitchValue=False
... same 8 OK lines with the same hashes, same 2 dictionary-direct FAILs (exception chains wrapped
in InvalidOperationException "There was an error generating the XML document." because the importer
is deferred to Serialize in reflection-only mode, as on mono-nx) ...
```

Equality of all nine hash values across mono-nx AOT, x64 dynamic and x64 reflection-only confirms
that Stardew's save XML on mono-nx will be identical to the desktop serializer output for these
shapes.

---

## 7. Workaround experiments

Not needed — the probe passes in its natural configuration. Two switch levers were verified anyway,
because they are the cheap options if a future runtime/BCL (Release/LLVM runtime, newer .NET BCL,
interpreter-enabled build) ever reports `IsDynamicCodeSupported=true`:

### W1 — ILLink link-time feature switch `System.Runtime.CompilerServices.RuntimeFeature.IsDynamicCodeSupported=false`

Built a scratch copy (`...\xml-probe\w1-src`) through the host branch with
`XMLPROBE_ILLINK_FEATURE=System.Runtime.CompilerServices.RuntimeFeature.IsDynamicCodeSupported=false`
(also exercises the `build.sh` host→container env forwarding): `W1HOSTEXIT=0`,
`w1-build.log`.

| Metric | Default probe | W1 feature switch |
|---|---|---|
| Trimmed DLLs | 22 | **21** (`System.Security.Cryptography.dll` dropped) |
| `System.Private.Xml.dll` trimmed | 1,345,024 B | **1,048,064 B** |
| `System.Private.CoreLib.dll` trimmed | 2,788,864 B | 2,737,152 B |
| `System.Linq.Expressions.dll` trimmed | 474,624 B | 314,368 B |
| `System.Text.RegularExpressions.dll` trimmed | 196,608 B | 192,000 B |
| AOT objects total | 119,734,336 B | **99,253,960 B** |
| NRO | 96,736,440 B | **87,370,336 B** (SHA-256 `92C66F13B89A4789794F1F12B10CC8D8B4828C51DA720B615F231708FEE5C82E`) |
| NeXium run | 8 pass / 2 fail, hashes above | **8 pass / 2 fail, identical hashes** (`final-w1-xml-probe.log`, `final-w1-nexium.log`) |

Mechanism check: decompiling the W1-trimmed `System.Private.CoreLib.dll` shows the `RuntimeFeature`
type was removed entirely (ILLink substituted the property getter with constant `false` and trimmed
the dead type/methods); the trimmed `System.Private.Xml.dll` lost 297 KB of now-dead dynamic
codegen (`TempAssembly`/`Compiler`/ILGen) reachable only when `Mode != ReflectionOnly`.
The W1 NRO booted in NeXium with `IsDynamicCodeSupported=False ... appContextSwitchDefined=False`
and the same pass/fail/hashes. (Since the natural runtime already returns `false`, the boot proves
the trimmed BCL still works; the switch's value is trimming the codegen path and forcing
reflection-only on any runtime that would otherwise return `true`.)

### W2 — runtime `AppContext.SetSwitch` before first `RuntimeFeature` read

Probe build variant `-p:DefineConstants=XMLPROBE_FORCE_REFLECTION` calls
`AppContext.SetSwitch("System.Runtime.CompilerServices.RuntimeFeature.IsDynamicCodeSupported", false)`
at the top of `Main` before `RuntimeFeature` is touched. Compiled and run on x64
(`w2-src`, `run-w2.sh`): `IsDynamicCodeSupported=False IsDynamicCodeCompiled=False
appContextSwitchDefined=True appContextSwitchValue=False`, 8 pass / 2 fail, identical hashes.
Not needed on mono-nx (already `False`; the AOT intrinsic likely ignores the switch). This is the
fallback if the BCL must not be re-trimmed.

### Other options (only if reflection mode ever fails for a Stardew type)

1. **Pre-generated serializers (`sgen` / `*.XmlSerializers.dll`)**: the mono-nx SDK has no `sgen`
   tool; `TempAssembly.LoadGeneratedAssembly` would load `<Assembly>.XmlSerializers[.<hash>].dll`
   from the game folder and needs an `XmlSerializerContract` with `CanSerialize`; cross-building it
   and shipping it in RomFS is high effort and unneeded now.
2. **Replace `XmlSerializer` in saves with a hand-written/reflection-less serializer or
   Newtonsoft.Json** (already patched for late-bound AOT): high effort/risk (changes save format or
   requires conversion of every save type); only as a last resort for a specific failing type, not
   the whole save graph.
3. **Patch `System.Private.Xml.dll` `XmlSerializer.Mode` setter**: `Mode` is `internal static`; not
   reachable without reflection and fragile — not recommended when W1/W2 exist.

---

## 8. Impact on Stardew

- **Startup.** `Options..ctor` → `SaveSerializer.GetSerializer(typeof(Options))` →
  `new XmlSerializer(typeof(Options))`; `Game1.InitializeSerializers` (background thread via
  `DoThreadedInitTask`) → `GetSerializer(typeof(Farmer))` + `GetSerializer(typeof(StartupPreferences))`;
  `SaveGame..cctor` creates 5 serializers with `extraTypes[]`. All of these are construction-only
  (reflection importer builds the type mappings; no IL generation, no dynamic assembly). Probe
  patterns `getserializer-type-variable`, `getserializer-cached-repeat`, `farmer-extra-types`,
  `extra-types`, `background-thread` cover them and pass. Serializer creation runs off the applet
  exit path; no process-level dynamic-code dependency appears.
- **Save / load.** `SaveSerializer.Serialize/Deserialize` and `SerializeFast/DeserializeFast` call
  `XmlSerializer.Serialize/Deserialize` → `ReflectionXmlSerializationWriter/Reader`; probe
  `simple-attributes` (attribute/field/property/nested/List/array/enum/nullable/XmlIgnore graph)
  passes with byte-identical XML. The two direct-`Dictionary` failures are BCL semantics (Stardew's
  `SerializableDictionary` wrapper passes in `dictionary-wrapper`).
- **`Vector2Serializer`.** `StardewValley.SaveSerialization.Vector2Serializer` (decompiled from
  `Stardew Valley.dll`: `: base(typeof(Vector2))` + `CreateReader/CreateWriter/CanDeserialize/Serialize/Deserialize`
  overrides) matches probe `vector2-subclass`. Note: in the tested BCL (both dynamic and
  reflection-only modes) the base-class path uses the generated/reflection writer for the struct's
  public `X`/`Y` fields rather than the subclass `CreateWriter` override (the probe's custom writer
  would emit `<Vector2>`; the actual output was `<ProbeVector2>` in both modes, same length/hash).
  Round-trip works and desktop dynamic ↔ mono-nx reflection output is byte-identical.
- **`BmFont` (CJK/Russian fonts).** `BmFont.XmlSourceReader.Read` is just
  `new XmlSource(input.ReadString())` (no serializer); `BmFont.FontLoader.Load` does
  `new XmlSerializer(typeof(FontFile))` + `Deserialize(new StringReader(xml))` — `FontFile` uses
  `[XmlRoot("font")]`, `[XmlElement]`, `[XmlArray]`/`[XmlArrayItem]`, and `FontChar` etc. use
  `[XmlAttribute]` properties: exactly the `simple-attributes` shape, which passes. AOT'ing
  `BmFont.dll` with its type metadata intact is sufficient.
- **Caveats / risks.**
  1. **Metadata is mandatory.** Reflection mode needs every serialized field/property/attribute at
     runtime. Baked game assemblies are fine, but any trimmer or GamePatcher pass that removes
     members breaks saves (the probe needed `illink.descriptors.xml` for `Xml-probe`). Preserve all
     save/Options/BmFont types.
  2. **AOT generic instantiations.** `ReflectionXmlSerializationReader` uses
     `MakeGenericMethod(o.GetType(), memberType)` + `CreateDelegate` per member type
     (`ilspy-rxreader.cs:645`). Probe types (classes, struct, nullable value types, enum,
     `List<T>`, arrays, `IXmlSerializable` wrapper, derived entities) all worked; the real
     `SaveGame`/`Farmer`/`GameLocation` graphs are far larger (nested generics, `Color`/`Point`/
     `Rectangle`, custom collections). Verify a real new-game + save + load on hardware and watch
     for AOT generic/missing-method failures.
  3. **Performance.** First construction of `XmlSerializer(typeof(ProbeSave))` (~12 types) took
     810 ms emulated on NeXium (vs 80 ms x64 dynamic / 36 ms x64 reflection); save XML length 1.2 KB.
     Reflection mode does more reflection per member at (de)serialization time and `SaveGame` has
     many more types, so startup (`Options..ctor`, `InitializeSerializers`) and save/load latency
     must be measured on real hardware; Stardew already caches serializers in
     `SaveSerializer._serializerLookup` and initializes on a background thread.
  4. **Threading.** Background-thread serializer creation + round-trip while the main thread
     serializes passed (`background-thread`, 362 ms emulated).

---

## 9. Recommended next steps (ranked by effort/risk)

1. **No XmlSerializer work needed now.** Proceed with save/startup as-is; the natural mono-nx
   runtime selects the reflection serializer path and matches desktop XML byte-for-byte.
2. **Add an in-game smoke check on hardware:** boot, open Options, start a new game (triggers
   `SaveGame..cctor`/`InitializeSerializers`), save, exit, reload; use the probe as the baseline
   for any failure. Time `SaveSerializer.GetSerializer(typeof(Farmer))`/`SaveGame` construction.
3. **Low-cost hardening (optional):** pass
   `--feature System.Runtime.CompilerServices.RuntimeFeature.IsDynamicCodeSupported false` to the
   Stardew ILLink step. Verified in W1: trims the dead ILGen path (System.Private.Xml 1,345,024 →
   1,048,064 B; −20.5 MB AOT objects; −9.4 MB NRO) and forces reflection-only even if a future
   Release/LLVM or interpreter build reports dynamic code support; W1 probe booted identically in
   NeXium.
4. **Preserve metadata:** keep all game assembly fields/properties/attributes; do not trim
   `Stardew Valley.dll`, `BmFont.dll`, or save-related types. If any companion assembly is trimmed,
   add an ILLink descriptor like `native/xml-probe/illink.descriptors.xml`.
5. **If a real save type later fails reflection mode** (unlikely): first try W2
   (`AppContext.SetSwitch` before first `XmlSerializer` use, or the ILLink switch), then a targeted
   hand-written `IXmlSerializable`/custom serializer for that type (as Stardew already does for
   `Vector2`), and only as a last resort replace the save serializer (e.g. Newtonsoft.Json/other).
   `sgen` is not available in the mono-nx SDK, so pre-generated serializer assemblies are not a
   quick option.

---

## 10. Evidence trail

| Item | Path |
|---|---|
| Repo sources (new) | `native/xml-probe/` (`App/App.csproj`, `App/Program.cs`, `App/ProbeTypes.cs`, `illink.descriptors.xml`, `main.c`, `aot_config.ini`, `global.json`, `build.sh`, `shared/`, `README.md`, `.gitignore`) |
| Repo doc (new) | `docs/research/xmlserializer-aot.md` |
| Probe build outputs (git-ignored) | `native/xml-probe/build/` (`trimmed/`, `aot/*.o`, `aot/mono_aot.log`, `aot/aot-times.txt`, `mono_symbols.h`, `illink.log`, `xml-probe.elf`, `xml-probe.map`, `romfs/`), `native/xml-probe/out/xml-probe.nro` (96,736,440 B, SHA-256 `3AA0219E…75F0F`) |
| Scratch workspace | `C:\Users\DreadLord\AppData\Local\Temp\opencode\xml-probe\` |
| Final probe log (NeXium) | `...\xml-probe\final-xml-probe.log` (= `nexium-data\sdmc\switch\StardewMAPI-nx\xml-probe.log`) and `final-nexium.log` (`nexium-data\logs\nexium-20261220-055645.log`) |
| x64 baselines | `...\xml-probe\x64-both.log`, `x64-dynamic\`, `x64-reflect\` (runtimeconfig switch), `run-x64-both.sh` |
| W1 (link-time feature switch) | `...\xml-probe\w1-src\` (built via host branch with `XMLPROBE_ILLINK_FEATURE`), `w1-build.log`, `final-w1-xml-probe.log`, `final-w1-nexium.log` (`nexium-data-w1\…`), `w1-src\build\trimmed-feat\` (from `test-illink-feature.sh`) |
| W2 (runtime AppContext switch) | `...\xml-probe\w2-src\`, `run-w2.sh` (x64 run only) |
| Build logs | `...\xml-probe\host-build.log` (final host-branch build, `HOSTEXIT=0`), `repo-build.log` (earlier direct-container build with the pre-hash probe) |
| Decompiled BCL | `...\xml-probe\ilspy-xmlserializer.cs`, `ilspy-tempassembly.cs`, `ilspy-rxwriter.cs`, `ilspy-rxreader.cs`, `ilspy-compiler.cs`, `types-libnx.txt`, `bmfont-*.cs`; DLL copies in `...\xml-probe\sdk-dlls\` (`System.Private.Xml.dll` + libnx/x64 `System.Private.CoreLib.dll`) |
| SDK/DLL inspection scripts | `...\xml-probe\inspect-sdk.sh`, `inspect-sdk2.sh`, `inspect-mono.sh`, `inspect-mono2.sh`, `inspect-mono3.sh`, `inspect-libs.sh`, `copy-dlls.sh`, `test-illink.sh`, `test-illink-feature.sh` |
| NeXium harness | `...\xml-probe\run-nexium-xmlprobe.ps1` |
| NeXium state | `%APPDATA%\NeXium\NRO\` empty before and after (migrated `xml-probe.nro` copies deleted); no `nexium.exe` processes left |

Reference docs: `docs/research/smapi-aot.md` (G10/XmlSerializer verify item), `docs/research/game-patcher-v2.md`
§4.1 (8 creation sites, `BmFont.XmlSourceReader`), `docs/research/hello-aot-nro.md` (AOT recipe,
NeXium traps), `docs/research/xnb-effects-audit.md` (`BmFont.XmlSourceReader` XNB readers).

No commit/push was performed; other agents' files (`scripts\stage_aot.sh`, `native\mgruntime`,
`src\*`, `docs\research\aot-trampolines.md`) were not touched.
