#!/usr/bin/env python3
"""
Strip unresolved vite-plugin-html-inject placeholders (e.g. {=$class}) from the
copied static HTML pages. After the original Vite build these tokens remain
literal in the emitted HTML; removing them keeps the pages from showing raw
tokens to visitors.

Usage: python3 scripts/clean-placeholders.py [dir]
"""
import glob
import os
import re
import sys

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
TARGET = sys.argv[1] if len(sys.argv) > 1 else os.path.join(ROOT, "static")
# Known real value for the footer gradient art (decorative, hidden by default).
GRADIENT_IMG = "/cache/images/ns-img-dark-209.svg"

TOKENS = {
    "{=$class}": "",
    "{=$bg-gradient-class}": "",
    "{=$bg-gradient-img}": GRADIENT_IMG,
    "{=$default-theme}": "",
    "{=$hide-theme-toggle}": "",
    "{=$span-text}": "",
    "{=$span-class}": "",
    "{=$badge-text}": "",
    "{=$badge-class}": "",
    "{=$team-bg-class}": "",
    "{=$card-class}": "",
    "{=$card-bg-class}": "",
    "{=$bg-color}": "",
    "{=$text-color}": "",
    "{=$text-class}": "",
    "{=$avatar-bg-class}": "",
    "{=$avatar-class}": "",
    "{=$cta-heading}": "",
    "{=$cta-btn-text}": "",
    "{=$description}": "",
}

pattern = re.compile("|".join(re.escape(k) for k in TOKENS))
count = 0
for path in glob.glob(os.path.join(TARGET, "**", "*.html"), recursive=True):
    with open(path, encoding="utf-8") as fh:
        content = fh.read()
    fixed = pattern.sub(lambda m: TOKENS[m.group(0)], content)
    if content != fixed:
        with open(path, "w", encoding="utf-8") as fh:
            fh.write(fixed)
        count += 1
print(f"{count} file(s) cleaned")