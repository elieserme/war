#!/usr/bin/env python3
"""
Update header.html and footer.html to use translated slugs with cleaner template syntax.
"""

import os
import re

ROOT = "/home/elieser/war/website"

# All slugs that need translation
SLUGS = [
    "about", "services", "features", "blog", "affiliates", "referral-program",
    "login", "signup", "download", "integration", "documentation", "faq",
    "case-study", "whitepaper", "support", "use-cases", "success-stories",
    "analytics", "changelog", "glossary", "security", "gdpr", "privacy-policy",
    "terms-conditions", "refund-policy", "affiliate-policy", "legal", "press",
    "pricing", "process", "team", "career", "testimonial", "customers",
    "customer-details", "team-details", "service-details", "why-choose-us",
    "glossary-details", "case-study-details", "whitepaper-details",
    "career-details", "our-manifesto", "brandkit", "signup", "signup",
]

def update_template(filepath):
    with open(filepath, encoding="utf-8", newline="") as f:
        content = f.read()
    
    # Pattern: {{ relLangURL "/something.html" }} or {{ relLangURL "/something.html#anchor" }}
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
        
        # Special cases
        if path == "/":
            return '{{ relLangURL "/" }}'
        if path == "/blog/":
            return '{{ relLangURL "/blog/" }}'
        
        # Remove leading / and .html
        slug = path.strip('/')
        if slug.endswith('.html'):
            slug = slug[:-5]
        
        # For each slug, generate clean template code
        if slug in SLUGS:
            # Use a variable assignment for cleaner parsing
            template = (
                '{{ $slug := index site.Data.slugs.pt-br "%s" | default "%s" }}'
                '{{ $url := printf "/%%s.html" $slug }}'
                '{{ if eq site.Language.Lang "pt-br" }}{{ relLangURL $url%s }}{{ else }}{{ relLangURL "%s"%s }}{{ end }}'
            ) % (slug, slug, anchor, path, anchor)
            return template
        else:
            # Fallback for unknown slugs
            return full
    
    # Pattern: {{ relLangURL "/path" }} or {{ relLangURL "/path#anchor" }}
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