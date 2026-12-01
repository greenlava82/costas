#!/usr/bin/env python3
# Costas - a station-centric FT8/FT4 client.
# Copyright (C) 2026 Costas contributors. GPLv3; see LICENSE.
#
# Keeps the app's translations in step with its English text. The English text is the key (gettext style): XAML writes
# Text="{l:Tr 'Clock limit'}" and code writes Loc.T("Clock limit") or Loc.F("{0} stations", n) (the app's Loc, or
# Ft8Client.Core.Localization.Loc in the other projects); Loc.N("even") marks
# a setting value shown through TrConverter. Each language has
# src/Ft8Client.App/Localization/<code>.json, one object of English text to translated text.
#
#   python3 scripts/i18n.py wrap            turns plain English attributes in every .axaml file into {l:Tr '...'}
#   python3 scripts/i18n.py missing [code]  prints, as JSON, the English texts a language has no translation for yet
#   python3 scripts/i18n.py merge code f    adds the translations in JSON file f to that language (and drops unused ones)
#
# The tests (LocalizationTests) fail when a text has no translation, when a translation loses a {0} placeholder, or when
# an .axaml file has plain English text left, so run wrap, then missing, translate, and merge.

import html
import json
import re
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
APP = ROOT / "src" / "Ft8Client.App"
LOC = APP / "Localization"
LANGUAGES = ["de", "nl", "es"]

# Attributes that hold text the operator reads.
ATTRS = ("Text", "Content", "Header", "ToolTip.Tip", "Watermark", "PlaceholderText", "Title",
         "AutomationProperties.Name", "AutomationProperties.HelpText")
ATTR_RE = re.compile(r'(?<![\w.:])(' + "|".join(re.escape(a) for a in ATTRS) + r')="([^"]*)"')
TR_RE = re.compile(r"\{l:Tr '((?:[^'\\]|\\.)*)'\}")
CODE_RE = re.compile(r'Loc\.[TFN]\(\s*"((?:[^"\\]|\\.)*)"')
XMLNS = 'xmlns:l="using:Ft8Client.App.Localization"'


def keep_english(text: str) -> bool:
    """Text that reads the same in every language: symbols, numbers, abbreviations, key names, product names."""
    t = text.strip()
    if not re.search(r"[A-Za-z]{2}", t):
        return True
    if re.fullmatch(r"[A-Z0-9./+\-]{1,6}", t):  # CQ, SWR, MHz-free codes, PO, F1, NA
        return True
    if re.fullmatch(r"(Ctrl|Shift|Alt|F\d)[A-Za-z0-9+ …,.\-]*", t):
        return True
    return t in KEEP


KEEP = {
    "Hz", "MHz", "dB", "Tx", "Esc", "LoTW", "eQSL", "QRZ", "QRZ.com ↗", "Costas", "COSTAS", "Wavelog", "Wavelog ▾",
    "Club Log", "ALL.TXT", "WSJT-X UDP", "MQTT", "Cloudlog", "HRDLog.net", "N3FJP", "DXCC", "F1 … F12", "Up, Down",
    "LoTW ▾", "jt9", "rigctld", "Hamlib", "FLRIG", "TQSL", "POTA", "SOTA", "XXXX-XXXX-XXXX-XXXX",
    "https://log.example.com", "homeassistant.local",
}


def markup_escape(text: str) -> str:
    return text.replace("\\", "\\\\").replace("'", "\\'")


def markup_unescape(text: str) -> str:
    return re.sub(r"\\(.)", r"\1", text)


def xml_attr(text: str) -> str:
    return (text.replace("&", "&amp;").replace("<", "&lt;").replace('"', "&quot;")
            .replace("\n", "&#10;").replace("\r", "&#13;").replace("\t", "&#9;"))


def axaml_files():
    return sorted(p for p in APP.rglob("*.axaml") if "/obj/" not in p.as_posix() and "/bin/" not in p.as_posix())


def code_files():
    # Every project: Core and the others wrap their screen text in Ft8Client.Core.Localization.Loc the same way.
    return sorted(p for p in (ROOT / "src").rglob("*.cs") if "/obj/" not in p.as_posix() and "/bin/" not in p.as_posix())


def wrap():
    changed = 0
    for path in axaml_files():
        source = path.read_text(encoding="utf-8")

        def replace(m):
            value = html.unescape(m.group(2))
            if value.startswith("{") or keep_english(value):
                return m.group(0)
            return f'{m.group(1)}="{xml_attr("{l:Tr " + chr(39) + markup_escape(value) + chr(39) + "}")}"'

        result = ATTR_RE.sub(replace, source)
        if result != source and XMLNS not in result:
            # The namespace goes on the root element, after its first xmlns.
            result = re.sub(r'(xmlns="https://github.com/avaloniaui")', r'\1\n' + " " * 8 + XMLNS, result, count=1)
        if result != source:
            path.write_text(result, encoding="utf-8")
            changed += 1
    print(f"{changed} files changed", file=sys.stderr)


def used_keys():
    keys = set()
    for path in axaml_files():
        for m in TR_RE.finditer(html.unescape(path.read_text(encoding="utf-8"))):
            text = markup_unescape(m.group(1))
            keys.add(text[2:] if text.startswith("{}") else text)
    for path in code_files():
        for m in CODE_RE.finditer(path.read_text(encoding="utf-8")):
            keys.add(json.loads('"' + m.group(1) + '"'))
    return keys


def load(code):
    path = LOC / f"{code}.json"
    return json.loads(path.read_text(encoding="utf-8")) if path.exists() else {}


def save(code, texts):
    (LOC / f"{code}.json").write_text(
        json.dumps(dict(sorted(texts.items(), key=lambda kv: kv[0].casefold())), ensure_ascii=False, indent=1) + "\n",
        encoding="utf-8")


def missing(code=None):
    keys = used_keys()
    codes = [code] if code else LANGUAGES
    need = sorted({k for c in codes for k in keys if not load(c).get(k)}, key=str.casefold)
    print(json.dumps(need, ensure_ascii=False, indent=1))
    print(f"{len(need)} missing of {len(keys)}", file=sys.stderr)


def merge(code, file):
    texts = load(code)
    texts.update(json.loads(Path(file).read_text(encoding="utf-8")))
    keys = used_keys()
    dropped = [k for k in texts if k not in keys]
    for k in dropped:
        del texts[k]
    save(code, texts)
    print(f"{code}: {len(texts)} texts, {len(dropped)} unused dropped", file=sys.stderr)


if __name__ == "__main__":
    command = sys.argv[1] if len(sys.argv) > 1 else ""
    if command == "wrap":
        wrap()
    elif command == "missing":
        missing(sys.argv[2] if len(sys.argv) > 2 else None)
    elif command == "merge" and len(sys.argv) == 4:
        merge(sys.argv[2], sys.argv[3])
    else:
        print(__doc__ or "usage: i18n.py wrap | missing [code] | merge code file", file=sys.stderr)
        sys.exit(2)
