#!/usr/bin/env python3
"""
Update header.html and footer.html to use translated slugs with proper Hugo template syntax.
Fixed: use index() for language key with hyphen (pt-br).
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
    "career-details", "our-manifesto", "brandkit",
]

def update_template(filepath):
    with open(filepath, encoding="utf-8", newline="") as f:
        lines = f.readlines()
    
    new_lines = []
    for line in lines:
        replaced = False
        for slug in SLUGS:
            escaped = re.escape(slug)
            # Pattern: href="{{ relLangURL "/slug.html" }}"
            pattern = (
                r'(href\s*=\s*["\'])\{\{\s*relLangURL\s+["\']/' + escaped + 
                r'\.html["\']\s*\}\}(["\'])'
            )
            if re.search(pattern, line):
                indent = len(line) - len(line.lstrip())
                indent_str = ' ' * indent
                
                var_lines = [
                    indent_str + '{{ $slug := index (index site.Data.slugs "pt-br") "' + slug + '" | default "' + slug + '" }}\n',
                    indent_str + '{{ $url := printf "/%s.html" $slug }}\n',
                    indent_str + '{{ $href := cond (eq site.Language.Lang "pt-br") (relLangURL $url) (relLangURL "/' + slug + '.html") }}\n',
                ]
                new_line = re.sub(pattern, r'\1{{ $href }}\2', line)
                new_lines.extend(var_lines)
                new_lines.append(new_line)
                break
        else:
            new_lines.append(line)
    
    new_content = ''.join(new_lines)
    
    with open(filepath, "w", encoding="utf-8", newline="") as f:
        f.write(new_content)
    print(f"Updated {filepath}")

if __name__ == "__main__":
    os.system(f"cd {ROOT} && git checkout -- layouts/partials/header.html layouts/partials/footer.html")
    update_template(os.path.join(ROOT, "layouts/partials/header.html"))
    update_template(os.path.join(ROOT, "layouts/partials/footer.html"))