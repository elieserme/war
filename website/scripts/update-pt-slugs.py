#!/usr/bin/env python3
"""
Update pt-br content files to use translated slugs in URLs and internal links.
"""

import os
import re

ROOT = "/home/elieser/war/website"
PT_DIR = os.path.join(ROOT, "content/pt-br")

# Portuguese slug mapping
SLUG_MAP = {
    "404": "404",
    "about": "sobre",
    "affiliate-policy": "politica-afiliados",
    "affiliates": "afiliados",
    "analytics": "analises",
    "brandkit": "brandkit",
    "career": "carreiras",
    "career-details": "detalhes-carreira",
    "case-study": "estudo-caso",
    "case-study-details": "detalhes-estudo-caso",
    "changelog": "changelog",
    "contact": "contato",
    "customer-details": "detalhes-cliente",
    "customers": "clientes",
    "documentation": "documentacao",
    "download": "download",
    "faq": "faq",
    "features": "recursos",
    "gdpr": "lgpd",
    "glossary": "glossario",
    "glossary-details": "detalhes-glossario",
    "integration": "integracao",
    "legal": "legal",
    "login": "entrar",
    "our-manifesto": "nosso-manifesto",
    "press": "imprensa",
    "pricing": "precos",
    "privacy-policy": "politica-privacidade",
    "process": "processo",
    "referral-program": "programa-indicacao",
    "refund-policy": "politica-reembolso",
    "security": "seguranca",
    "service-details": "detalhes-servico",
    "services": "servicos",
    "signup": "cadastro",
    "success-stories": "historias-sucesso",
    "support": "suporte",
    "team": "equipe",
    "team-details": "detalhes-equipe",
    "terms-conditions": "termos-condicoes",
    "testimonial": "depoimentos",
    "use-cases": "casos-uso",
    "whitepaper": "whitepaper",
    "whitepaper-details": "detalhes-whitepaper",
    "why-choose-us": "por-que-escolher-nos",
}

# Reverse map for link rewriting
EN_TO_PT = {f"/{en}.html": f"/pt-br/{pt}.html" for en, pt in SLUG_MAP.items()}
EN_TO_PT["/blog/"] = "/pt-br/blog/"
EN_TO_PT["/"] = "/pt-br/"

def split_fm(text):
    m = re.match(r"^---\n(.*?)\n---\n(.*)$", text, re.S)
    if not m:
        return None, text
    return m.group(1), m.group(2)

def main():
    for filename in os.listdir(PT_DIR):
        if not filename.endswith(".md") or filename == "_index.md":
            continue
        
        basename = filename[:-3]
        pt_path = os.path.join(PT_DIR, filename)
        
        text = open(pt_path, encoding="utf-8", newline="").read()
        fm, body = split_fm(text)
        
        # Update url front matter
        pt_slug = SLUG_MAP.get(basename, basename)
        new_url = f"/pt-br/{pt_slug}.html"
        
        # Replace url in front matter
        fm = re.sub(
            r'^url\s*:\s*".*"$',
            f'url: "{new_url}"',
            fm,
            flags=re.M
        )
        if not re.search(r'^url\s*:', fm, re.M):
            # Add url if missing (shouldn't happen but safety)
            fm = fm.rstrip() + f'\nurl: "{new_url}"'
        
        # Rewrite internal links in body
        for en_link, pt_link in EN_TO_PT.items():
            body = body.replace(f'href="{en_link}"', f'href="{pt_link}"')
            body = body.replace(f"href='{en_link}'", f"href='{pt_link}'")
            body = body.replace(f'action="{en_link}"', f'action="{pt_link}"')
        
        # Also rewrite any remaining /<page>.html patterns that might have been missed
        def replace_page_link(m):
            full = m.group(0)
            en_page = m.group(1)
            if en_page in SLUG_MAP:
                return full.replace(f"/{en_page}.html", f"/pt-br/{SLUG_MAP[en_page]}.html")
            return full
        
        body = re.sub(r'href="/([a-z0-9-]+)\.html"', replace_page_link, body)
        
        # Write back
        out = f"---\n{fm}\n---\n{body}"
        open(pt_path, "w", encoding="utf-8", newline="").write(out)
        print(f"Updated {filename}: url={new_url}")

if __name__ == "__main__":
    main()