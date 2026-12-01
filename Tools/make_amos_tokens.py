#!/usr/bin/env python3
"""Makes AmosLikeBasic.Core/AmosTokens.txt, the names of AMOS Professional's tokens, for reading
AMOS's own tokenised .amos files (AmosTokenised.cs).

The names are read from the AMOS libraries kept as C arrays in amostools by Stuart Caie
(https://github.com/kyz/amostools, MIT licence), the same way its amoslib.c does it:

    python3 Tools/make_amos_tokens.py path/to/amostools/extensions

Each line of the output is: slot <tab> offset (hex) <tab> type <tab> name <tab> parameters. Slot 0 is AMOS itself,
1 Music, 2 Compact, 3 Request, 6 IOPorts. The type is the first character of the parameter list:
I for an instruction, O/0/1/2/V for functions and values.
"""
import os, re, sys

LIBS = [("00_base.h", 0, -194), ("01_music.h", 1, 6), ("02_compact.h", 2, 6),
        ("03_request.h", 3, 6), ("06_ioports.h", 6, 6)]

def leek(b, p): return b[p] << 24 | b[p+1] << 16 | b[p+2] << 8 | b[p+3]
def deek(b, p): return b[p] << 8 | b[p+1]

def tokens(src, slot, start):
    tkoff = leek(src, 32) + 32 + 18
    if leek(src, 32 + 18) == 0x41503230: tkoff += 4
    p, last, out = tkoff + start, None, []
    while p + 2 < len(src):
        key = (p - tkoff) & 0xFFFF
        if deek(src, p) == 0: break
        p += 4
        pname = p
        while p < len(src) and src[p] < 0x80: p += 1
        p += 1
        ptype = p
        while p < len(src) and src[p] < 0xFD: p += 1
        p += 1
        if p & 1: p += 1
        name = src[pname:ptype]
        if name[0] == 0x80:
            if last is None: continue
            name = last
        elif name[0] == ord('!'):
            name = name[1:]; last = name
        text = bytes(c & 0x7F for c in name).decode('latin-1')
        typ = chr(src[ptype])
        params = bytes(src[ptype + 1:p - 1 - (1 if (p - 1) > ptype and src[p - 2] >= 0xFD else 0)]).split(bytes([0xFD]))[0]
        params = ''.join(chr(c) for c in params if 32 <= c < 127)
        # Words start with a capital, as AMOS shows them; a trailing space marks an instruction
        words = text.split(' ')
        text = ' '.join(w[:1].upper() + w[1:] for w in words)
        if text.endswith(' '): text, typ = text.rstrip(' '), 'I'
        out.append((slot, key, typ, text, params))
    return out

def main(folder):
    rows = []
    for fname, slot, start in LIBS:
        data = open(os.path.join(folder, fname)).read()
        src = bytes(int(h, 16) for h in re.findall(r'0x([0-9A-Fa-f]{2})', data))
        rows += tokens(src, slot, start)
    here = os.path.dirname(os.path.abspath(__file__))
    out = os.path.join(here, '..', 'AmosLikeBasic.Core', 'AmosTokens.txt')
    with open(out, 'w', encoding='utf-8') as f:
        f.write('# AMOS Professional token names, made by Tools/make_amos_tokens.py from amostools\n')
        f.write('# (https://github.com/kyz/amostools, MIT licence, Copyright (c) 2018 Stuart Caie)\n')
        for slot, key, typ, text, params in rows:
            f.write(f'{slot}\t{key:04X}\t{typ}\t{text}\t{params}\n')
    print(len(rows), 'tokens ->', out)

main(sys.argv[1])
