#!/usr/bin/env python3
"""
Update header.html and footer.html to use translated slugs with proper Hugo template syntax.
Variables are assigned with proper {{ }} delimiters.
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
        content = f.read()
    
    for slug in SLUGS:
        escaped = re.escape(slug)
        # Pattern matches href="..." possibly on different line from relLangURL
        pattern = (
            r'(href\s*=\s*["\'])\{\{\s*relLangURL\s+["\']/' + escaped + 
            r'\.html["\']\s*\}\}(["\'])'
        )
        
        def repl(match):
            prefix = match.group(1)
            suffix = match.group(2)
            indent_match = re.search(r'^(\s*)', match.group(0), re.M)
            indent = indent_match.group(1) if indent_match else ''
            
            var_lines = (
                indent + '{{ $slug := index site.Data.slugs.pt-br "' + slug + '" | default "' + slug + '" }}\n' +
                indent + '{{ $url := printf "/%s.html" $slug }}\n' +
                indent + '{{ $href := cond (eq site.Language.Lang "pt-br") (relLangURL $url) (relLangURL "/' + slug + '.html") }}\n'
            )
            return var_lines + prefix + '{{ $href }}' + suffix
        
        content = re.sub(pattern, repl, content)
    
    with open(filepath, "w", encoding="utf-8", newline="") as f:
        f.write(content)
    print(f"Updated {filepath}")

if __name__ == "__main__":
    os.system(f"cd {ROOT} && git checkout -- layouts/partials/header.html layouts/partials/footer.html")
    update_template(os.path.join(ROOT, "layouts/partials/header.html"))
    update_template(os.path.join(ROOT, "layouts/partials/footer.html"))