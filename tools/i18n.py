#!/usr/bin/env python3
"""RHI Linux translations tool (#328; upstream RHI's tools/i18n.py, docs/translating.md).

  python3 tools/i18n.py check            Check every language file against en.json. Exit 1 on errors.
  python3 tools/i18n.py sync <code>      Bring Languages/<code>.json up to date: add new English strings (empty, to
                                         translate), remove ones RHI Linux no longer uses. Keeps your translations.
  python3 tools/i18n.py missing <code>   List the English strings <code>.json doesn't translate yet.
  python3 tools/i18n.py status           Write Languages/STATUS.md (how far each language is).
  python3 tools/i18n.py import-upstream <dir>
                                         Fill the language files from upstream RHI's Languages folder (<dir> holds
                                         its en.json, de.json, ...): upstream's translation of every upstream key we
                                         use, and of our own keys whose English is the same text. pt-BR keeps ours.

Upstream writes en.json from the L("...") calls in its code. RHI Linux's code asks for keys (T("Ui.Refresh"),
{DynamicResource Ui.Refresh}), so en.json is the list itself: add a string there (and to pt-BR.json when you have
the Portuguese). A key is either upstream's English text (the same string as upstream, so upstream's translations
apply as they are) or "<Code.Key>|<English>" for RHI Linux's own text. "platform|", "platform.exact|" and
"platform.pt|" keys are status messages from RHI's Linux services (see docs/translating.md). Only "_language" and
"_translators" describe a file.
"""

import json
import os
import re
import sys

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
LANG_DIR = os.path.join(ROOT, "src", "RHI.Desktop", "Languages")
TEMPLATE = os.path.join(LANG_DIR, "en.json")
STATUS = os.path.join(LANG_DIR, "STATUS.md")
GLOSSARY = os.path.join(LANG_DIR, "glossary.txt")
META = ("_language", "_translators")
FORMAT_ITEM = re.compile(r"(\d+) *(, *-?\d+ *)?(:[^{}]*)?")  # .NET allows plain spaces only, never tabs
CODE_KEY = re.compile(r"^[A-Z][A-Za-z0-9]*(\.[A-Za-z0-9_]+)+\|")
PLATFORM_KEY = re.compile(r"^platform(\.exact|\.pt)?\|")
LANGUAGE_CODE = re.compile(r"^[A-Za-z]{2,3}(-[A-Za-z0-9]{2,8})*$")


def load_lang(path):
    dupes = []

    def hook(pairs):
        seen = {}
        for k, v in pairs:
            if k in seen:
                dupes.append(k)
            seen[k] = v
        return seen

    with open(path, encoding="utf-8-sig") as fh:
        data = json.load(fh, object_pairs_hook=hook)
    return data, dupes


def lang_files(folder=LANG_DIR):
    if not os.path.isdir(folder):
        return []
    return sorted(f[:-5] for f in os.listdir(folder)
                  if f.endswith(".json") and f != "en.json" and LANGUAGE_CODE.match(f[:-5]))


def order(data):
    body = {k: data[k] for k in data if k not in META}
    out = {"_language": data.get("_language", ""), "_translators": data.get("_translators", [])}
    for k in sorted(body, key=lambda s: (s.lower(), s)):
        out[k] = body[k]
    return out


def write_json(path, data):
    with open(path, "w", encoding="utf-8", newline="\n") as fh:
        json.dump(order(data), fh, ensure_ascii=False, indent=2)
        fh.write("\n")


def format_items(s):
    """The {0} / {1,5} / {0:P0} items in a .NET format string, sorted; None when string.Format would throw."""
    items, i = [], 0
    while i < len(s):
        c = s[i]
        if c == "{":
            if s.startswith("{{", i):
                i += 2; continue
            end = s.find("}", i + 1)
            if end < 0:
                return None
            body = s[i + 1:end]
            if not FORMAT_ITEM.fullmatch(body):
                return None
            items.append(re.sub(r"\s+", "", body))
            i = end + 1
        elif c == "}":
            if s.startswith("}}", i):
                i += 2; continue
            return None
        else:
            i += 1
    return sorted(items)


def exempted(key, entry):
    """A glossary exemption names a code key ("Set.CardWindows") or the start of a key with its "|"
    ("platform|Could not determine whether ...")."""
    return key == entry or key.startswith(entry + "|") or ("|" in entry and key.startswith(entry))


def glossary():
    """(name, keys where it isn't the product name): "Windows ! Set.CardWindows" (the app's windows there)."""
    if not os.path.exists(GLOSSARY):
        return []
    out = []
    with open(GLOSSARY, encoding="utf-8") as fh:
        for line in fh:
            if not line.strip() or line.startswith("#"):
                continue
            term, _, rest = line.partition(" ! ")
            out.append((term.strip(), {x.strip() for x in rest.split(",") if x.strip()}))
    return out


def template():
    data, _ = load_lang(TEMPLATE)
    return {k: v for k, v in data.items() if k not in META}


def english_part(key):
    """The English of a key: after the "Code.Key|" or "platform|" prefix, else the key itself."""
    m = CODE_KEY.match(key) or PLATFORM_KEY.match(key)
    return key[m.end():] if m else key


# ── Commands ─────────────────────────────────────────────────────────────────

def check_template(en, errors):
    for k, v in en.items():
        if not isinstance(v, str):
            errors.append(f"Languages/en.json: the value for \"{k}\" must be text")
        elif v != english_part(k):
            errors.append(f"Languages/en.json: \"{k}\" must have its own English as the value (\"{english_part(k)}\")")


def cmd_check():
    errors, warnings = [], []
    try:
        en_data, dupes = load_lang(TEMPLATE)
    except (OSError, json.JSONDecodeError, UnicodeDecodeError) as ex:
        print(f"ERROR Languages/en.json: not readable ({ex})"); return 1
    for k in dupes:
        errors.append(f"Languages/en.json: \"{k}\" is in the file twice")
    en = {k: v for k, v in en_data.items() if k not in META}
    check_template(en, errors)
    terms = glossary()
    for code in lang_files():
        name = f"Languages/{code}.json"
        try:
            d, dupes = load_lang(os.path.join(LANG_DIR, code + ".json"))
        except (json.JSONDecodeError, UnicodeDecodeError) as ex:
            errors.append(f"{name}: not valid JSON ({ex})")
            continue
        if not isinstance(d, dict):
            errors.append(f"{name}: must be one JSON object"); continue
        for k in dupes:
            errors.append(f"{name}: \"{k}\" is in the file twice")
        if not isinstance(d.get("_language"), str) or not d["_language"].strip():
            errors.append(f"{name}: \"_language\" must be the language's own name, e.g. \"Français\"")
        if "_translators" in d and not (isinstance(d["_translators"], list) and all(isinstance(x, str) for x in d["_translators"])):
            errors.append(f"{name}: \"_translators\" must be a list of names")
        for k, v in d.items():
            if k in META:
                continue
            if not isinstance(v, str):
                errors.append(f"{name}: the value for \"{k}\" must be text"); continue
            if k not in en:
                warnings.append(f"{name}: \"{k}\" isn't used by RHI Linux any more (python3 tools/i18n.py sync {code} removes it)")
                continue
            if not v:
                continue
            english = en[k]
            en_items = format_items(english)
            if en_items:
                yours = format_items(v)
                if yours is None:
                    errors.append(f"{name}: \"{k}\": a {{ or }} that isn't part of {{0}} {{1}}... (write {{{{ or }}}} for a brace)")
                elif yours != en_items:
                    errors.append(f"{name}: \"{k}\": keep the same {{0}} {{1}}... as the English, including anything after : "
                                  f"(English {en_items}, yours {yours}; the order may change)")
            elif en_items is not None and format_items(v):
                errors.append(f"{name}: \"{k}\": the English has no {{0}} {{1}}..., so the translation can't have them either")
            for term, exempt in terms:
                if any(exempted(k, e) for e in exempt):
                    continue
                if re.search(r"(?<![A-Za-z])" + re.escape(term) + r"(?![A-Za-z])", english) and term not in v:
                    errors.append(f"{name}: \"{k}\": keep \"{term}\" as it is (see Languages/glossary.txt)")
    for w in warnings:
        print("warning:", w)
    for e in errors:
        print("ERROR", e)
    print(f"{len(errors)} error(s), {len(warnings)} warning(s)")
    return 1 if errors else 0


def cmd_sync(code):
    keys = template()
    path = os.path.join(LANG_DIR, code + ".json")
    d = {}
    if os.path.exists(path):
        d, _ = load_lang(path)
    out = {"_language": d.get("_language", ""), "_translators": d.get("_translators", [])}
    added = 0
    for k in keys:
        v = d.get(k)
        if not isinstance(v, str):
            v = ""; added += 1
        out[k] = v
    removed = sum(1 for k in d if k not in META and k not in keys)
    write_json(path, out)
    print(f"{code}.json: {added} new string(s) to translate, {removed} removed")
    return 0


def cmd_missing(code):
    keys = template()
    d, _ = load_lang(os.path.join(LANG_DIR, code + ".json"))
    todo = [k for k in sorted(keys, key=str.lower) if not (isinstance(d.get(k), str) and d.get(k))]
    for k in todo:
        print(k)
    print(f"-- {len(todo)} to translate", file=sys.stderr)
    return 0


def cmd_status():
    keys = template()
    rows = []
    for code in lang_files():
        try:
            d, _ = load_lang(os.path.join(LANG_DIR, code + ".json"))
        except (json.JSONDecodeError, UnicodeDecodeError) as ex:
            rows.append(f"| {code} | (unreadable: {ex.__class__.__name__}) | | | |")
            continue
        done = sum(1 for k in keys if isinstance(d.get(k), str) and d.get(k))
        unused = sum(1 for k in d if k not in META and k not in keys)
        pct = round(100 * done / len(keys)) if keys else 0
        rows.append(f"| {code} | {d.get('_language') or '?'} | {pct}% ({done} of {len(keys)}) | {len(keys) - done} | {unused} |")
    with open(STATUS, "w", encoding="utf-8", newline="\n") as fh:
        fh.write("# Translation status\n\n")
        fh.write("Written by `python3 tools/i18n.py status`. See [docs/translating.md](../../../docs/translating.md) to help.\n\n")
        fh.write(f"English strings: {len(keys)}\n\n")
        fh.write("| File | Language | Translated | To do | No longer used |\n|---|---|---|---|---|\n")
        fh.write("\n".join(rows) + ("\n" if rows else "| (none yet) | | | | |\n"))
    print(f"STATUS.md: {len(keys)} strings; {len(lang_files())} language file(s)")
    return 0


def loose(text):
    """Upstream text that differs from ours only in case or one final full stop is the same string. Text ending in an
    ellipsis ("Browse...", "Loading…") is only ever matched as it is."""
    t = text.strip()
    if t.endswith("...") or t.endswith("…"):
        return "\0" + t
    if t.endswith("."):
        t = t[:-1]
    return t.lower()


def same_end(english, upstream_english, translation):
    """Our English ends with '.' and upstream's doesn't (or the other way round): the translation follows ours."""
    if english.endswith(".") and not upstream_english.endswith(".") and not translation.endswith("."):
        return translation + "."
    if not english.endswith(".") and upstream_english.endswith(".") and translation.endswith("."):
        return translation[:-1]
    return translation


def cmd_import_upstream(folder):
    en = template()
    up_en, _ = load_lang(os.path.join(folder, "en.json"))
    up_keys = {k for k in up_en if k not in META}
    by_loose = {}
    for k in up_keys:
        by_loose.setdefault(loose(k), []).append(k)
    for code in lang_files(folder):
        up, _ = load_lang(os.path.join(folder, code + ".json"))
        path = os.path.join(LANG_DIR, code + ".json")
        ours = load_lang(path)[0] if os.path.exists(path) else {}
        out = {"_language": ours.get("_language") or up.get("_language", ""),
               "_translators": list(dict.fromkeys(list(up.get("_translators", [])) + list(ours.get("_translators", []))))}
        taken = 0
        for k, english in en.items():
            mine = ours.get(k) if isinstance(ours.get(k), str) else ""
            theirs = ""
            if k in up_keys:
                theirs = up.get(k) or ""
            elif not PLATFORM_KEY.match(k):
                # The same text first, then the same apart from a full stop, then apart from case; never random
                candidates = sorted(by_loose.get(loose(english), []),
                                    key=lambda u: (u != english, u.rstrip(".") != english.rstrip("."), u))
                for u in candidates:
                    t = up.get(u) or ""
                    if t and format_items(u) == format_items(english):
                        theirs = same_end(english, u, t)
                        break
            # On a key shared with upstream, upstream's translation wins (its fixes come in each wave); on RHI Linux's own
            # keys ours stays, and upstream's text for the same English only fills a gap.
            value = theirs if (k in up_keys and theirs) else (mine or theirs)
            if value:
                out[k] = value
                if value == theirs and value != mine:
                    taken += 1
        write_json(path, out)
        print(f"{code}.json: {sum(1 for k in out if k not in META)} of {len(en)} translated ({taken} from upstream)")
    return 0


def main(argv):
    for stream in (sys.stdout, sys.stderr):
        try:
            stream.reconfigure(encoding="utf-8")
        except (AttributeError, ValueError):
            pass
    cmds = ("check", "sync", "missing", "status", "import-upstream")
    if len(argv) < 2 or argv[1] not in cmds:
        print(__doc__); return 2
    if argv[1] in ("sync", "missing", "import-upstream"):
        if len(argv) < 3:
            print(f"usage: python3 tools/i18n.py {argv[1]} <{'folder' if argv[1] == 'import-upstream' else 'code'}>"); return 2
        return {"sync": cmd_sync, "missing": cmd_missing, "import-upstream": cmd_import_upstream}[argv[1]](argv[2])
    return cmd_check() if argv[1] == "check" else cmd_status()


if __name__ == "__main__":
    sys.exit(main(sys.argv))
