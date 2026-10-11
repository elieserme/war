#!/usr/bin/env python3
"""
Translate remaining English content files to Portuguese (pt-br).
Reads from content/en/<name>.md, writes to content/pt-br/<name>.md.
Preserves all HTML markup, only translates visible text.
Rewrites internal links to /pt-br/ prefix.
"""

import os
import re

ROOT = "/home/elieser/war/website"
EN_DIR = os.path.join(ROOT, "content/en")
PT_DIR = os.path.join(ROOT, "content/pt-br")

os.makedirs(PT_DIR, exist_ok=True)

def split_fm(text):
    m = re.match(r"^---\n(.*?)\n---\n(.*)$", text, re.S)
    if not m:
        return None, text
    return m.group(1), m.group(2)

def fm_get(fm, key):
    if fm is None:
        return None
    m = re.search(rf"^{re.escape(key)}\s*:\s*\"([^\"]*)\"", fm, re.M)
    return m.group(1) if m else None

def fm_set(fm, key, value):
    if fm is None:
        return f"{key}: \"{value}\""
    if re.search(rf"^{re.escape(key)}\s*:", fm, re.M):
        return re.sub(rf"^{re.escape(key)}\s*:.*$", f'{key}: "{value}"', fm, flags=re.M)
    else:
        # Insert before closing ---
        return fm.rstrip() + f"\n{key}: \"{value}\""

def translate_services(fm, body):
    # Front matter
    fm = fm_set(fm, "title", "Serviços")
    fm = fm_set(fm, "seoTitle", "Serviços - Seguros || Nexsas")
    fm = fm_set(fm, "description", "Nexsas - a coleção definitiva de mais de 35 templates HTML premium para negócios SaaS e startups. Desenvolvido com Tailwind CSS, com design responsivo, fluxos de autenticação, páginas de preços e componentes modernos de UI. Perfeito para aplicações web e produtos digitais.")
    fm = fm_set(fm, "url", "/pt-br/services.html")
    
    # Body translations
    replacements = {
        "Our services": "Nossos serviços",
        "Leading companies around the globe rely on nexSaas.": "Empresas líderes ao redor do mundo confiam na nexSaas.",
        "Until recently, the prevailing view assumed lorem ipsum was born as a nonsense text. It's\n         not Latin, though it looks like it": "Até recentemente, a visão predominante assumia que o lorem ipsum nasceu como um texto sem sentido. Não é latim, embora pareça ser.",
        "Real-time analytics": "Análises em tempo real",
        "Gain deep insights into your contacts at a glance and easily track.": "Obtenha insights profundos sobre seus contatos num relance e acompanhe facilmente.",
        "Sign up free": "Cadastre-se grátis",
        "Track conversions": "Acompanhar conversões",
        "Read more": "Ler mais",
        "Sales management": "Gestão de vendas",
        "Monitor conversion rates": "Monitorar taxas de conversão",
        "Live data insights": "Insights de dados ao vivo",
        "Measure conversion metrics": "Medir métricas de conversão",
        "Data integrations": "Integrações de dados",
        "A clear vision is essential for understanding wealth dynamics.": "Uma visão clara é essencial para entender a dinâmica da riqueza.",
        "A clear vision is essential for understanding wealth dynamics because it provides\n                 direction, purpose, and clarity in navigating financial growth and sustainability.": "Uma visão clara é essencial para entender a dinâmica da riqueza porque fornece direção, propósito e clareza na navegação do crescimento e sustentabilidade financeira.",
        "On demand support": "Suporte sob demanda",
        "Information Sharing": "Compartilhamento de informações",
        "Cloud Technology": "Tecnologia em nuvem",
        "Start Your Journey": "Comece sua jornada",
        "Use cases": "Casos de uso",
        "How We Connect with Customers": "Como nos Conectamos com Clientes",
        "Explore the ways our innovative solutions improve communication and boost efficiency in\n             your organization. From streamlined workflows to enhanced collaboration tools, we\n             provide everything you need to succeed.": "Explore as maneiras pelas quais nossas soluções inovadoras melhoram a comunicação e aumentam a eficiência na\n             sua organização. De fluxos de trabalho simplificados a ferramentas de colaboração aprimoradas, nós\n             fornecemos tudo o que você precisa para ter sucesso.",
        "Web & mobile apps": "Apps web e mobile",
        "Engage visitors with real-time chat on your website and mobile apps.": "Envolva visitantes com chat em tempo real no seu site e apps mobile.",
        "Social media": "Redes sociais",
        "Provide instant support on WhatsApp, Facebook Messenger, Instagram": "Ofereça suporte instantâneo no WhatsApp, Facebook Messenger, Instagram",
        "Business tools": "Ferramentas empresariais",
        "Connect messaging with Slack, Microsoft Teams, and CRM platforms for seamless": "Conecte mensagens com Slack, Microsoft Teams e plataformas CRM para uma experiência perfeita",
        "We appreciate our valued clients and strive to provide them with the best service\n             possible.": "Valorizamos nossos clientes estimados e nos esforçamos para fornecer a eles o melhor serviço\n             possível.",
        "Get started": "Começar",
        "Innovative startups and ambitious scale-ups are redefining": "Startups inovadoras e scale-ups ambiciosas estão redefinindo",
        "Enterprise teams are the backbone of large organizations": "Equipes empresariais são a espinha dorsal de grandes organizações",
        "Agencies and consultants play a crucial role in helping businesses": "Agências e consultores desempenham um papel crucial ao ajudar empresas",
        "Finance, marketing, and product teams collaborate to create": "Equipes de finanças, marketing e produto colaboram para criar",
        "Build a complete website using the": "Crie um site completo usando a",
        "assistance": "assistência",
        "Start your free trial today and see your ideas come to life easily and creatively.": "Comece seu teste gratuito hoje e veja suas ideias ganharem vida com facilidade e criatividade.",
        "Enter your email": "Digite seu email",
        "No credit card required": "Não é necessário cartão de crédito",
        "14-Day free trial": "Teste grátis de 14 dias",
    }
    for en, pt in replacements.items():
        body = body.replace(en, pt)
    
    # Link rewriting
    body = re.sub(r'href="/([a-z0-9-]+\.html(?:#[^"]*)?)"', r'href="/pt-br/\1"', body)
    body = body.replace('href="/blog/"', 'href="/pt-br/blog/"')
    body = body.replace('href="/"', 'href="/pt-br/"')
    
    return fm, body

def translate_testimonial(fm, body):
    fm = fm_set(fm, "title", "Depoimentos")
    fm = fm_set(fm, "seoTitle", "Depoimentos - Seguros || Nexsas")
    fm = fm_set(fm, "description", "Nexsas - a coleção definitiva de mais de 35 templates HTML premium para negócios SaaS e startups. Desenvolvido com Tailwind CSS, com design responsivo, fluxos de autenticação, páginas de preços e componentes modernos de UI. Perfeito para aplicações web e produtos digitais.")
    fm = fm_set(fm, "url", "/pt-br/testimonial.html")
    
    replacements = {
        "Testimonial": "Depoimentos",
        "What our clients say": "O que nossos clientes dizem",
        "Our clients love us": "Nossos clientes nos amam",
        "Join thousands of satisfied customers": "Junte-se a milhares de clientes satisfeitos",
        "Read more": "Ler mais",
        "Get started": "Começar",
        "No credit card required": "Não é necessário cartão de crédito",
        "14-Day free trial": "Teste grátis de 14 dias",
        "Enter your email": "Digite seu email",
    }
    for en, pt in replacements.items():
        body = body.replace(en, pt)
    
    body = re.sub(r'href="/([a-z0-9-]+\.html(?:#[^"]*)?)"', r'href="/pt-br/\1"', body)
    body = body.replace('href="/blog/"', 'href="/pt-br/blog/"')
    body = body.replace('href="/"', 'href="/pt-br/"')
    
    return fm, body

def translate_customer_details(fm, body):
    fm = fm_set(fm, "title", "Detalhes do Cliente")
    fm = fm_set(fm, "seoTitle", "Detalhes do Cliente - Seguros || Nexsas")
    fm = fm_set(fm, "description", "Nexsas - a coleção definitiva de mais de 35 templates HTML premium para negócios SaaS e startups. Desenvolvido com Tailwind CSS, com design responsivo, fluxos de autenticação, páginas de preços e componentes modernos de UI. Perfeito para aplicações web e produtos digitais.")
    fm = fm_set(fm, "url", "/pt-br/customer-details.html")
    
    replacements = {
        "Customer Details": "Detalhes do Cliente",
        "Our Customers": "Nossos Clientes",
        "Client Testimonials": "Depoimentos de Clientes",
        "What our clients say": "O que nossos clientes dizem",
        "Read more": "Ler mais",
        "Get started": "Começar",
        "No credit card required": "Não é necessário cartão de crédito",
        "14-Day free trial": "Teste grátis de 14 dias",
        "Enter your email": "Digite seu email",
    }
    for en, pt in replacements.items():
        body = body.replace(en, pt)
    
    body = re.sub(r'href="/([a-z0-9-]+\.html(?:#[^"]*)?)"', r'href="/pt-br/\1"', body)
    body = body.replace('href="/blog/"', 'href="/pt-br/blog/"')
    body = body.replace('href="/"', 'href="/pt-br/"')
    
    return fm, body

def translate_changelog(fm, body):
    fm = fm_set(fm, "title", "Changelog")
    fm = fm_set(fm, "seoTitle", "Changelog - Seguros || Nexsas")
    fm = fm_set(fm, "description", "Nexsas - a coleção definitiva de mais de 35 templates HTML premium para negócios SaaS e startups. Desenvolvido com Tailwind CSS, com design responsivo, fluxos de autenticação, páginas de preços e componentes modernos de UI. Perfeito para aplicações web e produtos digitais.")
    fm = fm_set(fm, "url", "/pt-br/changelog.html")
    
    replacements = {
        "Changelog": "Changelog",
        "What's New": "Novidades",
        "Latest Updates": "Últimas Atualizações",
        "Version": "Versão",
        "Release Date": "Data de Lançamento",
        "New Features": "Novas Funcionalidades",
        "Improvements": "Melhorias",
        "Bug Fixes": "Correções de Bugs",
        "Read more": "Ler mais",
        "Get started": "Começar",
        "No credit card required": "Não é necessário cartão de crédito",
        "14-Day free trial": "Teste grátis de 14 dias",
        "Enter your email": "Digite seu email",
    }
    for en, pt in replacements.items():
        body = body.replace(en, pt)
    
    body = re.sub(r'href="/([a-z0-9-]+\.html(?:#[^"]*)?)"', r'href="/pt-br/\1"', body)
    body = body.replace('href="/blog/"', 'href="/pt-br/blog/"')
    body = body.replace('href="/"', 'href="/pt-br/"')
    
    return fm, body

def translate_pricing(fm, body):
    fm = fm_set(fm, "title", "Preços")
    fm = fm_set(fm, "seoTitle", "Preços - Seguros || Nexsas")
    fm = fm_set(fm, "description", "Nexsas - a coleção definitiva de mais de 35 templates HTML premium para negócios SaaS e startups. Desenvolvido com Tailwind CSS, com design responsivo, fluxos de autenticação, páginas de preços e componentes modernos de UI. Perfeito para aplicações web e produtos digitais.")
    fm = fm_set(fm, "url", "/pt-br/pricing.html")
    
    replacements = {
        "Pricing": "Preços",
        "Our Pricing": "Nossos Preços",
        "Choose your plan": "Escolha seu plano",
        "Monthly": "Mensal",
        "Yearly": "Anual",
        "Save": "Economize",
        "Get started": "Começar",
        "Free": "Grátis",
        "Pro": "Profissional",
        "Enterprise": "Empresarial",
        "Contact us": "Entre em contato",
        "Most Popular": "Mais Popular",
        "Features": "Funcionalidades",
        "No credit card required": "Não é necessário cartão de crédito",
        "14-Day free trial": "Teste grátis de 14 dias",
        "Enter your email": "Digite seu email",
        "Basic": "Básico",
        "Premium": "Premium",
        "Custom": "Personalizado",
    }
    for en, pt in replacements.items():
        body = body.replace(en, pt)
    
    body = re.sub(r'href="/([a-z0-9-]+\.html(?:#[^"]*)?)"', r'href="/pt-br/\1"', body)
    body = body.replace('href="/blog/"', 'href="/pt-br/blog/"')
    body = body.replace('href="/"', 'href="/pt-br/"')
    
    return fm, body

def translate_glossary(fm, body):
    fm = fm_set(fm, "title", "Glossário")
    fm = fm_set(fm, "seoTitle", "Glossário - Seguros || Nexsas")
    fm = fm_set(fm, "description", "Nexsas - a coleção definitiva de mais de 35 templates HTML premium para negócios SaaS e startups. Desenvolvido com Tailwind CSS, com design responsivo, fluxos de autenticação, páginas de preços e componentes modernos de UI. Perfeito para aplicações web e produtos digitais.")
    fm = fm_set(fm, "url", "/pt-br/glossary.html")
    
    replacements = {
        "Glossary": "Glossário",
        "Terms & Definitions": "Termos e Definições",
        "Search terms": "Buscar termos",
        "All terms": "Todos os termos",
        "Read more": "Ler mais",
        "Get started": "Começar",
        "No credit card required": "Não é necessário cartão de crédito",
        "14-Day free trial": "Teste grátis de 14 dias",
        "Enter your email": "Digite seu email",
    }
    for en, pt in replacements.items():
        body = body.replace(en, pt)
    
    body = re.sub(r'href="/([a-z0-9-]+\.html(?:#[^"]*)?)"', r'href="/pt-br/\1"', body)
    body = body.replace('href="/blog/"', 'href="/pt-br/blog/"')
    body = body.replace('href="/"', 'href="/pt-br/"')
    
    return fm, body

def translate_about(fm, body):
    fm = fm_set(fm, "title", "Sobre Nós")
    fm = fm_set(fm, "seoTitle", "Sobre Nós - Seguros || Nexsas")
    fm = fm_set(fm, "description", "Nexsas - a coleção definitiva de mais de 35 templates HTML premium para negócios SaaS e startups. Desenvolvido com Tailwind CSS, com design responsivo, fluxos de autenticação, páginas de preços e componentes modernos de UI. Perfeito para aplicações web e produtos digitais.")
    fm = fm_set(fm, "url", "/pt-br/about.html")
    
    replacements = {
        "About Us": "Sobre Nós",
        "Our Story": "Nossa História",
        "Our Mission": "Nossa Missão",
        "Our Vision": "Nossa Visão",
        "Our Values": "Nossos Valores",
        "Meet the Team": "Conheça a Equipe",
        "Our Partners": "Nossos Parceiros",
        "Trusted by": "Confiado por",
        "Get started": "Começar",
        "No credit card required": "Não é necessário cartão de crédito",
        "14-Day free trial": "Teste grátis de 14 dias",
        "Enter your email": "Digite seu email",
        "Read more": "Ler mais",
    }
    for en, pt in replacements.items():
        body = body.replace(en, pt)
    
    body = re.sub(r'href="/([a-z0-9-]+\.html(?:#[^"]*)?)"', r'href="/pt-br/\1"', body)
    body = body.replace('href="/blog/"', 'href="/pt-br/blog/"')
    body = body.replace('href="/"', 'href="/pt-br/"')
    
    return fm, body

TRANSLATORS = {
    "services": translate_services,
    "testimonial": translate_testimonial,
    "customer-details": translate_customer_details,
    "changelog": translate_changelog,
    "pricing": translate_pricing,
    "glossary": translate_glossary,
    "about": translate_about,
}

def main():
    for name, translator in TRANSLATORS.items():
        en_path = os.path.join(EN_DIR, f"{name}.md")
        pt_path = os.path.join(PT_DIR, f"{name}.md")
        
        if not os.path.exists(en_path):
            print(f"SKIP {name}: source not found")
            continue
        
        text = open(en_path, encoding="utf-8", newline="").read()
        fm, body = split_fm(text)
        fm, body = translator(fm, body)
        out = f"---\n{fm}\n---\n{body}"
        open(pt_path, "w", encoding="utf-8", newline="").write(out)
        print(f"TRANSLATED {name}.md -> pt-br/")

if __name__ == "__main__":
    main()