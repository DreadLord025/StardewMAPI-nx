# save-format-bench

Prototype harness for `docs/research/save-format-design.md`.

- `xml_to_json.py <save.xml>` — converts a Stardew main save XML to an equivalent compact UTF-8 JSON and prints
  raw/zlib sizes (arguments are the two real hardware saves; paths are hard-coded to the research scratch dir —
  adjust `root`/`out` before reuse). Uses Python's standard `xml.etree.ElementTree` + `zlib`.
- `floors/` — .NET 11 console benchmark: `XmlReader` vs `Utf8JsonReader` token/value scan and `XmlWriter` vs
  `Utf8JsonWriter` emit over the same real-save op stream (`new-save.xml` / `new-save.json`, produced by the script).
  Run `dotnet run -c Release --project floors -- <dir-with-new-save.xml-and-new-save.json>`.
  `floors/run.log` is the recorded output.

Scratch-only benchmarks referenced by the doc (not committed): Newtonsoft.Json vs System.Text.Json synthetic graph
(`jsonnet-bench-run.log` is the recorded output), trimmed `System.Text.Json` size probe, and the JSON files.
