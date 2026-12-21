import re, sys, zlib, json, os, collections

root = r"C:\Users\DreadLord\AppData\Local\Temp\opencode\save-perf\saves"
out = r"C:\Users\DreadLord\AppData\Local\Temp\opencode\save-perf\format-research"
os.makedirs(out, exist_ok=True)

# Generic XML->JSON conversion preserving Stardew's shape for a size/token comparison:
#  - repeated child names become JSON arrays; single child stays an object key
#  - attributes (only xsi:type on element starts here) become "$type"
#  - text-only elements become strings (kept as strings, like a typed reader would not; size comparable)
import xml.etree.ElementTree as ET

def local(tag):
    return tag.split('}', 1)[1] if '}' in tag else tag

def conv(elem):
    attrs = {local(k): v for k, v in elem.attrib.items()}
    children = list(elem)
    if not children:
        txt = elem.text or ""
        if attrs:
            d = {"$type": attrs.get("type", next(iter(attrs.values())))} if "type" in attrs else {}
            d["#text"] = txt
            return d
        return txt
    d = {}
    if attrs:
        d["$type"] = attrs.get("type", next(iter(attrs.values())))
    groups = collections.OrderedDict()
    for c in children:
        groups.setdefault(local(c.tag), []).append(conv(c))
    for name, vals in groups.items():
        d[name] = vals[0] if len(vals) == 1 else vals
    return d

for name, fname in [("new-save", "new-save\\sdfghjkl_457467913"), ("official-save", "official-save\\Deepland_457105222")]:
    p = os.path.join(root, fname)
    data = open(p, "rb").read()
    if data[0] == 0x78:
        data = zlib.decompress(data)
    xml_text = data.decode("utf-8-sig")
    # Root element name differs; wrap as {"SaveGame": conv(root)} to keep root name like XML
    parser = ET.XMLParser(target=ET.TreeBuilder())
    rootel = ET.fromstring(xml_text, parser=parser)
    obj = {local(rootel.tag): conv(rootel)}
    compact = json.dumps(obj, ensure_ascii=False, separators=(",", ":")).encode("utf-8")
    open(os.path.join(out, name + ".json"), "wb").write(compact)
    xml_b = data
    print(f"=== {name}")
    print(f"  XML  {len(xml_b):>9} B  zlib9={len(zlib.compress(xml_b, 9)):>7} zlib6={len(zlib.compress(xml_b, 6)):>7} zlib1={len(zlib.compress(xml_b, 1)):>7}")
    print(f"  JSON {len(compact):>9} B  zlib9={len(zlib.compress(compact, 9)):>7} zlib6={len(zlib.compress(compact, 6)):>7} zlib1={len(zlib.compress(compact, 1)):>7}")
    print(f"  JSON/XML raw = {len(compact)/len(xml_b):.3f}")
