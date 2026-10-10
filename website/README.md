# Nexsas Insurance site — Hugo

This folder is a Hugo static-site conversion of the Nexsas insurance template that was previously
built as plain HTML into `../dist` (a Vite + Tailwind project).

## Layout

```
hugo/
├── content/
│   ├── <page>.md            # one per converted static page (services, pricing, ...)
│   └── blog/
│       ├── _index.md        # blog list front matter (heading, bodyClass, intro)
│       └── *.md             # blog posts (single pages)
├── layouts/
│   ├── index.html           # home page (copied from dist/index.html)
│   ├── _default/
│   │   ├── baseof.html      # html shell: head + header + main + footer
│   │   ├── static.html      # child of baseof.html for content/<page>.md
│   │   ├── list.html        # blog section list  (/blog/)
│   │   ├── single.html      # blog post           (/blog/<slug>/)
│   │   ├── term.html        # category/tag pages  (/categories/<x>/, /tags/<x>/)
│   │   └── taxonomy.html    # taxonomy index + term dispatcher (see note below)
│   └── partials/
│       ├── head.html        # parameterized <head> (SEO/OG/Twitter)
│       ├── header.html      # navigation (from dist/blog.html)
│       ├── footer.html      # footer + theme toggle + vendor scripts
│       ├── cta.html         # "Get started" CTA section
│       ├── blog-listing.html
│       ├── blog-card.html
│       ├── blog-sidebar.html
│       ├── blog-share.html
│       ├── blog-comments.html
│       └── icon-*.html      # small inline SVG icons
├── static/                  # theme assets + the two blog redirect stubs
│   ├── assets/  vendor/  images/  fonts/  audio/  video/  ...
│   ├── blog.html            # redirect stub → /blog/
│   └── blog-details.html    # redirect stub → /blog/
├── archetypes/default.md
├── hugo.toml
└── scripts/
    ├── migrate.sh             # recreates the static tree from ../dist
    ├── to-baseof.py           # converts static/*.html into content/*.md
    └── clean-placeholders.py  # strips unresolved {=$...} tokens from static pages
```

## Static content pages

Every marketing page (`services.html`, `pricing.html`, …) is a child of
`layouts/_default/baseof.html`. It is stored as `content/<page>.md`:

- Front matter carries `title`, `seoTitle`, `description`, `keywords`,
  `bodyClass`, and `url: "/<page>.html"` (so the original `.html` URLs, and the
  relative links between pages, keep working).
- The body is the original page's `<main>` markup. `layouts/_default/static.html`
  emits it verbatim inside the `main` block, so `baseof.html` supplies the one
  shared `<head>`, `<header>` and `<footer>`.

`scripts/to-baseof.py` performs this conversion from the `static/*.html` copies
and removes the source files (they would otherwise collide with the generated
output). The blog redirect stubs are intentionally left in `static/`.

## URLs

- Blog list: `/blog/`
- Blog post: `/blog/<slug>/`
- Categories: `/categories/<name>/`, index `/categories/`
- Tags: `/tags/<name>/`, index `/tags/`

The original `blog.html` / `blog-details.html` URLs redirect to `/blog/` so inbound links from the
copied static pages keep working.

## Writing a post

Create `content/blog/my-post.md`:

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