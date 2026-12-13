# Nexsas Insurance site — Hugo

This folder is a Hugo static-site conversion of the Nexsas insurance template that was previously
built as plain HTML into `../dist` (a Vite + Tailwind project). The site is multilingual: English
(default, served from `/en/`) and Brazilian Portuguese (`/br/`).

## Layout

```
hugo/
├── content/
│   ├── en/                      # English (default language, served from /en/)
│   │   ├── <page>.md            # one per converted static page (services, pricing, ...)
│   │   ├── _index.md            # home page
│   │   └── blog/
│   │       ├── _index.md        # blog list front matter (heading, bodyClass, intro)
│   │       └── *.md             # blog posts (single pages)
│   └── pt-br/                   # Brazilian Portuguese content (/br/)
├── i18n/
│   ├── en.toml                  # UI strings (nav, footer, CTA, blog, meta)
│   └── pt-br.toml
├── layouts/
│   ├── index.html               # home page layout (renders content/<lang>/_index.md)
│   ├── _default/
│   │   ├── baseof.html          # html shell: head + header + main + footer
│   │   ├── static.html          # child of baseof.html for content/<lang>/<page>.md
│   │   ├── list.html            # blog section list  (/en/blog/, /br/blog/)
│   │   ├── single.html          # blog post           (/en/blog/<slug>/)
│   │   ├── term.html            # category/tag pages  (/categories/<x>/, /tags/<x>/)
│   │   └── taxonomy.html        # taxonomy index + term dispatcher (see note below)
│   └── partials/
│       ├── head.html            # parameterized <head> (SEO/OG/Twitter, per-language meta)
│       ├── header.html          # navigation (i18n labels + relLangURL links)
│       ├── footer.html          # footer + theme toggle + vendor scripts
│       ├── lang-switcher.html   # EN / PT-BR switcher (fixed top-right)
│       ├── cta.html             # CTA section (i18n defaults or per-page `cta:` front matter)
│       ├── fingerprint-content.html # fingerprints/+optimizes images in raw-HTML pages
│       ├── meta-description.html # clean, single-line meta description
│       ├── blog-listing.html
│       ├── blog-card.html
│       ├── blog-sidebar.html
│       ├── blog-search-index.html # builds the offline search index (JSON) for the blog
│       ├── blog-search-form.html  # search box + script (blog sidebar, /tags/ and /categories/)
│       ├── blog-search-results.html # results area the search fills in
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
│   │   ├── fonts/               # next-sass.woff and the self-hosted Inter Tight (inter-tight-<version>/)
│   │   └── images/              # checkmark-white.svg, ns-img-221.png, ns-img-501.png
│   ├── blog.html                # redirect stub → /en/blog/
│   └── blog-details.html        # redirect stub → /en/blog/
├── media/                       # unreferenced video/audio, kept in-repo but not published
│   ├── video/
│   └── audio/
├── archetypes/default.md
├── config/                      # environment-aware Hugo configuration
│   ├── _default/hugo.toml       # shared settings (languages, params, markup, ...)
│   ├── development/hugo.toml    # baseURL = http://localhost:1313/, appURL = http://localhost:5174   (hugo server)
│   └── production/hugo.toml     # baseURL = https://decisao.net/, appURL = https://app.decisao.net (hugo build / CI)
└── scripts/
    ├── migrate.sh             # recreates the static tree from ../dist
    ├── to-baseof.py           # converts static/*.html into content/*.md
    ├── clean-placeholders.py  # strips unresolved {=$...} tokens from static pages
    └── localize-templates.py  # rewrites shared templates to use i18n strings
```

## Multilingual configuration

`params.appURL` is the ERP (the frontend). The pt-br "Começar" / "Comece agora" buttons lead to its signup
(`<appURL>/auth/signin`): the header and "Criar Conta" links and the CTA form (`layouts/partials/cta.html`, a GET
with `?email=`, which the signup fills in) through `layouts/partials/app-signup-url.html`; in the content, write
`href="{{< app-signup >}}"` (a shortcode in rendered pages; replaced by `fingerprint-content.html` in the static
pages, which print `.RawContent`). The English pages keep their links.

`config/_default/hugo.toml` declares two languages:

```toml
defaultContentLanguage = "en"
defaultContentLanguageInSubdir = true

[languages]
[languages.en]
  label = "English"
  weight = 1
  locale = "en-us"
  title = "Insurance • Nexsas"
  contentDir = "content/en"
  [languages.en.params]
    description = "..."
    blogIntro = "..."
[languages.br]
  label = "Português (Brasil)"
  weight = 2
  locale = "pt-br"
  title = "Seguros • Nexsas"
  contentDir = "content/pt-br"
  [languages.br.params]
    description = "..."
    blogIntro = "..."
```

- `defaultContentLanguageInSubdir = true` serves every language, including the default (en),
  under its own prefix (`/en/services.html`, `/br/servicos.html`). Hugo also emits a redirect
  from the site root `/` to `/en/`.
- The English site is served under `/en/`; Brazilian Portuguese under `/br/`.
- The URL prefix comes from the **language key** (`en`, `br`), not the `locale`. Portuguese keeps
  `locale = "pt-br"`, so `lang`/`hreflang`/`og:locale` stay `pt-br` while the path is `/br/`.
  Template checks therefore compare `site.Language.Lang` against `"br"`.
- Per-language `title` and `params` (description, blogIntro) drive `<title>`, SEO meta and the blog intro.

## Static content pages

Every marketing page (`services.html`, `plans.html`, …) is a child of
`layouts/_default/baseof.html`. Each language stores its own copy:

- Front matter carries `title`, `seoTitle`, `description`, `keywords`,
  `bodyClass`, and `url` (e.g. `url: "/en/services.html"` for English,
  `url: "/br/servicos.html"` for Portuguese).
- The body is the original page's `<main>` markup translated into the language.
  `layouts/_default/static.html` emits it verbatim inside the `main` block.
- Internal page links inside bodies are language-prefixed
  (`href="/en/features.html"` in English, `href="/br/recursos.html"` in
  Portuguese); asset links are root-absolute (`/cache/...`) and are
  rewritten/fingerprinted on build (see the asset pipeline below).

### CTA section

The closing "Get started" section is no longer copied into every page body.
Instead each page carries a `cta:` front-matter block and
`layouts/partials/static.html` renders `layouts/partials/cta.html` once:

```yaml
cta:
  darkBg: '6'                 # dark:bg-background-<n>
  bg: white                   # white | accent
  aria: Use Case Overview
  badge: green                # yellow | cyan | green | hidden
  badgeText: Get started
  headline: Build a complete website using the assistance
  highlight: false            # true wraps the last word in a coloured <span>
  lead: Start your free trial today...
  button: Get started
  point1: No credit card required
  point2: 14-Day free trial
  placeholder: Enter your email
```

When a page (or a blog/list/taxonomy template) calls `cta.html` with only the
page context, the i18n defaults (`cta_heading`, `cta_text`, `cta_no_card`,
`cta_trial`, `nav_get_started`) are used instead.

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
  references are rewritten by `layouts/partials/fingerprint-content.html`. That
  partial also adds intrinsic `width`/`height` (prevents layout shift),
  `decoding="async"` to every content image and `loading="lazy"` to all but the
  first one.

CSS and JS are minified in the pipeline and **HTML output is minified** via the
`[minify] minifyOutput = true` block in `config/_default/hugo.toml`. Every `<script>` tag emitted
by `asset-js.html` carries `defer`, so vendor JS no longer blocks parsing.

A few files stay on their `static/` path because they are baked into the
compiled Tailwind CSS and cannot be rehashed without rebuilding it:

- `cache/images/icons/checkmark-white.svg` (`before:content-[url(...)]` classes)
- `cache/images/ns-img-221.png` and `cache/images/ns-img-501.png`
  (`bg-[url('/images/...')]` classes, referenced from `main.css`)

`favicon-96x96.png` and `apple-touch-icon.png` (plus `site.webmanifest` icons)
are also left untouched, since PWA/browser icons are requested by convention
rather than through the pipeline. `cache/fonts/` keeps `next-sass.woff` (the
legacy `.eot`/`.ttf`/`.svg` formats were removed) and Inter Tight under
`inter-tight-<version>/` (SIL OFL, from `@fontsource-variable/inter-tight`: Latin
and Latin Extended, normal and italic). The font is served from the site, not
Google Fonts, so no visitor IP address goes to a third party (LGPD/GDPR); its
`@font-face` rules are at the top of `main.css`, and a new version goes in a new
folder because `/cache/*` is cached as immutable. The unreferenced
`video/` and `audio/` files were moved to `media/` so they are no longer
published on every build.

Byte-identical images under `assets/cache/images/` were canonicalised: the
redundant copies were deleted and the surviving file is referenced everywhere.

`scripts/to-baseof.py` performs the original conversion from the `static/*.html` copies
and removes the source files. The blog redirect stubs are intentionally left in `static/`.

## URLs

- English (default): `/en/services.html`, `/en/blog/`, `/en/blog/<slug>/`
- Portuguese: `/br/servicos.html`, `/br/blog/`, `/br/blog/<slug>/`
- Categories: `/en/categories/<name>/`, index `/en/categories/` (per language)
- Tags: `/en/tags/<name>/`, index `/en/tags/` (per language)

The original `blog.html` / `blog-details.html` URLs redirect to `/en/blog/` so inbound links from the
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
  still emits per-language sitemaps (`/en/sitemap.xml`, `/br/sitemap.xml`)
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
- To add a new language: create a `[languages.xx]` block in `config/_default/hugo.toml`, copy the `i18n/en.toml`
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
hugo                 # production build -> ./public (baseURL = https://decisao.net/)
hugo server          # local preview -> http://localhost:1313/ (development baseURL)
hugo server -D       # local preview including drafts
```

Hugo picks the environment automatically: `hugo build` (a.k.a. `hugo`) uses **production**, while
`hugo server` uses **development**. Configuration is split by environment:

```text
config/
├── _default/hugo.toml      # shared settings (languages, params, markup, ...)
├── development/hugo.toml   # baseURL = "http://localhost:1313/"
└── production/hugo.toml    # baseURL = "https://decisao.net/"
```

So local development always resolves URLs to `localhost:1313`, and a plain `hugo` build resolves
them to `decisao.net`. You can force an environment with `hugo --environment <name>`, or
override `baseURL` ad hoc with `hugo --baseURL https://...` or the `HUGO_BASEURL` env var.

Requires Hugo ≥ 0.156 (`layouts/sitemapindex.xml` uses `hugo.Sites`).
Validated with Hugo v0.165.0 (installed via `snap`).

## Deployment (Cloudflare Pages)

Connect the repository and use these build settings:

- **Framework preset:** Hugo (or None)
- **Build command:** `hugo --gc --minify`
- **Build output directory:** `public`
- **Environment variable:** `HUGO_VERSION = 0.165.0`

No `baseURL` variable is needed: `hugo` runs in the production environment, so
`config/production/hugo.toml` supplies `https://decisao.net/`.

Pin `HUGO_VERSION` (or set `HUGO_VERSION` to any ≥ 0.156 release) because Cloudflare's default
Hugo may be older than the `hugo.Sites` feature the sitemap template relies on.

If you also serve branch/preview deployments and want their canonical/OG URLs to point at the
preview host instead of production, override the base URL for those builds, e.g.:

```bash
# in the Cloudflare Pages build command, production branch keeps the default
if [ "$CF_PAGES_BRANCH" != "main" ]; then
  export HUGO_BASEURL="$CF_PAGES_URL/"
fi
hugo --gc --minify
```

## Notes

- `baseURL` is environment-specific: `config/development/hugo.toml` (`http://localhost:1313/`)
  for `hugo server`, `config/production/hugo.toml` (`https://decisao.net/`) for `hugo` builds.
- Pagination uses `[pagination] pagersize = 4` (the top-level `paginate` key was removed in Hugo
  v0.163). Adjust it in `config/_default/hugo.toml`.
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
- The product images are real screens of the web app, never the template mockups: `decisao-dashboard.png` and
  `decisao-dashboard-dark.png` (home hero, 2570×1516: viewport 1285×758 at 2×), `decisao-report-sales.png`
  (1900×1100: viewport 1520×880 at 1.25×), `decisao-report-dre.png` and `decisao-dashboard-chart.png`
  (analytics, 900×1100: viewport 640 wide at 900/640). They come from the demo company of
  `go run ./cmd/dev seed` (Loja Demo), with the theme tab hidden; retake them when the screens change.
  Social proof is only what is true: no stock faces as authors (the blog author image is the brand
  mark, `shared/mark.svg`). The one exception, by the owner's choice, is the home hero's three faces
  (`ns-avatar-1..3`) beside "Feito para MEI e pequenas empresas do Brasil", with a "1+" badge.
- None of the template's art is left: the `ns-img-*` files keep their names (and sizes, so no layout
  moved) but hold our own drawings. Stock photos became brand art (the three circles of the mark over the
  palette, with short product chips) or screens of the app (changelog, support, use cases, about,
  analytics); the template's English widgets became small cards in Portuguese with the demo company's
  values or plain feature names, no made-up numbers of customers or users; the gradient shapes use the
  site's palette. They were drawn in HTML and rendered at 2× by a headless browser; the `.svg` ones wrap
  a PNG. Redraw rather than download stock images when one changes. The exception, by the owner's
  choice, is `ns-img-171.png` (home, beside "Junte-se às pequenas empresas..."): the template's photo,
  with our two chips ("Ordem de serviço aberta", "Peça reservada") drawn over it.
- Each blog post has its own cover in `assets/cache/images/blog/` (761×740, also its share image),
  shared by the three translations of the post, so the covers carry numbers and icons, no words. They
  are drawn on saturated brand gradients that read in both themes. A new post gets a new cover;
  `ns-img-453.png` (`defaultImage`) is only the fallback.
- The theme toggle reads `localStorage` and system preferences via `cache/assets/main.js` (source: `assets/cache/assets/main.js`); no forced
  theme attribute is emitted, so the toggle stays functional.

## Blog search (offline)

The search box in the blog sidebar works entirely in the browser, without any server or worker:

- At build time `layouts/partials/blog-search-index.html` writes one JSON index per language to
  `/cache/search/blog-<lang>.<hash>.json` (fingerprinted, so it is cached long-term). Each entry holds the
  title, description, categories, tags, keywords, plain text and the card pre-rendered by `blog-card.html`.
- `assets/cache/assets/blog-search.js` downloads the index the first time the search box gets focus (or
  when the page is opened with `?q=...`) and matches it locally. Matching ignores case and accents, every
  word must appear in the post, and results are ranked title > tags/categories/keywords > description > body.
- The search box (`blog-search-form.html`) appears in the blog sidebar (blog, tag and category pages) and
  above the term cloud on the `/tags/` and `/categories/` index pages. Any page that includes it also needs
  `blog-search-results.html` and an element marked `data-blog-posts` (the content the results replace).
- Results replace the listing in place, and the query is kept in the URL (`?q=estoque`), so a search can be
  shared as a link. Escape or "Clear search" restores the listing. UI strings live in `i18n/*.toml`
  (`blog_search_*`).
