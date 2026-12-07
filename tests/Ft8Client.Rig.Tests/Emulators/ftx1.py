# Costas - a station-centric FT8/FT4 client.
# Copyright (C) 2026 Costas contributors. GPLv3; see LICENSE.
#
# Minimal Yaesu FTX-1 CAT emulator on a pseudo-terminal, for tests. Answers as Yaesu's "FTX-1 Series CAT Operation
# Reference Manual" (2508-C) describes: ID 0840, MD with C for DATA-U, TX0/TX1, PC1xxx (field head, 0.5 to 10 W) or
# PC2xxx (Optima/SPA-1, 5 to 100 W), RM4/RM5/RM6 for ALC/PO/SWR, "?;" for anything it does not know or refuses.
# argv[1]: log file, every command one per line. argv[2]: "field" (default) or "optima".
# Prints the terminal path, then serves until killed.
import os, re, select, sys, tty

master, slave = os.openpty()
tty.setraw(slave)
print(os.ttyname(slave), flush=True)
log = open(sys.argv[1], 'w', buffering=1)
optima = len(sys.argv) > 2 and sys.argv[2] == 'optima'
st = {'FA': '014074000', 'FB': '007074000', 'MD0': '2', 'MD1': '2', 'TX': '0', 'PS': '1', 'AI': '0', 'VS': '0',
      'ST': '0', 'FT': '0', 'PC': '2050' if optima else '1005', 'AC': '000', 'PR0': '1', 'PR1': '1', 'SH0': '013',
      'NA0': '0', 'RA0': '0', 'PA0': '0', 'AG0': '030', 'RG0': '255', 'MG': '050', 'KS': '020', 'KP': '10'}
# RM answers: meter, then 000 for the sub side. ALC 30 and SWR 10 of 255; PO 100 of 255 while transmitting.
meters = {'1': '050', '2': '000', '3': '000', '4': '030', '5': '000', '6': '010', '7': '000', '8': '138'}
ex = {'030705': '100'}  # Optima/SPA-1 HF maximum power; the field head answers "?;" for every EX0307 item


def answer(c):
    if c == 'ID':
        return 'ID0840;'
    if c == 'IF':
        return f"IF00000{st['FA']}+000000{st['MD0']}00000;"
    if c == 'OI':
        return f"OI00000{st['FB']}+000000{st['MD1']}00000;"
    if c == 'VE4':  # amplifier firmware: only with the Optima/SPA-1
        return 'VE40102;' if optima else '?;'
    if re.fullmatch(r'F[AB]\d{9}', c):
        st[c[:2]] = c[2:]
        return ''
    if re.fullmatch(r'MD[01][0-9A-J]', c):
        st[c[:3]] = c[3]
        return ''
    if re.fullmatch(r'TX[012]', c):
        st['TX'] = c[2]
        return ''
    if c.startswith('PC') and len(c) > 2:
        m = re.fullmatch(r'2(\d{3})', c[2:]) if optima else re.fullmatch(r'1(\d{3}|\d\.\d)', c[2:])
        lo, hi = (5, 100) if optima else (0.5, 10)
        if not m or not lo <= float(m.group(1)) <= hi:
            return '?;'
        st['PC'] = c[2:]
        return ''
    if re.fullmatch(r'RM[1-8]', c):
        value = '100' if c[2] == '5' and st['TX'] != '0' else meters[c[2]]
        return f'RM{c[2]}{value}000;'
    if re.fullmatch(r'AC\d{3}', c):
        if not optima:
            return '?;'  # the field head has no tuner
        st['AC'] = c[2:]
        return ''
    if re.fullmatch(r'EX\d{6}', c):
        if c[2:6] == '0307' and not optima:
            return '?;'
        return f"{c}{ex.get(c[2:], '0')};"
    if re.fullmatch(r'PS[01]', c):
        st['PS'] = c[2]
        return ''
    if c in st:
        return f'{c}{st[c]};'
    key = next((k for k in sorted(st, key=len, reverse=True) if c.startswith(k)), None)
    if key is None:
        return '?;'
    st[key] = c[len(key):]
    return ''


buf = b''
while True:
    r, _, _ = select.select([master], [], [], 0.5)
    if not r:
        continue
    buf += os.read(master, 1024)
    while b';' in buf:
        cmd, buf = buf.split(b';', 1)
        c = cmd.decode(errors='replace').strip()
        if not c:
            continue
        log.write(c + ';\n')
        reply = answer(c)
        if reply:
            os.write(master, reply.encode())
