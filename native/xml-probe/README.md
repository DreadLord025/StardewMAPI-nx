# XmlSerializer Mono AOT probe (`native/xml-probe`)

A .NET 9 console app compiled ahead-of-time with the mono-nx SDK (rel-3) and
linked into a Switch homebrew NRO, modeled on `native/hello`. It answers one
question: does the BCL `System.Xml.Serialization.XmlSerializer` work under
mono-nx **full AOT** (`MONO_AOT_MODE_FULL`, no JIT, no interpreter)?

**Result: yes.** On mono-nx `RuntimeFeature.IsDynamicCodeSupported` is `false`
(Mono's AOT intrinsic), so `XmlSerializer` selects its
`SerializationMode.ReflectionOnly` path (`ReflectionXmlSerializationReader` /
`ReflectionXmlSerializationWriter`) and all Stardew-shaped serializer patterns
round-trip successfully with byte-identical XML to a desktop runtime. See
`docs/research/xmlserializer-aot.md` for the full evidence, log excerpts and
BCL analysis.

## Patterns probed

| Pattern | What it covers |
|---|---|
| `simple-attributes` | `new XmlSerializer(typeof(T))` over `[XmlRoot]`/`[XmlType]`/`[XmlElement]`/`[XmlArray]`/`[XmlArrayItem]`/`[XmlIgnore]`/`[XmlAttribute]`, fields + properties, nested classes, `List<T>`, arrays, enums, nullable value types |
| `extra-types` | `new XmlSerializer(typeof(Root), extraTypes[])` with polymorphic derived entities (SaveGame..cctor shape) |
| `getserializer-type-variable` | `GetSerializer(Type)` with a `Type` variable (SaveSerializer / Options..ctor shape) |
| `getserializer-cached-repeat` | cached serializer reuse, repeated serialize, `XmlSerializer.s_cache` |
| `vector2-subclass` | `XmlSerializer` subclass with `base(typeof(Vector2))` + custom `CreateReader`/`CreateWriter`/`Serialize`/`Deserialize` (Stardew `Vector2Serializer` shape) |
| `dictionary-wrapper` | `IXmlSerializable` dictionary wrapper (`SerializableDictionary<TKey,TValue>` shape) + `[XmlIgnore]` dictionary |
| `dictionary-direct-root`, `dictionary-direct-member` | `XmlSerializer(typeof(Dictionary<,>))` / dictionary members — **expected FAIL**: the BCL `XmlSerializer` does not support `IDictionary` types on any platform (baseline desktop runs fail identically) |
| `farmer-extra-types` | `new XmlSerializer(typeof(Farmer), new[]{ Item, Tool })` |
| `background-thread` | serializer creation + round-trip on a background `Thread` while the main thread serializes (Game1.InitializeSerializers shape) |

Output lines are `XMLPROBE_INFO ...`, `XMLPROBE_OK pattern=... ms=... xmlLen=... hash=...`,
`XMLPROBE_FAIL pattern=... <exception chain>`, `XMLPROBE_SUMMARY pass=N fail=M`, `XMLPROBE_DONE`.

## Layout

| Path | Purpose |
|---|---|
| `App/App.csproj`, `App/Program.cs`, `App/ProbeTypes.cs` | Managed probe (`net9.0`, assembly name `xml-probe`) |
| `global.json` | Pins .NET SDK 9.0.102 inside this folder (matches the toolchain image) |
| `illink.descriptors.xml` | Preserves the probe's serialized type graph from ILLink trimming |
| `main.c` | Launcher copied from `native/hello/main.c`: mounts RomFS, registers the AOT modules, runs `mono_jit_exec` in `MONO_AOT_MODE_FULL`, cleans up, exits |
| `aot_config.ini` | mono-nx launcher config staged into RomFS (`default_assembly = /xml-probe.dll`, `file_io_redirect = sdmc:/switch/StardewMAPI-nx/xml-probe.log`, `exit_process_on_end = true`) |
| `shared/` | Copied verbatim from `native/hello/shared` (exelix11/mono-nx launcher helpers, MIT; inih, BSD-3-Clause; see `shared/README.md`) |
| `build.sh` | Reproducible build: re-executes itself in `stardewmapi-nx-toolchain:20260219-rel3` when run on the host |
| `out/xml-probe.nro` | Build output (git-ignored) |

## Build

```sh
bash native/xml-probe/build.sh
```

Host side re-execs the pinned toolchain image with this directory mounted at
`/work`. Container side: `dotnet build` → ILLink trim (22 DLLs; the probe adds
`--feature System.Xml.XmlResolver.IsNetworkingEnabledByDefault false` so the
unused `XmlUrlResolver` → `System.Net.*` stack is trimmed and no OpenSSL
P/Invokes reach the link) → `mono-aot-cross --aot=full,static,direct-icalls,direct-pinvoke`
for every trimmed DLL → RomFS staging → launcher compile/link →
`nacptool` + `elf2nro` → `out/xml-probe.nro` (~96.7 MB, mostly the 32 MB
`icudt77l.dat` + CoreLib/System.Private.Xml/Linq.Expressions AOT objects).

Optional container-side overrides (also forwarded by the host branch):
`XMLPROBE_AOT_FLAGS`, `XMLPROBE_DOTNET_PROPS` (e.g.
`-p:DefineConstants=XMLPROBE_FORCE_REFLECTION`), `XMLPROBE_ILLINK_FEATURE`
(e.g. `System.Runtime.CompilerServices.RuntimeFeature.IsDynamicCodeSupported=false`).

## Run in NeXium 0.1.0

Create `<NEXIUM_DATA_ROOT>\sdmc\switch\StardewMAPI-nx` beforehand, set
`NEXIUM_DATA_ROOT` to a scratch directory, `NEXIUM_DIAG=lite`,
`NEXIUM_LOG_LEVEL=debug`, and start `nexium.exe` with `out/xml-probe.nro`.
Managed output lands in
`<NEXIUM_DATA_ROOT>\sdmc\switch\StardewMAPI-nx\xml-probe.log`; once it ends
with `XMLPROBE_DONE` the guest sleeps in the applet-exit path (NeXium never
terminates it), so kill the emulator process. Delete the migrated
`%APPDATA%\NeXium\NRO\xml-probe.nro` afterwards (NeXium copies the NRO there
and would otherwise serve a stale copy's RomFS on the next boot; see
`docs/research/hello-aot-nro.md` §5).

## Attribution

Copied from `native/hello`: `shared/` contains code from
[exelix11/mono-nx](https://github.com/exelix11/mono-nx) (MIT, Copyright (c)
2025 exelix; `shared/LICENSE`) and [benhoyt/inih](https://github.com/benhoyt/inih)
(BSD-3-Clause). `main.c` is derived from mono-nx's `native/aot/source/main.c`
via `native/hello/main.c`.
