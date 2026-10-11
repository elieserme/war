#!/usr/bin/env python3
"""
Update header.html and footer.html to use translated slugs from data/slugs.toml
"""

import os
import re

ROOT = "/home/elieser/war/website"

def update_template(filepath):
    with open(filepath, encoding="utf-8", newline="") as f:
        content = f.read()
    
    # Pattern: {{ relLangURL "/something.html" }} or {{ relLangURL "/something.html#anchor" }}
    # Replace with data-driven version for pt-br
    
    def replace_url(match):
        full = match.group(0)
        inner = match.group(1)  # the path inside relLangURL
        
        # Extract base path and anchor
        if '#' in inner:
            path, anchor = inner.split('#', 1)
            anchor = '#' + anchor
        else:
            path = inner
            anchor = ''
        
        # Remove leading / and .html
        if path == "/":
            return '{{ relLangURL "/" }}'  # home stays same
        if path == "/blog/":
            return '{{ relLangURL "/blog/" }}'  # blog stays same
        
        # Remove / and .html
        slug = path.strip('/')
        if slug.endswith('.html'):
            slug = slug[:-5]
        
        # For pt-br, use translated slug from data file; for en, use original
        # We'll use a template conditional
        return f'{{{{ if eq site.Language.Lang "pt-br" }}}}{{{{ relLangURL (printf "/%s.html" (index site.Data.slugs.pt-br "{slug}" | default "{slug}")){anchor} ) }}}}{{{{ else }}}}{{{{ relLangURL "{path}"{anchor} ) }}}}{{{{ end }}}}'
    
    # Pattern: {{ relLangURL "/path" }} or {{ relLangURL "/path#anchor" }}
    # Note: the inner quotes can be single or double
    pattern = r'\{\{\s*relLangURL\s+["\'](/[^"\']+)["\']\s*\}\}'
    
    new_content = re.sub(pattern, replace_url, content)
    
    if new_content != content:
        with open(filepath, "w", encoding="utf-8", newline="") as f:
            f.write(new_content)
        print(f"Updated {filepath}")
    else:
        print(f"No changes needed in {filepath}")

if __name__ == "__main__":
    update_template(os.path.join(ROOT, "layouts/partials/header.html"))
    update_template(os.path.join(ROOT, "layouts/partials/footer.html"))
    update_template(os.path.join(ROOT, "layouts/partials/blog-comments.html"))