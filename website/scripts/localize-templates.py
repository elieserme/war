#!/usr/bin/env python3
"""Localize the shared templates with Hugo i18n.

Replaces known English UI strings in the shared partials and page templates
with ``{{ i18n "key" }}`` lookups and rewrites page hrefs to ``relLangURL`` so
they pick up the current language prefix. The authoritative English strings
live in ``i18n/en.toml``.
"""

import os
import re
import tomllib

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))

with open(os.path.join(ROOT, "i18n", "en.toml"), "rb") as fh:
    LANG = tomllib.load(fh)

# Keys handled by targeted edits below, not by blanket string replacement.
BLANKET_SKIP = {
    "blog_min",
    "blog_min_read",
    "blog_comment_text",
    "tax_terms",
    "tax_browse",
    "tax_under",
}

# value -> key lookup, longest first so longer phrases win (e.g. "Submit
# contact form" before "Submit"). Entity forms are mapped to the same key.
REPL = {}
for key, value in LANG.items():
    if key in BLANKET_SKIP or isinstance(value, dict):
        continue
    REPL[value] = key
    if "&" in value:
        REPL[value.replace("&", "&amp;")] = key

# Entity forms that differ from the source value.
REPL["Copyright &copy;Nexsas \u2013 smart application for modern business"] = "footer_copyright"

FILES = [
    "layouts/partials/header.html",
    "layouts/partials/footer.html",
    "layouts/partials/cta.html",
    "layouts/partials/blog-sidebar.html",
    "layouts/partials/blog-comments.html",
    "layouts/partials/blog-share.html",
    "layouts/partials/blog-card.html",
]


def replace_strings(text: str) -> str:
    for value, key in sorted(REPL.items(), key=lambda item: -len(item[0])):
        text = text.replace(value, '{{ i18n "%s" }}' % key)
    return text


def main() -> None:
    for rel in FILES:
        path = os.path.join(ROOT, rel)
        src = open(path, encoding="utf-8", newline="").read()
        out = replace_strings(src)
        if rel in ("layouts/partials/header.html", "layouts/partials/footer.html"):
            out = re.sub(
                r'href="/([a-z0-9-]+\.html(?:#[^"]*)?)"',
                'href="{{ relLangURL "/\\1" }}"',
                out,
            )
            out = out.replace('href="/blog/"', 'href="{{ relLangURL "/blog/" }}"')
            out = out.replace('href="/"', 'href="{{ relLangURL "/" }}"')
        open(path, "w", encoding="utf-8", newline="").write(out)
        print("localized", rel)


if __name__ == "__main__":
    main()