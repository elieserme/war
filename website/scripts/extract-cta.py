#!/usr/bin/env python3
"""Extract the inline CTA section from raw-HTML content pages into front matter.

Every marketing page originally ended with a copy of the "Get started" CTA
section.  That markup is now shared by ``layouts/partials/cta.html``; each page
declares its copy/colour variants through a ``cta:`` front-matter block and
``layouts/_default/static.html`` renders the partial once.

This script performs the one-shot migration: it reads the inline section,
derives the front-matter values, inserts them into the page front matter and
removes the inline block.

Run from the website root:

    python3 scripts/extract-cta.py            # dry-run, prints extracted configs
    python3 scripts/extract-cta.py --apply    # rewrite content files
"""
import os
import re
import sys
import html

import yaml

APPLY = "--apply" in sys.argv
MARK = "CTA v1 section"
KEYS = ["darkBg", "bg", "aria", "badge", "badgeText", "headline", "highlight",
        "lead", "button", "point1", "point2", "placeholder"]


def clean_text(x):
    x = re.sub(r"<[^>]+>", " ", x)
    x = html.unescape(x)
    return re.sub(r"\s+", " ", x).strip()


def extract_cfg(block):
    cfg = {}
    m = re.search(r'<section class="([^"]+)"\s+aria-label="([^"]*)"', block)
    cls, aria = m.group(1), m.group(2)
    cfg["darkBg"] = re.search(r"dark:bg-background-(\d+)", cls).group(1)
    cfg["bg"] = "accent" if "bg-accent" in cls else "white"
    cfg["aria"] = aria

    m = re.search(
        r'<span\s+data-ns-animate data-delay="0\.3" class="([^"]+)"\s*>(.*?)</span',
        block, re.S)
    bcls, btext = m.group(1), clean_text(m.group(2))
    if "badge-yellow-v2" in bcls:
        style = "yellow"
    elif "badge-cyan" in bcls:
        style = "cyan"
    elif "hidden" in bcls:
        style = "hidden"
    else:
        style = "green"
    cfg["badge"] = style
    cfg["badgeText"] = "" if style == "hidden" else btext

    m = re.search(
        r'<h2\s+data-ns-animate\s+data-delay="0\.4"\s+class="[^"]*"\s*>\s*(.*?)\s*</h2>',
        block, re.S)
    inner = m.group(1)
    cfg["headline"] = clean_text(inner)
    cfg["highlight"] = 'class="text-primary-500 "' in inner

    m = re.search(r'<p data-ns-animate data-delay="0\.5">\s*(.*?)\s*</p>', block, re.S)
    cfg["lead"] = clean_text(m.group(1))

    m = re.search(
        r'<button\s+type="submit"\s+class="[^"]*"\s*>\s*<span>(.*?)</span>', block, re.S)
    cfg["button"] = clean_text(m.group(1))

    pts = re.findall(
        r'<p class="text-tagline-3 sm:text-tagline-2">\s*(.*?)\s*</p>', block, re.S)
    cfg["point1"] = clean_text(pts[0]) if len(pts) > 0 else ""
    cfg["point2"] = clean_text(pts[1]) if len(pts) > 1 else ""

    m = re.search(r'placeholder="([^"]*)"', block)
    cfg["placeholder"] = m.group(1) if m else ""

    return {k: cfg[k] for k in KEYS}


def process(path):
    t = open(path, encoding="utf-8").read()
    if MARK not in t or "cta:" in t.split("\n---", 3)[1]:
        return None
    j = t.find(MARK)
    s = t.rfind("<!-- =====", 0, j)
    cfg = extract_cfg(t[s:])
    body = t[:s].rstrip()
    lines = body.split("\n")
    close = [i for i, l in enumerate(lines) if l.strip() == "---"][1]
    yml = yaml.safe_dump({"cta": cfg}, sort_keys=False, allow_unicode=True,
                         default_flow_style=False, width=100000).rstrip("\n")
    new = ("\n".join(lines[:close]) + "\n" + yml + "\n" +
           "\n".join(lines[close:]) + "\n")
    if APPLY:
        open(path, "w", encoding="utf-8").write(new)
    return cfg


def main():
    files = []
    for lang in ("en", "pt-br"):
        for dp, _, fs in os.walk(f"content/{lang}"):
            for f in sorted(fs):
                if f.endswith(".md"):
                    p = os.path.join(dp, f)
                    if MARK in open(p, encoding="utf-8").read():
                        files.append(p)
    done = 0
    for p in sorted(files):
        cfg = process(p)
        if cfg is None:
            continue
        done += 1
        if not APPLY:
            print(f"{p}: badge={cfg['badge']} hl={cfg['highlight']} "
                  f"head={cfg['headline'][:50]!r}")
    print(f"{'APPLIED' if APPLY else 'DRY-RUN'}: {done} files")


if __name__ == "__main__":
    main()
