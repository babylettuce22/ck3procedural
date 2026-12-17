"""slopcheck: how much does our loc prose read like LLM output, measured against vanilla CK3.

Offline and dependency-free. It reads every English .yml under the paths you give it
(default: BaseFilesToCopy), keeps the strings that are actual prose (12+ words), and
compares them with vanilla CK3's own English loc three ways:

  1. Slop patterns (tools/slop_patterns.txt): a pattern counts against us only when we
     use it more often per word than vanilla does. Its weight is the log2 of that ratio.
  2. Over-used vocabulary: words and 2-/3-word phrases far more common in ours than in
     vanilla. Topic words (cult, colony, ruin...) will show up here too; read it by eye.
  3. Rhythm: sentence length, its spread, fragment share, dashes, semicolons, questions.

Each string gets a score (weighted pattern hits per 100 words) and the report ranks the
worst strings and files. Nothing here is an AI detector: it says "unlike Paradox, and
like the usual model tells", which is the thing a player would notice.

Usage:
  python tools/slopcheck.py                       # BaseFilesToCopy vs vanilla
  python tools/slopcheck.py BaseFilesToCopy/Wilderness
  python tools/slopcheck.py --extra "<generated mod>/localization/english"
  python tools/slopcheck.py --out artifacts/slopcheck/report.md --top 60

Report defaults to artifacts/slopcheck/report.md (gitignored).
"""

from __future__ import annotations

import argparse
import math
import re
import statistics
import sys
from collections import Counter, defaultdict
from dataclasses import dataclass, field
from pathlib import Path

HERE = Path(__file__).resolve().parent
REPO = HERE.parent
DEFAULT_VANILLA = Path(
    r"C:/Program Files (x86)/Steam/steamapps/common/Crusader Kings III/game/localization/english"
)
PATTERNS_FILE = HERE / "slop_patterns.txt"

MIN_WORDS = 12          # shorter strings are labels/options, not prose
SMOOTH = 0.5            # per-10k-word smoothing when comparing n-gram rates
PAT_SMOOTH = 0.1        # smaller for patterns, so a tell vanilla never uses still counts at 1-2 hits
MIN_WEIGHT = 0.5        # pattern must be ~1.4x vanilla's rate before it counts
MAX_WEIGHT = 4.0
NAME = "Aldo"           # stand-in for [scopes] and $keys$

LINE_RE = re.compile(r'^\s*([A-Za-z0-9_.\-:\']+):\d*\s*"(.*)"\s*(#.*)?$')
WORD_RE = re.compile(r"[a-z]+(?:'[a-z]+)?")
SENT_SPLIT_RE = re.compile(r'(?<=[.!?])["”’]?\s+(?=["“‘]?[A-Z])')


# ---------------------------------------------------------------- loading

@dataclass
class Entry:
    file: Path
    line: int
    key: str
    raw: str
    text: str
    words: list[str] = field(default_factory=list)
    hits: list[tuple[str, str]] = field(default_factory=list)  # (pattern, matched)
    score: float = 0.0


def clean(value: str) -> str:
    s = value.replace("\\n", " ").replace('\\"', '"')
    s = re.sub(r"\[[^\[\]]*(\[[^\[\]]*\][^\[\]]*)*\]", NAME, s)   # [scopes], one nesting level
    s = re.sub(r"\$[^$\s]+\$", NAME, s)                             # $loc_keys$
    s = re.sub(r"@[\w_]+!", "", s)                                  # @icons!
    s = re.sub(r"#[A-Za-z_;]+\s?", "", s)                           # #N #bold #E ... formatting
    s = s.replace("#!", "")
    s = re.sub(r"\s+", " ", s).strip()
    return s


def load(paths: list[Path], skip_debug: bool) -> list[Entry]:
    out: list[Entry] = []
    for root in paths:
        files = [root] if root.is_file() else sorted(root.rglob("*.yml"))
        for f in files:
            if "english" not in f.name.lower() and "english" not in str(f.parent).lower():
                continue
            if skip_debug and "debug" in f.name.lower():
                continue
            try:
                lines = f.read_text(encoding="utf-8-sig", errors="replace").splitlines()
            except OSError:
                continue
            for i, line in enumerate(lines, 1):
                m = LINE_RE.match(line)
                if not m:
                    continue
                key, raw = m.group(1), m.group(2)
                text = clean(raw)
                words = WORD_RE.findall(text.lower())
                if len(words) < MIN_WORDS:
                    continue
                # machine strings (log lines, key=value dumps, lists of scopes) aren't prose
                if text.count("=") > 2 or words.count(NAME.lower()) > 0.3 * len(words):
                    continue
                out.append(Entry(f, i, key, raw, text, words))
    if skip_debug:
        out = [e for e in out if event_id(e.key) not in debug_events]
    return out


def event_id(key: str) -> str:
    """'gen_ruins.9000.desc_vetoed' -> 'gen_ruins.9000'; keys without a numeric part map to themselves."""
    parts = key.split(".")
    return ".".join(parts[:2]) if len(parts) > 2 and parts[1].isdigit() else key


# Events whose title starts with DEBUG: test consoles, literal on purpose, never seen in play.
debug_events: set[str] = set()


def find_debug_events(paths: list[Path]) -> None:
    rx = re.compile(r'^\s*([A-Za-z0-9_]+\.\d+)\.t:\d*\s*"\s*DEBUG\b')
    for root in paths:
        for f in ([root] if root.is_file() else root.rglob("*.yml")):
            try:
                for line in f.read_text(encoding="utf-8-sig", errors="replace").splitlines():
                    m = rx.match(line)
                    if m:
                        debug_events.add(m.group(1))
            except OSError:
                pass


def load_patterns() -> list[tuple[str, str, re.Pattern]]:
    pats = []
    for line in PATTERNS_FILE.read_text(encoding="utf-8").splitlines():
        line = line.strip()
        if not line or line.startswith("#") or "|" not in line:
            continue
        cat, rx = (p.strip() for p in line.split("|", 1))
        try:
            pats.append((cat, rx, re.compile(rx, re.IGNORECASE)))
        except re.error as e:
            print(f"bad pattern {rx!r}: {e}", file=sys.stderr)
    return pats


# ---------------------------------------------------------------- measuring

def per10k(count: int, words: int) -> float:
    return 10000.0 * count / max(words, 1)


def sentences(text: str) -> list[str]:
    return [s for s in SENT_SPLIT_RE.split(text) if WORD_RE.search(s.lower())]


def rhythm(entries: list[Entry]) -> dict[str, float]:
    lens: list[int] = []
    text_all = []
    for e in entries:
        text_all.append(e.text)
        for s in sentences(e.text):
            lens.append(len(WORD_RE.findall(s.lower())))
    words = sum(len(e.words) for e in entries)
    t = " ".join(text_all)
    return {
        "strings": len(entries),
        "words": words,
        "sentence length, mean": statistics.mean(lens) if lens else 0,
        "sentence length, spread (sd)": statistics.pstdev(lens) if lens else 0,
        "fragments (<5 words), % of sentences": 100 * sum(1 for n in lens if n < 5) / max(len(lens), 1),
        "long sentences (30+), % of sentences": 100 * sum(1 for n in lens if n >= 30) / max(len(lens), 1),
        "em dashes per 10k words": per10k(t.count("—") + len(re.findall(r"\s--\s", t)), words),
        "semicolons per 10k words": per10k(t.count(";"), words),
        "colons per 10k words": per10k(t.count(":"), words),
        "questions per 10k words": per10k(t.count("?"), words),
        "exclamations per 10k words": per10k(t.count("!"), words),
        "words per string, mean": words / max(len(entries), 1),
    }


def ngram_counts(entries: list[Entry], n: int) -> tuple[Counter, Counter]:
    """Counts, and in how many distinct strings each n-gram appears."""
    c: Counter = Counter()
    docs: Counter = Counter()
    name = NAME.lower()
    for e in entries:
        grams = [tuple(e.words[i:i + n]) for i in range(len(e.words) - n + 1)]
        grams = [g for g in grams if name not in g]
        c.update(grams)
        docs.update(set(grams))
    return c, docs


def overused(ours: list[Entry], van: list[Entry], n: int, min_count: int, min_docs: int, top: int):
    oc, od = ngram_counts(ours, n)
    vc, _ = ngram_counts(van, n)
    ow = sum(len(e.words) for e in ours)
    vw = sum(len(e.words) for e in van)
    rows = []
    for g, k in oc.items():
        if k < min_count or od[g] < min_docs:
            continue
        ro, rv = per10k(k, ow), per10k(vc.get(g, 0), vw)
        ratio = math.log2((ro + SMOOTH) / (rv + SMOOTH))
        if ratio >= 1.5:
            rows.append((ratio, " ".join(g), k, od[g], ro, rv))
    rows.sort(key=lambda r: (-r[0] * math.sqrt(r[2])))
    return rows[:top]


def score_patterns(ours, van, pats):
    ow = sum(len(e.words) for e in ours)
    vw = sum(len(e.words) for e in van)
    table = []
    weights = {}
    for cat, rx, p in pats:
        oc = sum(len(p.findall(e.text)) for e in ours)
        vc = sum(len(p.findall(e.text)) for e in van)
        ro, rv = per10k(oc, ow), per10k(vc, vw)
        w = math.log2((ro + PAT_SMOOTH) / (rv + PAT_SMOOTH))
        w = min(w, MAX_WEIGHT) if w >= MIN_WEIGHT else 0.0
        weights[rx] = w
        table.append((cat, rx, oc, ro, vc, rv, w))
    for e in ours:
        for cat, rx, p in pats:
            if weights[rx] <= 0:
                continue
            for m in p.finditer(e.text):
                e.hits.append((rx, m.group(0)))
                e.score += weights[rx]
        e.score = 100.0 * e.score / max(len(e.words), 1)
    return table, weights


# ---------------------------------------------------------------- report

def mark(text: str, hits: list[tuple[str, str]]) -> str:
    out = text.replace("|", "\\|")
    for _, m in sorted(set(hits), key=lambda h: -len(h[1])):
        if m.strip():
            out = out.replace(m, f"**{m}**", 1)
    return out


def rel(p: Path) -> str:
    try:
        return p.resolve().relative_to(REPO).as_posix()
    except ValueError:
        return p.as_posix()


def report(ours, van, table, rh_o, rh_v, over, top, out: Path):
    L = []
    L.append("# Slop check: our loc prose vs vanilla CK3\n")
    L.append("Generated by `tools/slopcheck.py`. Not an AI detector: it flags what reads *unlike Paradox "
             "and like the usual model tells*. A pattern only counts when we use it more often than "
             "vanilla does (weight = log2 of the rate ratio).\n")
    L.append(f"Ours: {rh_o['strings']:,} prose strings, {rh_o['words']:,} words. "
             f"Vanilla: {rh_v['strings']:,} strings, {rh_v['words']:,} words.\n")

    L.append("## Rhythm\n")
    L.append("| Measure | Ours | Vanilla | Ours / vanilla |\n|---|---:|---:|---:|")
    for k in rh_o:
        if k in ("strings", "words"):
            continue
        a, b = rh_o[k], rh_v[k]
        L.append(f"| {k} | {a:.1f} | {b:.1f} | {a / b:.2f}x |" if b else f"| {k} | {a:.1f} | {b:.1f} | — |")
    L.append("")

    L.append("## Patterns we use more than vanilla\n")
    L.append("Per 10k words. Weight 0 means vanilla uses it as much or more, so it isn't held against us.\n")
    L.append("| Cat | Pattern | Ours (n) | Ours /10k | Vanilla /10k | Weight |\n|---|---|---:|---:|---:|---:|")
    for cat, rx, oc, ro, vc, rv, w in sorted(table, key=lambda r: -(r[6] * r[3])):
        if oc == 0:
            continue
        L.append(f"| {cat} | `{rx.replace('|', '¦')}` | {oc} | {ro:.1f} | {rv:.1f} | {w:.2f} |")
    L.append("")

    for title, rows in over:
        L.append(f"## Over-used {title} (≥ 2.8x vanilla)\n")
        L.append("Topic words of our own content show up here as well; the style words are the ones to look at.\n")
        L.append("| Phrase | Ours (n) | Strings | Ours /10k | Vanilla /10k | log2 ratio |\n|---|---:|---:|---:|---:|---:|")
        for ratio, g, k, d, ro, rv in rows:
            L.append(f"| {g} | {k} | {d} | {ro:.1f} | {rv:.2f} | {ratio:.1f} |")
        L.append("")

    by_file = defaultdict(list)
    for e in ours:
        by_file[e.file].append(e)
    L.append("## Files, worst first\n")
    L.append("Score = weighted pattern hits per 100 words, over the file's prose.\n")
    L.append("| File | Strings | Words | Score | Hits |\n|---|---:|---:|---:|---:|")
    frows = []
    for f, es in by_file.items():
        w = sum(len(e.words) for e in es)
        s = sum(e.score * len(e.words) for e in es) / max(w, 1)
        frows.append((s, f, len(es), w, sum(len(e.hits) for e in es)))
    for s, f, n, w, h in sorted(frows, key=lambda r: -r[0]):
        L.append(f"| {rel(f)} | {n} | {w:,} | {s:.2f} | {h} |")
    L.append("")

    L.append(f"## Worst {top} strings\n")
    worst = sorted((e for e in ours if e.hits), key=lambda e: -e.score)[:top]
    for e in worst:
        L.append(f"**{e.score:.1f}** · [{rel(e.file)}:{e.line}]({rel(e.file)}:{e.line}) · `{e.key}`  ")
        L.append(f"> {mark(e.text, e.hits)}\n")

    out.parent.mkdir(parents=True, exist_ok=True)
    out.write_text("\n".join(L), encoding="utf-8")


# ---------------------------------------------------------------- main

def main() -> int:
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("paths", nargs="*", type=Path, help="files/folders of ours (default: BaseFilesToCopy)")
    ap.add_argument("--extra", nargs="*", type=Path, default=[], help="more folders of ours, e.g. a generated mod's loc")
    ap.add_argument("--vanilla", type=Path, default=DEFAULT_VANILLA)
    ap.add_argument("--out", type=Path, default=REPO / "artifacts" / "slopcheck" / "report.md")
    ap.add_argument("--top", type=int, default=40)
    ap.add_argument("--include-debug", action="store_true",
                    help="also read *debug* loc files and events titled DEBUG")
    a = ap.parse_args()

    paths = (a.paths or [REPO / "BaseFilesToCopy"]) + a.extra
    if not a.vanilla.is_dir():
        print(f"vanilla loc not found at {a.vanilla}; pass --vanilla", file=sys.stderr)
        return 2

    if not a.include_debug:
        find_debug_events(paths)
    ours = load(paths, skip_debug=not a.include_debug)
    van = load([a.vanilla], skip_debug=True)
    if not ours:
        print("no prose strings found in", paths, file=sys.stderr)
        return 1
    pats = load_patterns()
    table, _ = score_patterns(ours, van, pats)
    rh_o, rh_v = rhythm(ours), rhythm(van)
    over = [
        ("words", overused(ours, van, 1, 8, 5, 40)),
        ("2-word phrases", overused(ours, van, 2, 6, 4, 30)),
        ("3-word phrases", overused(ours, van, 3, 5, 4, 25)),
    ]
    report(ours, van, table, rh_o, rh_v, over, a.top, a.out)

    ow = rh_o["words"]
    total = sum(e.score * len(e.words) for e in ours) / max(ow, 1)
    flagged = sum(1 for e in ours if e.hits)
    print(f"ours: {len(ours):,} prose strings, {ow:,} words   vanilla: {len(van):,} strings, {rh_v['words']:,} words")
    print(f"overall score {total:.2f} per 100 words; {flagged:,} strings ({100 * flagged / len(ours):.0f}%) have a weighted hit")
    for cat, rx, oc, ro, vc, rv, w in sorted(table, key=lambda r: -(r[6] * r[3]))[:8]:
        if w > 0 and oc:
            print(f"  {ro:6.1f} vs {rv:5.1f} /10k  w{w:.1f}  {rx}")
    print(f"report: {a.out}")
    return 0


if __name__ == "__main__":
    sys.exit(main())
