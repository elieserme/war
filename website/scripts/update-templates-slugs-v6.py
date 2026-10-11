#!/usr/bin/env python3
"""
Update header.html and footer.html to use translated slugs with proper Hugo template syntax.
Variable assignments are placed BEFORE the <a> tag, not inside it.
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
        # Pattern: <a ... href="{{ relLangURL "/slug.html" }}" ...
        # We need to match the entire <a> tag and replace with proper structure
        pattern = (
            r'(<a\s[^>]*href\s*=\s*["\'])\{\{\s*relLangURL\s+["\']/' + escaped + 
            r'\.html["\']\s*\}\\}(["\'])'
        )
        
        def repl(match):
            before_href = match.group(1)  # <a ... href="
            after_href = match.group(2)   # " class="..."
            
            # Find the start of the <a tag
            tag_start = match.start()
            # Find the beginning of the <a tag (could be on previous lines)
            line_start = content.rfind('\n', 0, tag_start) + 1
            # Actually, we need to insert variable assignments BEFORE the <a tag
            # So we replace from line_start to match.end()
            
            indent_match = re.search(r'^(\s*)', content[line_start:tag_start], re.M)
            indent = indent_match.group(1) if indent_match else ''
            
            var_block = (
                indent + '{{ $slug := index site.Data.slugs.pt-br "' + slug + '" | default "' + slug + '" }}\n' +
                indent + '{{ $url := printf "/%s.html" $slug }}\n' +
                indent + '{{ $href := cond (eq site.Language.Lang "pt-br") (relLangURL $url) (relLangURL "/' + slug + '.html") }}\n'
            )
            
            # Replace from line_start to match.end() with var_block + modified tag
            new_tag = var_block + content[line_start:match.end()].replace(
                match.group(0), before_href + '{{ $href }}' + after_href
            )
            
            return content[line_start:match.end()].replace(
                match.group(0), before_href + '{{ $href }}' + after_href
            )
        
        # This is getting too complex for regex. Let's use a different approach.
        return match.group(0)
    
    return content

# Actually, this regex approach is too fragile. Let me use a line-by-line parser instead.

def update_template_simple(filepath):
    with open(filepath, encoding="utf-8", newline="") as f:
        lines = f.readlines()
    
    new_lines = []
    i = 0
    while i < len(lines):
        line = lines[i]
        
        # Check if this line contains href="{{ relLangURL "/slug.html" }}"
        replaced = False
        for slug in SLUGS:
            # Pattern: href="{{ relLangURL "/slug.html" }}"
            pattern = r'(href\s*=\s*["\'])\{\{\s*relLangURL\s+["\']/' + re.escape(slug) + r'\.html["\']\s*\}\}(["\'])'
            if re.search(pattern, line):
                indent = len(line) - len(line.lstrip())
                indent_str = ' ' * indent
                
                # Insert variable assignments before this line
                var_lines = [
                    indent_str + '{{ $slug := index site.Data.slugs.pt-br "' + slug + '" | default "' + slug + '" }}\n',
                    indent_str + '{{ $url := printf "/%s.html" $slug }}\n',
                    indent_str + '{{ $href := cond (eq site.Language.Lang "pt-br") (relLangURL $url) (relLangURL "/' + slug + '.html") }}\n',
                ]
                new_line = re.sub(pattern, r'\1{{ $href }}\2', line)
                new_lines.extend(var_lines)
                new_lines.append(new_line)
                replaced = True
                break
        
        if not replaced:
            new_lines.append(line)
        
        i += 1
    
    new_content = ''.join(new_lines)
    
    with open(filepath, "w", encoding="utf-8", newline="") as f:
        f.write(new_content)
    print(f"Updated {filepath}")

if __name__ == "__main__":
    os.system(f"cd {ROOT} && git checkout -- layouts/partials/header.html layouts/partials/footer.html")
    update_template_simple(os.path.join(ROOT, "layouts/partials/header.html"))
    update_template_simple(os.path.join(ROOT, "layouts/partials/footer.html"))