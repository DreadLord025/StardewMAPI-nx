#!/usr/bin/env python3
"""Read-only stats for a large SMAPI mod pack (evidence helper for docs/research/bigpack-analysis.md).

Usage:
  python tools/bigpack-analysis/pack_stats.py --pack "<Mods dir>" \
      [--analysis analyze-mods.json] [--analysis analyze-extra.json ...] [--table]

Scans the pack directory (never writes to it), prints inventory/composition content stats and
dependency counts, and (with --analysis JSON files from `stardewmapi-nx analyze`) a combined
per-assembly table. Extra analysis files are merged by report order: caller passes the default
`analyze --mods` JSON first and any `--assembly` JSONs after; reports are deduped by EntryDll
file name so a later report replaces an earlier failed/Unknown one for the same entry DLL.
"""
import argparse, collections, json, os, re, sys

def strip_jsonc(raw):
    out, i, n, in_str = [], 0, len(raw), False
    while i < n:
        c = raw[i]
        if in_str:
            out.append(c)
            if c == '\\' and i + 1 < n:
                out.append(raw[i + 1]); i += 2; continue
            if c == '"': in_str = False
            i += 1; continue
        if c == '"':
            in_str = True; out.append(c); i += 1; continue
        if c == '/' and i + 1 < n and raw[i + 1] == '/':
            j = raw.find('\n', i)
            if j < 0: break
            i = j; continue
        if c == '/' and i + 1 < n and raw[i + 1] == '*':
            j = raw.find('*/', i + 2)
            if j < 0: break
            i = j + 2; continue
        out.append(c); i += 1
    return re.sub(r',(\s*[}\]])', r'\1', ''.join(out))

def load_jsonc(path):
    raw = open(path, 'r', encoding='utf-8-sig', errors='replace').read()
    try: return json.loads(raw)
    except Exception: return json.loads(strip_jsonc(raw))

def manifest_fields(raw):
    def g(key):
        m = re.search(r'"' + key + r'"\s*:\s*"([^"]*)"', raw, re.I)
        return m.group(1) if m else None
    entry = g('EntryDll')
    cpf = g('UniqueID') if '"ContentPackFor"' in raw and False else None
    m = re.search(r'"ContentPackFor"\s*:\s*\{([^}]*)\}', raw, re.S | re.I)
    if m:
        cm = re.search(r'"UniqueI[dD]"\s*:\s*"([^"]*)"', m.group(1))
        cpf = cm.group(1) if cm else '?'
    deps = []
    dm = re.search(r'"Dependencies"\s*:\s*\[(.*?)\]', raw, re.S)
    if dm:
        for blk in re.findall(r'\{[^}]*\}', dm.group(1), re.S):
            u = re.search(r'"UniqueI[dD]"\s*:\s*"([^"]*)"', blk, re.I)
            r = re.search(r'"IsRequired"\s*:\s*(true|false)', blk, re.I)
            if u: deps.append((u.group(1), (r.group(1).lower() != 'false') if r else True))
    return dict(name=g('Name'), uid=g('UniqueID'), version=g('Version'), minApi=g('MinimumApiVersion'),
                author=g('Author'), entry=entry, cpf=cpf, deps=[{'UniqueID': d, 'IsRequired': r} for d, r in deps],
                kind='content-pack' if cpf else ('code-mod' if entry else 'other'))

def scan_pack(pack):
    manifests = []
    ext_cnt, ext_bytes = collections.Counter(), collections.Counter()
    total_files = total_bytes = 0
    for root, dirs, files in os.walk(pack):
        for f in files:
            p = os.path.join(root, f); sz = os.path.getsize(p)
            total_files += 1; total_bytes += sz
            ext = os.path.splitext(f)[1].lower() or '(none)'
            ext_cnt[ext] += 1; ext_bytes[ext] += sz
            if f == 'manifest.json':
                rel = os.path.relpath(root, pack)
                raw = open(p, 'r', encoding='utf-8-sig', errors='replace').read()
                rec = manifest_fields(raw); rec['rel'] = rel; rec['rawlen'] = len(raw)
                manifests.append(rec)
    return manifests, total_files, total_bytes, ext_cnt, ext_bytes

def main():
    ap = argparse.ArgumentParser()
    ap.add_argument('--pack', required=True)
    ap.add_argument('--analysis', action='append', default=[])
    ap.add_argument('--table', action='store_true')
    a = ap.parse_args()
    pack = os.path.abspath(a.pack)

    manifests, nfiles, nbytes, ext_cnt, ext_bytes = scan_pack(pack)
    # SMAPI only scans one level below a folder without manifest: a manifest nested inside another mod folder is dead weight.
    nested = []
    for m in manifests:
        parts = m['rel'].split(os.sep)
        for k in range(1, len(parts)):
            if os.path.exists(os.path.join(pack, *parts[:k], 'manifest.json')):
                nested.append(m['rel']); break
    kinds = collections.Counter(m['kind'] for m in manifests)
    print(f"pack: {nfiles} files, {nbytes} bytes ({nbytes/1048576:.1f} MiB); {len(manifests)} manifest.json; kinds={dict(kinds)}")
    print(f"nested manifests not discovered by a one-level scanner: {nested}")
    for ext, _ in ext_bytes.most_common(12):
        print(f"  {ext:8s} {ext_cnt[ext]:6d} files {ext_bytes[ext]/1048576:8.1f} MiB")

    cpfs = collections.Counter(m['cpf'] for m in manifests if m['kind'] == 'content-pack')
    print('content-pack frameworks:', dict(cpfs))
    by_uid = {m['uid'].lower(): m for m in manifests if m['uid']}
    edges = collections.defaultdict(lambda: {'req': 0, 'opt': 0})
    inside = outside = 0
    for m in manifests:
        for d in m['deps']:
            u = d['UniqueID'].lower()
            if u in ('stardewmoddingapi', 'stardewvalley', 'pathoschild.stardew.modbuildconfig'): continue
            if u in by_uid:
                inside += 1; edges[u]['req' if d['IsRequired'] else 'opt'] += 1
            else:
                outside += 1
    print(f'dependency edges (excl. SMAPI): inside pack={inside}, outside pack={outside}')
    print('top reverse dependencies (required/optional):')
    for u, c in sorted(edges.items(), key=lambda kv: (-kv[1]['req'], -kv[1]['opt']))[:15]:
        print(f"  {c['req']:3d} req / {c['opt']:3d} opt  {by_uid[u]['uid']}")

    cj = {'n': 0, 'fmt': collections.Counter(), 'changes': 0, 'actions': collections.Counter()}
    for root, dirs, files in os.walk(pack):
        if 'content.json' in files and 'manifest.json' in files:
            cj['n'] += 1
            try: d = load_jsonc(os.path.join(root, 'content.json'))
            except Exception: continue
            cj['fmt'][str(d.get('Format'))] += 1
            ch = d.get('Changes') or []
            cj['changes'] += len(ch)
            for c in ch:
                if isinstance(c, dict): cj['actions'][c.get('Action')] += 1
    print(f"content.json: {cj['n']} files, formats={dict(cj['fmt'])}, changes={cj['changes']}, actions={dict(cj['actions'].most_common(8))}")

    if not a.analysis: return
    reports = {}
    for path in a.analysis:
        doc = json.load(open(path, encoding='utf-8-sig'))
        for r in doc.get('Reports', []):
            reports[os.path.basename(r['AssemblyPath']).lower()] = r  # later file wins (resolved re-runs)
    code = sorted([m for m in manifests if m['kind'] == 'code-mod'], key=lambda m: (m['name'] or m['rel']).lower())
    have = [m for m in code if (m['entry'] or '').lower() in reports]
    print(f"\ncode-mod manifests: {len(code)}; with a report: {len(have)}; without: {[m['rel'] for m in code if (m['entry'] or '').lower() not in reports]}")
    verdict = collections.Counter(reports[(m['entry']).lower()]['CompatibilityLevel'] for m in have)
    errs = collections.Counter(i['Code'] for m in have for i in reports[(m['entry']).lower()]['Issues'] if i['Severity'] == 'Error')
    print('verdicts:', dict(verdict))
    print('error codes:', dict(errs.most_common()))
    print('attribute patch methods:', sum(len(reports[(m['entry']).lower()]['HarmonyPatches']) for m in have),
          ' dynamic calls:', sum(len(reports[(m['entry']).lower()]['DynamicHarmonyCalls']) for m in have),
          ' Reflection.Emit assemblies:', sum(1 for m in have if reports[(m['entry']).lower()]['UsesReflectionEmit']))
    if a.table:
        print('\n| Assembly | Verdict | Patch methods | Dynamic calls | Emit | Errors |')
        print('|---|---|---|---|---|---|')
        for m in code:
            r = reports.get((m['entry'] or '').lower())
            if not r: continue
            pk = collections.Counter(p.get('Kind') for p in r['HarmonyPatches'])
            dk = collections.Counter(x['MethodName'] for x in r['DynamicHarmonyCalls'])
            e = collections.Counter(i['Code'] for i in r['Issues'] if i['Severity'] == 'Error')
            emit = '+'.join(n for n, k in [('DM', 'UsesDynamicMethod'), ('TB', 'UsesTypeBuilder'), ('AB', 'UsesAssemblyBuilder')] if r[k]) or ('ILGen' if r['UsesReflectionEmit'] else '-')
            print(f"| {r['AssemblyName']} | {r['CompatibilityLevel']} | {len(r['HarmonyPatches'])} | {len(r['DynamicHarmonyCalls'])} {dict(dk) if dk else ''} | {emit} | {dict(e) if e else '-'} |")

if __name__ == '__main__':
    sys.stdout.reconfigure(encoding='utf-8')
    main()
