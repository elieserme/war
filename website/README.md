# Nexsas Insurance site — Hugo

This folder is a Hugo static-site conversion of the Nexsas insurance template that was previously
built as plain HTML into `../dist` (a Vite + Tailwind project). The site is multilingual: English
(default, served from `/`), Brazilian Portuguese (`/pt-br/`) and Spanish (`/es/`).

## Layout

```
hugo/
├── content/
│   ├── en/                      # English (default language, served from /)
│   │   ├── <page>.md            # one per converted static page (services, pricing, ...)
│   │   ├── _index.md            # home page
│   │   └── blog/
│   │       ├── _index.md        # blog list front matter (heading, bodyClass, intro)
│   │       └── *.md             # blog posts (single pages)
│   ├── pt-br/                   # Brazilian Portuguese (/pt-br/)
│   └── es/                      # Spanish (/es/)
├── i18n/
│   ├── en.toml                  # UI strings (nav, footer, CTA, blog, meta)
│   ├── pt-br.toml
│   └── es.toml
├── layouts/
│   ├── index.html               # home page layout (renders content/<lang>/_index.md)
│   ├── _default/
│   │   ├── baseof.html          # html shell: head + header + main + footer
│   │   ├── static.html          # child of baseof.html for content/<lang>/<page>.md
│   │   ├── list.html            # blog section list  (/blog/)
│   │   ├── single.html          # blog post           (/blog/<slug>/)
│   │   ├── term.html            # category/tag pages  (/categories/<x>/, /tags/<x>/)
│   │   └── taxonomy.html        # taxonomy index + term dispatcher (see note below)
│   └── partials/
│       ├── head.html            # parameterized <head> (SEO/OG/Twitter, per-language meta)
│       ├── header.html          # navigation (i18n labels + relLangURL links)
│       ├── footer.html          # footer + theme toggle + vendor scripts
│       ├── lang-switcher.html   # EN / PT-BR / ES switcher (fixed top-right)
│       ├── cta.html             # "Get started" CTA section
│       ├── blog-listing.html
│       ├── blog-card.html
│       ├── blog-sidebar.html
│       ├── blog-share.html
│       ├── blog-comments.html
│       ├── pagination.html
│       └── icon-*.html          # small inline SVG icons
├── static/                      # theme assets + the two blog redirect stubs
│   ├── assets/  vendor/  images/  fonts/  audio/  video/  ...
│   ├── blog.html            # redirect stub → /blog/
│   └── blog-details.html    # redirect stub → /blog/
├── archetypes/default.md
├── hugo.toml
└── scripts/
    ├── migrate.sh             # recreates the static tree from ../dist
    ├── to-baseof.py           # converts static/*.html into content/*.md
    ├── clean-placeholders.py  # strips unresolved {=$...} tokens from static pages
    └── localize-templates.py  # rewrites shared templates to use i18n strings
```

## Multilingual configuration

`hugo.toml` declares three languages:

```toml
defaultContentLanguage = "en"
defaultContentLanguageInSubdir = false

[languages]
[languages.en]
  label = "English"
  weight = 1
  locale = "en-us"
  title = "Insurance || Nexsas"
  contentDir = "content/en"
  [languages.en.params]
    description = "..."
    blogIntro = "..."
# [languages.pt-br] → /pt-br/   (title "Seguros || Nexsas")
# [languages.es]    → /es/      (title "Seguros || Nexsas")
```

- `defaultContentLanguageInSubdir = false` keeps the English site at the root (`/services.html`).
- `pt-br` and `es` are served under their language prefixes (`/pt-br/services.html`, `/es/services.html`).
- Per-language `title` and `params` (description, blogIntro) drive `<title>`, SEO meta and the blog intro.

## Static content pages

Every marketing page (`services.html`, `pricing.html`, …) is a child of
`layouts/_default/baseof.html`. Each language stores its own copy:

- Front matter carries `title`, `seoTitle`, `description`, `keywords`,
  `bodyClass`, and `url` (e.g. `url: "/pt-br/services.html"`).
- The body is the original page's `<main>` markup translated into the language.
  `layouts/_default/static.html` emits it verbatim inside the `main` block.
- Internal page links inside bodies are language-prefixed
  (`href="/pt-br/features.html"`); asset links stay root-absolute
  (`src="/images/..."`).

`scripts/to-baseof.py` performs the original conversion from the `static/*.html` copies
and removes the source files. The blog redirect stubs are intentionally left in `static/`.

## URLs

- English (default): `/services.html`, `/blog/`, `/blog/<slug>/`
- Portuguese: `/pt-br/services.html`, `/pt-br/blog/`, `/pt-br/blog/<slug>/`
- Spanish: `/es/services.html`, `/es/blog/`, `/es/blog/<slug>/`
- Categories: `/categories/<name>/`, index `/categories/` (per language)
- Tags: `/tags/<name>/`, index `/tags/` (per language)

The original `blog.html` / `blog-details.html` URLs redirect to `/blog/` so inbound links from the
copied static pages keep working.

## Adding or updating a translation

- Each language has its own `content/<lang>/` tree. Hugo pairs pages across languages by identical
  relative paths (e.g. `content/en/services.md` ↔ `content/pt-br/services.md`), which also powers
  the language switcher.
- Shared UI strings (navigation, footer, CTA, blog widgets, meta tags) live in `i18n/<lang>.toml`
  and are referenced from templates with `{{ i18n "key" }}`.
- To add a new language: create a `[languages.xx]` block in `hugo.toml`, copy the `i18n/en.toml`
  keys into `i18n/xx.toml` translated, and create the `content/xx/` tree.

## Writing a post

Create `content/en/blog/my-post.md` (mirror it in `content/pt-br/blog/` and `content/es/blog/`
for the translated versions):

```markdown
---
title: "My post title"
date: 2025-05-14
author: "Esther Howard"
authorImage: "/images/ns-avatar-6.png"
categories: ["Design", "Research"]
tags: ["Product", "Growth"]
image: "/images/ns-img-453.png"
readTime: 4
description: "Optional SEO description."
---
```

Keep `categories` / `tags` as English slugs — taxonomy term pages are shared across languages.

Use `###` and `####` headings inside the body: the theme's `.details-body` styles target
`h3`, `h4`, `p`, `ul`, `ol`, `img` (h2 is not styled). Paragraphs, lists, images, and quotes all work.

## Build & preview

```bash
cd hugo
hugo                 # builds ./public
hugo server -D       # local preview with drafts
```

Requires Hugo ≥ 0.146. Validated with Hugo v0.163.0 (installed via `mise`:
`mise use -g hugo@0.163.0`).

## Notes

- `baseURL` in `hugo.toml` is a placeholder; set it to your production domain before deploying.
- Pagination uses `[pagination] pagersize = 4` (the top-level `paginate` key was removed in Hugo
  v0.163). Adjust it in `hugo.toml`.
- The language switcher (`layouts/partials/lang-switcher.html`) iterates `hugo.Sites` and links to
  the translated page (or to the other language's home when a page has no translation).
- In-page links (cards, sidebar, taxonomy) use `.RelPermalink` so the site works from any host;
  canonical/OG/Twitter URLs use `absURL` and render fully qualified once `baseURL` is correct.
- Taxonomy layout lookup in this Hugo version routes **both** taxonomy index pages and term pages
  through `layouts/_default/taxonomy.html` when present. That template therefore branches on
  `.Kind` (`term` renders the post listing, anything else renders the term cloud). `term.html`
  remains as a fallback.
- The copied static pages originally contained unresolved `{=$...}` placeholders from the Vite
  build; `scripts/clean-placeholders.py` strips them (run automatically by `scripts/migrate.sh`).
- The theme toggle reads `localStorage` and system preferences via `assets/main.js`; no forced
  theme attribute is emitted, so the toggle stays functional.