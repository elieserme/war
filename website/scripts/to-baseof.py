#!/usr/bin/env python3
"""Convert the standalone HTML pages in ``static/*.html`` into Hugo content
files so they are rendered through ``layouts/_default/baseof.html``.

Each page's ``<main>`` markup becomes the body of a ``content/<slug>.md`` file
with front matter (title/description/keywords/bodyClass/url). The page then
uses ``layouts/_default/static.html``, which is a child of ``baseof.html`` and
emits the raw body inside the ``main`` block. The original ``static/*.html``
file is removed so it does not collide with the generated output.

Run from anywhere:  python3 scripts/to-baseof.py
"""

import glob
import html
import os
import re

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
STATIC = os.path.join(ROOT, "static")
CONTENT = os.path.join(ROOT, "content")

# Redirect stubs that intentionally stay static (they point at /blog/).
SKIP = {"blog.html", "blog-details.html"}

TITLE_SUFFIX = re.compile(r"\s*-\s*Insurance\s*\|\|\s*Nexsas\s*$")


def yaml_str(value: str) -> str:
    """Quote a scalar for the YAML front matter."""
    value = re.sub(r"\s+", " ", value).strip()
    return '"' + value.replace("\\", "\\\\").replace('"', '\\"') + '"'


def convert(path: str) -> None:
    base = os.path.basename(path)
    src = open(path, encoding="utf-8", errors="replace").read()

    main_m = re.search(r"<main\b[^>]*>(.*?)</main>", src, re.S | re.I)
    if not main_m:
        print(f"skip (no <main>): {base}")
        return

    title_m = re.search(r"<title[^>]*>(.*?)</title>", src, re.S | re.I)
    seo_title = re.sub(r"\s+", " ", html.unescape(title_m.group(1))).strip() if title_m else base[:-5]
    title = TITLE_SUFFIX.sub("", seo_title).strip()
    title = re.sub(r"\s*\|\|\s*Nexsas\s*$", "", title).strip()

    desc_m = re.search(r'<meta\s+name="description"\s+content="(.*?)"', src, re.S | re.I)
    description = re.sub(r"\s+", " ", html.unescape(desc_m.group(1))).strip() if desc_m else ""

    kw_m = re.search(r'<meta\s+name="keywords"\s+content="(.*?)"', src, re.S | re.I)
    keywords = [k.strip() for k in html.unescape(kw_m.group(1)).split(",") if k.strip()] if kw_m else []

    bodyclass = ""
    body_m = re.search(r"<body\b([^>]*)>", src, re.I)
    if body_m:
        class_m = re.search(r'class="([^"]*)"', body_m.group(1))
        if class_m:
            bodyclass = class_m.group(1)

    front = ["---", f"title: {yaml_str(title)}"]
    front.append(f"seoTitle: {yaml_str(seo_title)}")
    if description:
        front.append(f"description: {yaml_str(description)}")
    if keywords:
        front.append("keywords: [" + ", ".join(yaml_str(k) for k in keywords) + "]")
    front.append('layout: "static"')
    front.append(f'url: "/{base}"')
    if bodyclass:
        front.append(f"bodyClass: {yaml_str(bodyclass)}")
    front.append("---")

    out = os.path.join(CONTENT, base[:-5] + ".md")
    with open(out, "w", encoding="utf-8") as fh:
        fh.write("\n".join(front) + "\n" + main_m.group(1) + "\n")
    os.remove(path)
    print(f"converted {base} -> {os.path.relpath(out, ROOT)}")


def main() -> None:
    for path in sorted(glob.glob(os.path.join(STATIC, "*.html"))):
        if os.path.basename(path) in SKIP:
            print(f"skip (redirect stub): {os.path.basename(path)}")
            continue
        convert(path)


if __name__ == "__main__":
    main()
