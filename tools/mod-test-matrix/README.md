# Mod test matrix (M1-M5)

Host-side synthetic mod matrix for the SMAPI no-JIT pipeline (analyzer, Patcher, Baking, `stage_patch.sh`,
`stage_bake.sh`, SaveSerialization generator + runtime probes). No mod binaries are committed: fixture sources
under `fixtures/` are compiled into a temp workspace on every run.

```bash
# from Git Bash / bash on the host (desktop Stardew Valley 1.6.15 install + .NET 11 SDK + python3 required)
tools/mod-test-matrix/run-matrix.sh --workdir /c/Users/DreadLord/AppData/Local/Temp/modtest-run
```

The runner prints one `PASS`/`FAIL` line per check, writes `<workdir>/results.tsv` and tool logs under
`<workdir>/logs/`, and exits non-zero if any check fails. `probes/MatrixProbe` contains the host runtime
probes (HarmonyPlanRegistry lookup, baked catalog load/proxy registration, 0Harmony facade binding, execution
of the Patcher-patched synthetic target, saved-object round-trip through the generated `SaveSerialization.dll`).

Matrix, recorded results, fixed bugs, remaining gaps and the final hardware checklist:
[`docs/research/mod-test-matrix.md`](../../docs/research/mod-test-matrix.md).
