# Optional Switch assets overlay (`assets/switch`)

This folder is an **optional local overlay** for `scripts/stage_prepare.sh`
(`--overlay PATH` / `STARDEWMAPI_NX_OVERLAY_DIR`, default `<repo>/assets/switch`).
No game assets are shipped here: Stardew Valley content, mods and console keys stay
on your machine and are never committed.

A build without any overlay is fully supported:

- Switch controller glyphs already exist inside the desktop
  `Content/LooseSprites/ControllerMaps*.xnb` (band 2), and GamePatcher's
  `switch-controller-glyphs` pass selects/remaps them at build time for every
  locale. The `switch-osk` pass handles the system keyboard, `nsp-content-root`
  and `json-saves` handle NSP content/saves.
- If you want the asset-only glyph variant (band 0 = Switch band in
  `ControllerMaps*.xnb`), generate a local `--user-content` overlay from your own
  desktop Content with `StardewMAPI.Nx.SwitchAssets.Cli glyphs` (see
  `docs/research/switch-glyphs-overlay.md`); do not commit the generated files.

If you do have local overrides, drop them into the proposed subdirectories; the
stage scripts merge whatever exists (missing subdirectories are ignored):

- `sdcard/`  - extra files for the SD payload
- `romfs/`   - extra files for the NRO/NSP RomFS
- `content/` - extra/overridden Content files
- `managed/` - extra/overridden managed assemblies (merged after the game set)
- `native/`  - extra/overridden native launcher files (e.g. `aot_config.ini`)
