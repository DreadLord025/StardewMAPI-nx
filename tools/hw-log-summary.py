#!/usr/bin/env python3
"""Summarize a StardewMAPI-nx hardware launcher log (final2 format, 2026-12-22 18:48).

Usage: python tools/hw-log-summary.py <launcher.log> [--v2 <v2-launcher.log>] [--rows]

Sections printed:
  1. save-timing: total marks, blocks, per-load phase spans + mark counts, gap statistics, v2 comparison
  2. fps-profile: region table (steady windows: base frame period, per-window stall, max update/draw, GC deltas,
     cumulative heapDelta), title-boot print-only subset, world1 pre/post warp split
  3. steady windows (frames >= 20, avg < 100 ms) with avg >= 18 ms
Every number in docs/research/hw2-fps-load-analysis.md comes from this script.
"""
import re
import statistics as st
import sys
from collections import Counter

TS = re.compile(r'^save-timing: (\S+) t=(\d+)ms')

# Region boundaries by log line number in the final2 log (see doc section 2.1).
REGIONS = [
    ('title-boot', -1, 209),
    ('load1', 209, 4686),
    ('world1', 4686, 5096),
    ('title-after1', 5096, 5128),
    ('load2', 5128, 9607),
    ('world2', 9607, 9677),
    ('title-after2', 9677, 9749),
    ('newgame block', 9749, 13999),
    ('world3', 13999, 10 ** 9),
]

SPANS = [
    ('file.read', 'load.file.read.begin', 'load.file.read.end'),
    ('xml.deserialize', 'load.xml.deserialize.begin', 'load.xml.deserialize.end'),
    ('newgame', 'load.newgame.begin', 'load.newgame.end'),
    ('  farm', 'load.newgame.farm.begin', 'load.newgame.farm.end'),
    ('  addlocations', 'load.newgame.addlocations.begin', 'load.newgame.addlocations.end'),
    ('  pathcache', 'load.newgame.pathcache.begin', 'load.newgame.pathcache.end'),
    ('  season_graphics', 'load.newgame.season_graphics.begin', 'load.newgame.season_graphics.end'),
    ('farmer', 'load.farmer.begin', 'load.farmer.end'),
    ('locations', 'load.locations.begin', 'load.locations.end'),
    ('  migrate', 'load.locations.migrate.begin', 'load.locations.migrate.end'),
    ('  characters', 'load.locations.characters.begin', 'load.locations.characters.end'),
]


def kv(s):
    return dict(t.split('=', 1) for t in s.split() if '=' in t)


def us(s):
    return int(s.replace('us', ''))


def parse_marks(lines):
    out = []
    for i, l in enumerate(lines):
        m = TS.match(l)
        if m:
            out.append((i + 1, m.group(1), int(m.group(2))))
    return out


def parse_rows(lines):
    rows, last = [], None
    for i, l in enumerate(lines):
        if l.startswith('fps-profile: '):
            last = (i + 1, kv(l[13:]))
        elif l.startswith('fps-profile-max: ') and last:
            ln, d = last
            m = kv(l[17:])
            last = None
            g = [int(x) for x in d['gc'].split('/')]
            r = dict(line=ln, frames=int(d['frames']), avg=us(d['avg']), mframe=us(m['frame']),
                     mupd=us(m['update']), mdrw=us(m['draw']),
                     g0=g[0], g1=g[1], g2=g[2], hd=int(d['heapDelta'].replace('kB', '')))
            r['base'] = (r['frames'] * r['avg'] - r['mframe']) / (r['frames'] - 1) if r['frames'] > 1 else 0.0
            r['stall'] = r['mframe'] - r['base']
            rows.append(r)
    return rows


def blocks_of(marks, gap=20):
    blocks, cur = [], [marks[0]]
    for x in marks[1:]:
        if x[0] - cur[-1][0] > gap:
            blocks.append(cur)
            cur = [x]
        else:
            cur.append(x)
    blocks.append(cur)
    return blocks


def load_blocks(marks):
    loads = []
    for k, x in enumerate(marks):
        if x[1] == 'load.begin':
            e = next(j for j in range(k, len(marks)) if marks[j][1] == 'load.done')
            loads.append(marks[k:e + 1])
    return loads


def report_marks(lines, marks, v2_marks=None):
    print(f'== save-timing: {len(lines)} lines, {len(marks)} marks')
    for b in blocks_of(marks):
        print(f'  block L{b[0][0]}-{b[-1][0]}: {len(b):5d} marks, span {b[-1][2] - b[0][2]:6d} ms, '
              f'{b[0][1]} .. {b[-1][1]}')
    loads = load_blocks(marks)
    for n, L in enumerate(loads, 1):
        a = {}
        for _, lab, t in L:
            a.setdefault(lab, t)
        total = L[-1][2] - L[0][2]
        print(f'\n-- load {n}: load.begin..load.done = {total} ms, {len(L)} marks '
              f'(mean gap {total / (len(L) - 1):.2f} ms)')
        counted = 0
        for name, b, e in SPANS:
            if b in a and e in a and not name.startswith('  '):
                cnt = sum(1 for _, _, t in L if a[b] <= t < a[e])  # marks whose write cost sits inside the span
                counted += cnt
                print(f'  {name:18s} {a[e] - a[b]:6d} ms  marks_inside={cnt:5d}  '
                      f'real@2.4={a[e] - a[b] - cnt * 2.4:7.0f} real@2.6={a[e] - a[b] - cnt * 2.6:7.0f} '
                      f'real@2.7={a[e] - a[b] - cnt * 2.7:7.0f} real@2.8={a[e] - a[b] - cnt * 2.8:7.0f}')
                for sub, sb, se in SPANS:
                    if sub.startswith('  ') and sb in a and se in a and a[b] <= a[sb] < a[e]:
                        scnt = sum(1 for _, _, t in L if a[sb] <= t < a[se])
                        print(f'  {sub:18s} {a[se] - a[sb]:6d} ms  marks_inside={scnt:5d}')
        print(f'  marks inside top phases: {counted}; other marks (transitions, task, begin/done): {len(L) - counted}')
        g = sorted(L[j + 1][2] - L[j][2] for j in range(len(L) - 1))
        N = len(g)
        hist = Counter(g)
        print('  gap ms: ' + ' '.join(f'{k}:{hist[k]}' for k in range(0, 8)) +
              f' >=8: {sum(v for k, v in hist.items() if k >= 8)}')
        qs = [0, 1, 5, 10, 25, 50, 75, 90, 95, 99, 100]
        print('  gap pct: ' + ' '.join(f'p{q}={g[min(N - 1, int(q * N / 100))]}' for q in qs))
        fam = Counter('.'.join(lab.split('.')[:2]) if lab.count('.') >= 2 else lab for _, lab, _ in L)
        print('  families: ' + ', '.join(f'{k}={v}' for k, v in fam.most_common(10)))
        # adjacent X.begin -> X.end pairs (trivial-body proxy)
        gaps = [L[j + 1][2] - L[j][2] for j in range(len(L) - 1)
                if L[j][1].endswith('.begin') and L[j + 1][1] == L[j][1][:-6] + '.end']
        g8 = [x for x in gaps if x <= 8]
        print(f'  adjacent X.begin->X.end pairs: n={len(gaps)} mean={st.mean(gaps):.2f} '
              f'<=8ms n={len(g8)} mean={st.mean(g8):.2f} median={st.median(gaps)} hist={dict(sorted(Counter(gaps).items()))}')

    if v2_marks:
        v2_loads = load_blocks(v2_marks)
        print(f'\n== v2 baseline: {len(v2_marks)} marks, {len(v2_loads)} loads')
        for n, L in enumerate(v2_loads, 1):
            a = {}
            for _, lab, t in L:
                a.setdefault(lab, t)
            print(f'-- v2 load {n}: {L[-1][2] - L[0][2]} ms, {len(L)} marks')
            for name, b, e in SPANS:
                if b in a and e in a and not name.startswith('  '):
                    print(f'  {name:18s} {a[e] - a[b]:6d} ms')
        for n, (L2, Lf) in enumerate(zip(v2_loads, loads), 1):
            t2, tf = L2[-1][2] - L2[0][2], Lf[-1][2] - Lf[0][2]
            print(f'  reload delta load {n}: {tf - t2} ms over {len(Lf) - len(L2)} extra marks '
                  f'= {(tf - t2) / (len(Lf) - len(L2)):.2f} ms/mark')
        a2 = {lab: t for _, lab, t in v2_loads[-1]}
        af = {lab: t for _, lab, t in loads[-1]}
        for name, b, e in SPANS:
            if name.startswith('  ') or b not in a2 or e not in a2:
                continue
            c2 = sum(1 for _, _, t in v2_loads[-1] if a2[b] <= t < a2[e])
            cf = sum(1 for _, _, t in loads[-1] if af[b] <= t < af[e])
            d = (af[e] - af[b]) - (a2[e] - a2[b])
            dm = cf - c2
            extra = f'{(d / dm):.2f} ms/extra mark' if dm else 'no extra marks'
            print(f'  phase {name:18s} v2={a2[e] - a2[b]:6d} final={af[e] - af[b]:6d} '
                  f'delta={d:6d} extra_marks={dm:5d} ({extra})')


def stat(name, rs):
    if not rs:
        print(f'  {name}: (none)')
        return
    med = lambda k: st.median(r[k] for r in rs)
    print(f'  {name:32s} n={len(rs):3d} fr={med("frames"):3.0f} avg={med("avg"):6.0f} base={med("base"):6.0f} '
          f'maxf med={med("mframe"):6.0f} [{min(r["mframe"] for r in rs)}..{max(r["mframe"] for r in rs)}] '
          f'stall={med("stall"):6.0f} [{min(r["stall"] for r in rs):.0f}..{max(r["stall"] for r in rs):.0f}] '
          f'mupd={med("mupd"):5.0f} mdrw={med("mdrw"):5.0f} g0+={rs[-1]["g0"] - rs[0]["g0"]} '
          f'g1+={rs[-1]["g1"] - rs[0]["g1"]} cum={rs[0]["cum"] - rs[0]["hd"]}..{rs[-1]["cum"]}')


def report_fps(rows):
    print('\n== fps-profile rows:', len(rows))
    cum = 0
    for r in rows:
        cum += r['hd']
        r['cum'] = cum
    steady = lambda rs: [r for r in rs if r['frames'] >= 20 and r['avg'] < 100000]
    sel = lambda a, b: steady([r for r in rows if a <= r['line'] < b])
    for name, a, b in REGIONS:
        rs = [r for r in rows if a <= r['line'] < b]
        st_ = steady(rs)
        upp = a if a >= 0 else 0
        print(f'\n-- {name}: lines {upp}-{b if b < 10 ** 8 else "end"}, rows={len(rs)}, steady={len(st_)}')
        for r in rs:
            if r not in st_:
                print(f"   transient L{r['line']} fr={r['frames']} avg={r['avg']} maxf={r['mframe']} "
                      f"mupd={r['mupd']} mdrw={r['mdrw']} g={r['g0']}/{r['g1']}/{r['g2']} hd={r['hd']}")
        if st_:
            stat(name, st_)
            intact = sum(1 for r in st_ if r['stall'] > 20000)
            print(f'   stall>20ms: {intact}/{len(st_)}; fps(1e6/avg)={1e6 / st.median(r["avg"] for r in st_):.1f}')
    print('\n-- sub-ranges:')
    stat('title-boot print-only mupd<12ms', [r for r in sel(-1, 209) if r['mupd'] < 12000])
    stat('title-boot mupd>=15ms', [r for r in sel(-1, 209) if r['mupd'] >= 15000])
    stat('world1 pre-warp L4697-4806', sel(4697, 4807))
    stat('world1 post-warp L4813-5095', sel(4813, 5096))
    stat('title-after1 steady', sel(5100, 5128))
    stat('world2 steady', sel(9610, 9677))
    stat('title-after2 steady', sel(9677, 9749))
    stat('world3 steady', sel(14003, 14043))

    print('\n-- steady windows (frames>=20, avg<100ms) with avg >= 18 ms:')
    for r in rows:
        if r['frames'] >= 20 and 18000 <= r['avg'] < 100000:
            print(f"  L{r['line']:5d} fr={r['frames']:2d} avg={r['avg']:5d} base={r['base']:6.0f} maxf={r['mframe']:7d} "
                  f"stall={r['stall']:7.0f} mupd={r['mupd']:7d} mdrw={r['mdrw']:6d} g={r['g0']}/{r['g1']}/{r['g2']} hd={r['hd']}")


def main(path, v2path, show_rows):
    lines = open(path, encoding='utf-8', errors='replace').read().splitlines()
    marks = parse_marks(lines)
    v2_marks = None
    if v2path:
        v2_marks = parse_marks(open(v2path, encoding='utf-8', errors='replace').read().splitlines())
    report_marks(lines, marks, v2_marks)
    rows = parse_rows(lines)
    report_fps(rows)
    if show_rows:
        cum = 0
        print('\n-- all rows:')
        for r in rows:
            cum += r['hd']
            print(f"L{r['line']:5d} fr={r['frames']:3d} avg={r['avg']:8d} base={r['base']:7.0f} maxf={r['mframe']:9d} "
                  f"stall={r['stall']:9.0f} mupd={r['mupd']:8d} mdrw={r['mdrw']:8d} g={r['g0']}/{r['g1']}/{r['g2']} "
                  f"hd={r['hd']:7d} cum={cum}")


if __name__ == '__main__':
    args = sys.argv[1:]
    show = '--rows' in args
    args = [a for a in args if a != '--rows']
    v2 = None
    if '--v2' in args:
        i = args.index('--v2')
        v2 = args[i + 1]
        del args[i:i + 2]
    if not args:
        sys.exit(__doc__)
    main(args[0], v2, show)
