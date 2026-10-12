# Nexsas Insurance site — Hugo

This folder is a Hugo static-site conversion of the Nexsas insurance template that was previously
built as plain HTML into `../dist` (a Vite + Tailwind project). The site is multilingual: English
(default, served from `/`) and Brazilian Portuguese (`/pt-br/`).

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
│   └── pt-br/                   # Brazilian Portuguese (/pt-br/)
├── i18n/
│   ├── en.toml                  # UI strings (nav, footer, CTA, blog, meta)
│   └── pt-br.toml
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
│       ├── lang-switcher.html   # EN / PT-BR switcher (fixed top-right)
│       ├── cta.html             # "Get started" CTA section
│       ├── blog-listing.html
│       ├── blog-card.html
│       ├── blog-sidebar.html
│       ├── blog-share.html
│       ├── blog-comments.html
│       ├── pagination.html
│       └── icon-*.html          # small inline SVG icons
├── assets/                      # Hugo Pipes sources, fingerprinted on build
│   ├── favicon.svg
│   └── cache/
│       ├── assets/              # main.css, main.js
│       ├── vendor/              # vendor *.js
│       └── images/              # *.svg and *.png/jpg/jpeg (→ WebP q90)
├── static/                      # verbatim static files + the two blog redirect stubs
│   ├── cache/                   # served as-is from /cache/...
│   │   ├── fonts/  audio/  video/  ...
│   │   └── images/              # checkmark-white.svg, ns-img-221.png, ns-img-501.png
│   ├── blog.html                # redirect stub → /blog/
│   └── blog-details.html        # redirect stub → /blog/
├── archetypes/default.md
├── hugo.toml
└── scripts/
    ├── migrate.sh             # recreates the static tree from ../dist
    ├── to-baseof.py           # converts static/*.html into content/*.md
    ├── clean-placeholders.py  # strips unresolved {=$...} tokens from static pages
    └── localize-templates.py  # rewrites shared templates to use i18n strings
```

## Multilingual configuration

`hugo.toml` declares two languages:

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
[languages.pt-br]
  label = "Português (Brasil)"
  weight = 2
  locale = "pt-br"
  title = "Seguros || Nexsas"
  contentDir = "content/pt-br"
  [languages.pt-br.params]
    description = "..."
    blogIntro = "..."
```

- `defaultContentLanguageInSubdir = false` keeps the English site at the root (`/services.html`).
- `pt-br` is served under its language prefix (`/pt-br/services.html`).
- Per-language `title` and `params` (description, blogIntro) drive `<title>`, SEO meta and the blog intro.

## Static content pages

Every marketing page (`services.html`, `pricing.html`, …) is a child of
`layouts/_default/baseof.html`. Each language stores its own copy:

- Front matter carries `title`, `seoTitle`, `description`, `keywords`,
  `bodyClass`, and `url` (e.g. `url: "/pt-br/services.html"`).
- The body is the original page's `<main>` markup translated into the language.
  `layouts/_default/static.html` emits it verbatim inside the `main` block.
- Internal page links inside bodies are language-prefixed
  (`href="/pt-br/features.html"`); asset links are root-absolute and are
  rewritten/fingerprinted on build (see the asset pipeline below).

### Asset pipeline (fingerprinting & WebP)

CSS, JS, SVG and raster images (`.png`/`.jpg`/`.jpeg`) live under `assets/` and
are processed through Hugo Pipes, so their URLs change whenever the file
changes. Raster images are additionally converted to **WebP at 90% quality**:

- `layouts/partials/head.html` pipes `cache/assets/main.css` (plus SRI).
- `layouts/partials/footer.html` pipes `main.js` and every `cache/vendor/*.js`
  via `layouts/partials/asset-url.html` / `asset-js.html`.
- Layout SVG/raster references (logos, header art, blog avatars) use
  `{{ partial "asset-url.html" "cache/images/..." }}`.
- Open Graph / Twitter images use `layouts/partials/image-permalink.html`,
  which returns an absolute WebP URL.
- Content pages render `.RawContent` verbatim, so their standalone image
  references are rewritten by `layouts/partials/fingerprint-content.html`.

A few files stay on their `static/` path because they are baked into the
compiled Tailwind CSS and cannot be rehashed without rebuilding it:

- `cache/images/icons/checkmark-white.svg` (`before:content-[url(...)]` classes)
- `cache/images/ns-img-221.png` and `cache/images/ns-img-501.png`
  (`bg-[url('/images/...')]` classes, referenced from `main.css`)

`favicon-96x96.png` and `apple-touch-icon.png` (plus `site.webmanifest` icons)
are also left untouched, since PWA/browser icons are requested by convention
rather than through the pipeline. `fonts/`, `audio/` and `video/` remain under
`static/cache/` and are served verbatim.

`scripts/to-baseof.py` performs the original conversion from the `static/*.html` copies
and removes the source files. The blog redirect stubs are intentionally left in `static/`.

## URLs

- English (default): `/services.html`, `/blog/`, `/blog/<slug>/`
- Portuguese: `/pt-br/services.html`, `/pt-br/blog/`, `/pt-br/blog/<slug>/`
- Categories: `/categories/<name>/`, index `/categories/` (per language)
- Tags: `/tags/<name>/`, index `/tags/` (per language)

The original `blog.html` / `blog-details.html` URLs redirect to `/blog/` so inbound links from the
copied static pages keep working.

## robots.txt & sitemap

Both files are generated by Hugo on every build (no `static/` copies):

- `layouts/robots.txt` — rendered to `/robots.txt`. It allows crawling and
  declares the sitemap via the `Sitemap:` directive, using `absURL` so it
  resolves to the production `baseURL`.
- `layouts/sitemapindex.xml` — renders a single combined sitemap at
  `/sitemap.xml` containing **every page of every language**. Each
  translation pair is linked with `<xhtml:link rel="alternate" hreflang=...>`,
  and the default-language URL also gets `hreflang="x-default"`. Hugo also
  still emits per-language sitemaps (`/en/sitemap.xml`, `/pt-br/sitemap.xml`)
  via its embedded sitemap template; they are valid fallbacks but not
  referenced from `robots.txt`.

Pages are excluded from the sitemaps with `sitemap.disable = true` in front
matter — currently the 404 pages (`content/*/404.md`). Extend that when you add
utility pages you do not want indexed.

Because `layouts/sitemapindex.xml` uses the `hugo.Sites` function, the
template requires Hugo ≥ 0.156 (see the version note below).

## Adding or updating a translation

- Each language has its own `content/<lang>/` tree. Hugo pairs pages across languages by identical
  relative paths (e.g. `content/en/services.md` ↔ `content/pt-br/services.md`), which also powers
  the language switcher.
- Shared UI strings (navigation, footer, CTA, blog widgets, meta tags) live in `i18n/<lang>.toml`
  and are referenced from templates with `{{ i18n "key" }}`.
- To add a new language: create a `[languages.xx]` block in `hugo.toml`, copy the `i18n/en.toml`
  keys into `i18n/xx.toml` translated, and create the `content/xx/` tree.

## Writing a post

Create `content/en/blog/my-post.md` (mirror it in `content/pt-br/blog/` for the translated version):

```markdown
---
title: "My post title"
date: 2025-05-14
author: "Esther Howard"
authorImage: "/cache/images/ns-avatar-6.png"
categories: ["Design", "Research"]
tags: ["Product", "Growth"]
image: "/cache/images/ns-img-453.png"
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

Requires Hugo ≥ 0.156 (`layouts/sitemapindex.xml` uses `hugo.Sites`).
Validated with Hugo v0.165.0 (installed via `snap`).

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
- The theme toggle reads `localStorage` and system preferences via `cache/assets/main.js` (source: `assets/cache/assets/main.js`); no forced
  theme attribute is emitted, so the toggle stays functional.