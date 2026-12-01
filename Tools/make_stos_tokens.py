#!/usr/bin/env python3
# Writes AmosLikeBasic.Core/StosTokens.txt: the names of STOS BASIC's tokens, read from the keyword
# table in STOS's interpreter (BASIC*.BIN in the STOS folder of a STOS disk).
#   python3 Tools/make_stos_tokens.py path/to/BASIC400.BIN > AmosLikeBasic.Core/StosTokens.txt
# The table is a list of names, each ended by its token: a byte of 0x80 or more, or 0xA0 / 0xB8 and a
# second byte for the instructions and functions that did not fit in one byte.
import sys

d = open(sys.argv[1], 'rb').read()
start = d.find(b'to\x80step\x81next\x82')
if start < 0:
    sys.exit('no keyword table found')
names = {}
p = start
while d[p] != 0:
    s = p
    while d[p] < 0x80:
        p += 1
    name = d[s:p].decode('latin1').strip()
    t = d[p]; p += 1
    if t in (0xA0, 0xB8):
        names.setdefault('%02X%02X' % (t, d[p]), name); p += 1
    else:
        names.setdefault('%02X' % t, name)
print('# STOS BASIC tokens: hex token, name (Tools/make_stos_tokens.py)')
for k in sorted(names, key=lambda k: (len(k), k)):
    print(k, names[k])
# The Compact extension (COMPACT.EXA), which nearly every STOS program with pictures used
print('A80080 unpack')
print('A80081 pack')
