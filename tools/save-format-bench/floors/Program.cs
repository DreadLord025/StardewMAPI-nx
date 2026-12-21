using System.Buffers;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Xml;

// Syntax-floor benchmark: how fast can a *typed* serializer at best read/write the real save when only the
// XML vs UTF-8 JSON syntax layer is measured (no object construction, no reflection)?
string dir = args.Length > 0 ? args[0] : @"C:\Users\DreadLord\AppData\Local\Temp\opencode\save-perf\format-research";
string xmlPath = Path.Combine(dir, "new-save.xml");
string jsonPath = Path.Combine(dir, "new-save.json");
byte[] xmlBytes = File.ReadAllBytes(xmlPath);
byte[] jsonBytes = File.ReadAllBytes(jsonPath);

const int Rounds = 9;
long sink = 0;

(long ms, long alloc) Measure(Action action)
{
    action(); // warm-up
    var times = new List<double>();
    long alloc = 0;
    for (int i = 0; i < Rounds; i++)
    {
        GC.Collect();
        long a0 = GC.GetAllocatedBytesForCurrentThread();
        var sw = Stopwatch.StartNew();
        action();
        sw.Stop();
        alloc = GC.GetAllocatedBytesForCurrentThread() - a0;
        times.Add(sw.Elapsed.TotalMilliseconds);
    }
    times.Sort();
    return ((long)Math.Round(times[Rounds / 2]), alloc);
}

// ---------- read floors ----------
long xmlReadTokens = 0, xmlReadTextLen = 0;
var xmlSettings = new XmlReaderSettings { IgnoreWhitespace = true, IgnoreComments = true, DtdProcessing = DtdProcessing.Prohibit, CloseInput = true };
var rXml = Measure(() =>
{
    using var stream = new MemoryStream(xmlBytes, writable: false);
    using var r = XmlReader.Create(stream, xmlSettings);
    long tokens = 0, textLen = 0;
    while (r.Read())
    {
        tokens++;
        switch (r.NodeType)
        {
            case XmlNodeType.Element:
                textLen += r.LocalName.Length;
                if (r.HasAttributes) { while (r.MoveToNextAttribute()) textLen += r.Value.Length; }
                break;
            case XmlNodeType.Text:
            case XmlNodeType.CDATA:
                string v = r.Value;
                textLen += v.Length;
                break;
        }
    }
    xmlReadTokens = tokens; xmlReadTextLen = textLen;
    sink += tokens + textLen;
});

long jsonReadTokens = 0, jsonReadTextLen = 0;
var jsonOptions = new JsonReaderOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };
var rJson = Measure(() =>
{
    var reader = new Utf8JsonReader(jsonBytes, jsonOptions);
    long tokens = 0, textLen = 0;
    while (reader.Read())
    {
        tokens++;
        switch (reader.TokenType)
        {
            case JsonTokenType.PropertyName:
                if (reader.ValueIsEscaped) textLen += reader.GetString()!.Length; else textLen += reader.ValueSpan.Length;
                break;
            case JsonTokenType.String:
                if (reader.ValueIsEscaped) textLen += reader.GetString()!.Length; else textLen += reader.ValueSpan.Length;
                break;
            case JsonTokenType.Number:
                textLen += reader.ValueSpan.Length;
                break;
        }
    }
    jsonReadTokens = tokens; jsonReadTextLen = textLen;
    sink += tokens + textLen;
});

// ---------- write floors: same logical op list (start element / text / end element) ----------
// Parse XML once into an op list (encoded: 0=start(nameId), 1=text(valueId), 2=end).
var names = new List<string>();
var values = new List<string>();
var nameIds = new Dictionary<string, int>(StringComparer.Ordinal);
var valueIds = new Dictionary<string, int>(StringComparer.Ordinal);
var ops = new List<int>(); // >=0: start(nameId+1); <= -2: text(-(valueId+2)); -1: end
using (var r = XmlReader.Create(new MemoryStream(xmlBytes, writable: false), xmlSettings))
{
    while (r.Read())
    {
        if (r.NodeType == XmlNodeType.Element)
        {
            if (!nameIds.TryGetValue(r.LocalName, out int id)) { id = names.Count; names.Add(r.LocalName); nameIds[r.LocalName] = id; }
            ops.Add(id + 1);
            if (r.HasAttributes)
            {
                while (r.MoveToNextAttribute()) { /* xsi:type handled as text for the floor */ }
            }
            if (r.IsEmptyElement) ops.Add(-1);
        }
        else if (r.NodeType is XmlNodeType.Text or XmlNodeType.CDATA)
        {
            string v = r.Value;
            if (!valueIds.TryGetValue(v, out int vid)) { vid = values.Count; values.Add(v); valueIds[v] = vid; }
            ops.Add(-(vid + 2));
        }
        else if (r.NodeType == XmlNodeType.EndElement)
        {
            ops.Add(-1);
        }
    }
}
Console.WriteLine($"ops={ops.Count} distinctNames={names.Count} distinctValues={values.Count}");

var wXml = Measure(() =>
{
    using var stream = new MemoryStream(xmlBytes.Length);
    using (var w = XmlWriter.Create(stream, new XmlWriterSettings { Encoding = new UTF8Encoding(false), Indent = false, OmitXmlDeclaration = false, CloseOutput = false }))
    {
        w.WriteStartDocument();
        foreach (int op in ops)
        {
            if (op >= 0) w.WriteStartElement(names[op - 1]);
            else if (op == -1) w.WriteEndElement();
            else w.WriteString(values[-op - 2]);
        }
        w.WriteEndDocument();
    }
    sink += stream.Length;
});

var wJson = Measure(() =>
{
    var buffer = new ArrayBufferWriter<byte>(jsonBytes.Length + 1024);
    using (var w = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = false, SkipValidation = true }))
    {
        w.WriteStartObject();
        foreach (int op in ops)
        {
            if (op >= 0)
            {
                w.WritePropertyName(names[op - 1]);
                w.WriteStartObject();
            }
            else if (op == -1)
            {
                w.WriteEndObject();
            }
            else
            {
                w.WriteStringValue(values[-op - 2]);
            }
        }
        w.WriteEndObject();
    }
    sink += buffer.WrittenCount;
});

// Also measure writing XML with Utf8JsonWriter-like direct UTF-8 (System.Text.Json's Utf8JsonWriter is the floor for JSON).
Console.WriteLine($"XML  read  tokens={xmlReadTokens} textChars={xmlReadTextLen} median={rXml.ms}ms alloc={rXml.alloc}B");
Console.WriteLine($"JSON read  tokens={jsonReadTokens} textChars={jsonReadTextLen} median={rJson.ms}ms alloc={rJson.alloc}B");
Console.WriteLine($"XML  write (XmlWriter, op-stream)      median={wXml.ms}ms alloc={wXml.alloc}B");
Console.WriteLine($"JSON write (Utf8JsonWriter, SkipValidation, op-stream) median={wJson.ms}ms alloc={wJson.alloc}B");
Console.WriteLine($"sink={sink}");
