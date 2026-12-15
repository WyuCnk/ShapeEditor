# -*- coding: utf-8 -*-
"""Translate reasoner's OPT_TAIL-v2 rule tables (markdown) into our G5 layer-table JSON."""
import re, json, sys

SRC = r'F:\Code\ShapezEditor\ShapeEditor\docs\推理方优化后的表\r182-optimized-for-author.md'
OUT = r'F:\Code\ShapezEditor\ShapeEditor\out\conditions-opt-tail-v2.json'

# ---------- markdown table extraction ----------
lines = open(SRC, encoding='utf-8').read().splitlines()
secs = []
cur = None; header = None
for ln in lines:
    if ln.startswith('#### '):
        cur = ln.strip('# ').strip(); secs.append((cur, [])); header = None; continue
    if cur and ln.startswith('|'):
        cells = [c.strip() for c in ln.strip().strip('|').split('|')]
        if '---' in ''.join(cells):
            continue
        if header is None:
            header = cells; continue
        secs[-1][1].append(cells)

def find_section(name_sub):
    res = []
    for title, rows in secs:
        if name_sub in title:
            res.append((title, rows))
    return res

# OPT_TAIL tables: take the LAST occurrence of each Lx section
tables = {}
for L in ('L4', 'L3', 'L2', 'L1', 'L0'):
    hits = []
    for title, rows in secs:
        if title.startswith('`' + L + '`'):
            hits.append(rows)
    rows = [r for r in hits[-1] if len(r) == 8]
    tables[L] = rows
# I4 table: the single I4 section
i4rows = []
for title, rows in secs:
    if title.startswith('`I4`'):
        i4rows = [r for r in rows if len(r) == 6]
        break
tables['I4'] = i4rows
print('rows:', {k: len(v) for k, v in tables.items()}, file=sys.stderr)

VALUE = {'空': 'empty', '顶': 'pin', '图': 'shape', '晶': 'crystal'}
TCHAR = {'空': '.', '顶': 'P', '图': 'T', '晶': 'c'}
FLAG = {'1': 'left', '2': 'right', '3': 'diagLeft', '4': 'diagRight'}
MIRROR_FLAG = {'left': 'right', 'right': 'left', 'diagLeft': 'diagRight', 'diagRight': 'diagLeft'}

def clean(s):
    return s.replace('`', '').replace('（', '(').replace('）', ')').strip()

def layer_of(tok, base, where):
    # prefix 上/下 or absolute Lk or none
    m = re.search(r'L(\d)q(\d)', tok)
    if m:
        return int(m.group(1)), int(m.group(2))
    m = re.search(r'q(\d)', tok)
    if not m:
        raise ValueError(f'unparsed atom {tok!r} in {where}')
    pref = '上' if tok.strip().startswith('上') else ('下' if tok.strip().startswith('下') else '')
    off = {'': 0, '上': 1, '下': -1}[pref]
    return base + off, int(m.group(1))

def parse_atom(tok, base, where):
    t = tok.strip()
    # value set: [上|下] qN∈{..}  or LkqN∈{..}
    m = re.match(r'^(?:L(\d))?q(\d)∈\{([^}]+)\}$', t)
    m2 = re.match(r'^(上|下)\s*q(\d)∈\{([^}]+)\}$', t)
    if m or m2:
        if m:
            L = int(m.group(1)); q = int(m.group(2)); vals = m.group(3).split(',')
        else:
            off = {'上': 1, '下': -1}[m2.group(1)]
            L = base + off; q = int(m2.group(2)); vals = m2.group(3).split(',')
        vs = [VALUE[v.strip()] for v in vals if v.strip()]
        return ('cells', L, q, vs)
    # support mark
    m = re.match(r'^(?:(上|下)\s*)?q(\d)\s*标记([1-4])(真|假)$', t)
    if m:
        off = {'上': 1, '下': -1}.get(m.group(1) or '', 0)
        return ('support', base + off, int(m.group(2)), FLAG[m.group(3)], m.group(4) == '真')
    # single cell: optional Lk or 上/下 or none, = or !=
    m = re.match(r'^(?:(上|下)\s*)?q(\d)([=≠])([空顶图晶])$', t)
    if m:
        off = {'上': 1, '下': -1}.get(m.group(1) or '', 0)
        return ('cell', base + off, int(m.group(2)), VALUE[m.group(4)], m.group(3) == '≠')
    m = re.match(r'^L(\d)q(\d)([=≠])([空顶图晶])$', t)
    if m:
        return ('cell', int(m.group(1)), int(m.group(2)), VALUE[m.group(4)], m.group(3) == '≠')
    if t in ('—', '-', '任意', ''):
        return None
    raise ValueError(f'unparsed atom {tok!r} in {where}')

TOKEN_RE = re.compile(r'∧|∨|\(|\)|[^∧∨()]+')

def parse_cond(text, base, where):
    s = clean(text)
    if s in ('', '—', '-', '任意'):
        return None
    toks = [x.strip() for x in TOKEN_RE.findall(s) if x.strip()]
    pos = [0]
    def peek():
        return toks[pos[0]] if pos[0] < len(toks) else None
    def take():
        t = toks[pos[0]]; pos[0] += 1; return t
    def parse_or():
        parts = [parse_and()]
        while peek() == '∨':
            take(); parts.append(parse_and())
        parts = [p for p in parts if p is not None]
        if not parts: return None
        return parts[0] if len(parts) == 1 else ('or', parts)
    def parse_and():
        parts = [parse_factor()]
        while peek() == '∧':
            take(); parts.append(parse_factor())
        parts = [p for p in parts if p is not None]
        if not parts: return None
        return parts[0] if len(parts) == 1 else ('and', parts)
    def parse_factor():
        t = take()
        if t == '(':
            node = parse_or()
            if peek() != ')':
                raise ValueError(f'missing ) in {text!r}')
            take()
            return node
        return parse_atom(t, base, where)
    node = parse_or()
    if pos[0] != len(toks):
        raise ValueError(f'trailing tokens in {text!r}: {toks[pos[0]:]}')
    return node

# ---------- serialize to our condition JSON ----------
predicates = {}
pred_seq = [0]

def get_support_pred(layer, quad, flag, value):
    key = (layer, quad, flag, value)
    for k, v in predicates.items():
        if v.get('_k') == key:
            return k
    pred_seq[0] += 1
    pid = f'S{pred_seq[0]:03d}'
    rev = {v: k for k, v in FLAG.items()}
    predicates[pid] = {'kind': 'support',
                       'args': {'at': f'L{layer}:q{quad}', 'flag': flag,
                                'value': 'true' if value else 'false'},
                       'note': '标记' + rev[flag] + '@q' + str(quad),
                       '_k': key}
    return pid

def ser(ast):
    if ast is None:
        return None
    kind = ast[0]
    if kind == 'and':
        return {'all': [ser(x) for x in ast[1]]}
    if kind == 'or':
        return {'any': [ser(x) for x in ast[1]]}
    if kind == 'cell':
        _, L, q, val, neg = ast
        d = {'at': f'L{L}:q{q}', 'value': val}
        if neg:
            d['negate'] = True
        return d
    if kind == 'cells':
        _, L, q, vals = ast
        return {'any': [{'at': f'L{L}:q{q}', 'value': v} for v in vals]}
    if kind == 'support':
        _, L, q, flag, value = ast
        return get_support_pred(L, q, flag, value)
    raise ValueError(kind)

def cond_list(ast):
    if ast is None:
        return []
    if ast[0] == 'and':
        return [ser(x) for x in ast[1]]
    return [ser(ast)]

def mirror_ast(ast):
    if ast is None:
        return None
    kind = ast[0]
    if kind in ('and', 'or'):
        return (kind, [mirror_ast(x) for x in ast[1]])
    if kind == 'cell':
        _, L, q, val, neg = ast
        q2 = 3 if q == 1 else (1 if q == 3 else q)
        return ('cell', L, q2, val, neg)
    if kind == 'cells':
        _, L, q, vals = ast
        q2 = 3 if q == 1 else (1 if q == 3 else q)
        return ('cells', L, q2, vals)
    if kind == 'support':
        _, L, q, flag, value = ast
        q2 = 3 if q == 1 else (1 if q == 3 else q)
        return ('support', L, q2, MIRROR_FLAG[flag], value)
    raise ValueError(kind)

def parse_key(keytext):
    types = ['*'] * 4; enable = ['*'] * 4
    s = clean(keytext)
    for part in re.split(r'[,，]', s):
        part = part.strip()
        if not part or part == '任意':
            continue
        m = re.match(r'^q(\d)=([空顶图晶])$', part)
        if m:
            types[int(m.group(1))] = TCHAR[m.group(2)]
            continue
        m = re.match(r'^已拆\s*([0-9]+)$', part)
        if m:
            for ch in m.group(1):
                enable[int(ch)] = '1'
            continue
        m = re.match(r'^q(\d)∈\{([^}]+)\}$', part)
        if m:
            # encode value set in types pattern? not representable in one char -> expand as condition instead
            # key patterns only support single char; we will place these in conditions (unlikely for keys)
            raise ValueError(f'key value-set not supported: {part}')
        raise ValueError(f'unparsed key part {part!r} in {keytext!r}')
    return ''.join(types), ''.join(enable)

def swap_c13(s):
    return s[0] + s[3] + s[2] + s[1]

def swap_mask(m):
    return m[0] + m[3] + m[2] + m[1]

# ---------- v2 tweak: L1 #8 ----------
def apply_v2_tweaks(L, rows):
    out = []
    for r in rows:
        r = list(r)
        if L == 'L1' and '#8' in r[1]:
            before = r[4]
            if 'q1 标记2假 ∧ q3 标记1假' in r[4]:
                r[4] = r[4].replace('q1 标记2假 ∧ q3 标记1假', 'L2q0≠顶')
            elif 'q1 标记2假' in r[4] and 'q3 标记1假' in r[4]:
                raise ValueError('L1#8 condition text differs: ' + r[4])
            print('v2 tweak L1#8:', before, '=>', r[4], file=sys.stderr)
        out.append(r)
    return out

# ---------- build rules ----------
i2 = {}
i4_rules = []
order_global = [0]

for L in ('L4', 'L3', 'L2', 'L1', 'L0'):
    base = int(L[1])
    rows = apply_v2_tweaks(L, tables[L])
    rules = []
    for ri, r in enumerate(rows):
        tnum, orig, grp, keytxt, premise, acttxt, cont, lit = r
        group = clean(grp)
        self_sym = '自对称' in orig
        ast = parse_cond(premise, base, f'{L} {orig}')
        types, enable = parse_key(keytxt)
        masks = re.findall(r'拆\s*([01]{4})', acttxt)
        if not masks:
            raise ValueError('no mask in ' + acttxt)
        repmask = masks[0]
        mirrormask = masks[1] if len(masks) > 1 else swap_mask(repmask)
        if not self_sym and len(masks) > 1 and mirrormask != swap_mask(repmask):
            print(f'warning: mirror mask mismatch {repmask}/{mirrormask} in {L} {orig}', file=sys.stderr)
        continu = (cont == '是')
        order_global[0] += 1
        rules.append({
            'order': order_global[0], 'group': group, 'continue': continu,
            'key': {'types': types, 'enable': enable},
            'conditions': cond_list(ast),
            'action': 'strip:' + repmask,
            'note': f'{orig} {group}',
        })
        if not self_sym:
            order_global[0] += 1
            mtypes, menable = swap_c13(types), swap_c13(enable)
            rules.append({
                'order': order_global[0], 'group': group, 'continue': continu,
                'key': {'types': mtypes, 'enable': menable},
                'conditions': cond_list(mirror_ast(ast)),
                'action': 'strip:' + mirrormask,
                'note': f'{orig} {group} (mirror)',
            })
    i2[L] = rules
    print(L, 'rules:', len(rules), file=sys.stderr)

# L3 relay rule for our engine semantics (their reply 方式2)
relay = {
    'order': 0, 'group': 'C00', 'continue': True,
    'key': {'types': '**.*', 'enable': '**1*'},
    'conditions': [],
    'action': 'strip:0010',
    'note': 'L3 #2 (C00) relay for enable &= peeled semantics',
}
# insert at front of L3
i2['L3'] = [relay] + i2['L3']

# I4
for r in tables['I4']:
    tnum, orig, grp, movetxt, cond, lit = r
    group = clean(grp)
    self_sym = '自对称' in orig
    ast = parse_cond(cond, 0, f'I4 {orig}')
    # split rep/mirror move segments by ' / '
    segs = [s.strip() for s in clean(movetxt).split('/')]
    def parse_moves(text):
        ms = []
        for tok in re.split(r'[；;]', text):
            tok = tok.strip()
            if not tok:
                continue
            m = re.match(r'^L(\d)q(\d)→L(\d)$', tok)
            if not m:
                raise ValueError('bad move ' + tok + f' in {orig}')
            ms.append({'at': f'L{m.group(1)}:q{m.group(2)}', 'to': f'L{m.group(3)}'})
        return ms
    repmoves = parse_moves(segs[0])
    def mirror_move(mv):
        base = mv['at'].rsplit(':', 1)[0]
        q = mv['at'][-1]
        q2 = '3' if q == '1' else ('1' if q == '3' else q)
        return {'at': base + ':q' + q2, 'to': mv['to']}
    mirrormoves = parse_moves(segs[1]) if len(segs) > 1 else [mirror_move(mv) for mv in repmoves]
    if not self_sym and len(segs) > 1:
        expect = [mirror_move(mv) for mv in repmoves]
        if expect != mirrormoves:
            print('warning: I4 mirror moves differ', orig, repmoves, mirrormoves, file=sys.stderr)
    order_global[0] += 1
    i4_rules.append({
        'order': order_global[0], 'group': group,
        'conditions': cond_list(ast),
        'action': {'moves': repmoves},
        'note': f'{orig} {group}',
    })
    if not self_sym:
        order_global[0] += 1
        i4_rules.append({
            'order': order_global[0], 'group': group,
            'conditions': cond_list(mirror_ast(ast)),
            'action': {'moves': mirrormoves},
            'note': f'{orig} {group} (mirror)',
        })
print('I4 rules:', len(i4_rules), file=sys.stderr)

# clean predicate internal keys
for v in predicates.values():
    v.pop('_k', None)

layers = {}
for L in ('L4', 'L3', 'L2', 'L1', 'L0'):
    rules = i2[L]
    for idx, r in enumerate(rules):
        r['order'] = idx + 1
    layers[L] = {'rules': rules, 'default': 'keep'}
for idx, r in enumerate(i4_rules):
    r['order'] = idx + 1

doc = {
    'name': 'G5-OPT-TAIL-v2',
    'baseVersion': 'tmam-g5-v2',
    'note': 'OPT_TAIL-v2 rule table transcribed from r182-optimized-for-author.md (OPT_TAIL §5 + v2 §6 tweaks); mirror templates expanded; + L3 #2 relay rule for our engine enable &= peeled semantics',
    'predicates': predicates,
    'iteration': {
        'I0': {'note': '简单图形（无晶体）'},
        'I1': {'note': '初始可交换'},
        'I2': {'note': 'OPT_TAIL-v2 I2 strip table (76 rows -> expanded)', 'layers': layers},
        'I3': {},
        'I4': {'note': 'OPT_TAIL-v2 I4 lift table (40 rows -> expanded)', 'rules': i4_rules},
        'I5': {},
    },
}
with open(OUT, 'w', encoding='utf-8') as f:
    json.dump(doc, f, ensure_ascii=False, indent=1)
print('wrote', OUT, 'predicates', len(predicates))
print('rows total:', sum(len(i2[L]) for L in i2), '+', len(i4_rules))
