# WWW

Hugo static site for [decisao.net](https://decisao.net) — multilingual (pt-br, en, es).

## Prerequisites

- [mise](https://mise.jdx.dev) — installs Hugo and Node automatically
- Hugo 0.163.0+ (pinned in `mise.toml`)

## Quick start

```sh
# Install tools (Hugo, Node)
mise install

# Start dev server with live reload
hugo server

# Build for production
hugo --environment production --minify
```

The production build outputs to `public/`. Set `baseURL` in `config/production/` before deploying.

## Project structure

```
content/          # Markdown content per language
  modules/        # Product module pages (vendas, servicos, financeiro)
  pages/          # Static pages (about, contact, pricing, app)
  legal/          # Legal pages (privacy, terms)
  faq/            # FAQ pages
layouts/          # Hugo templates
  _default/       # baseof, single, list
  pages/          # Page-specific layouts
  modules/        # Module-specific layouts
  partials/       # header, footer
assets/           # Hugo Pipes assets (symlinked to static/cache)
static/           # Static files
  _headers        # Cloudflare headers (CSP, HSTS, etc.)
  cache/          # CSS, JS, images, fonts
config/           # Hugo config
  _default/       # Shared config
  production/     # Production overrides (baseURL, API URL, brand info)
i18n/             # Translation strings (currently empty — content-based i18n)
```

## Adding content

Create a new page in `content/<section>/<name>/_index.<lang>.md`:

```yaml
---
title: "Page Title"
description: "SEO description"
date: 2024-01-01
---
Content here...
```

Available languages: `en`, `pt-br`, `es`.

## Key config

| Setting | Dev | Production |
|---|---|---|
| `APPURL` | `http://127.0.0.1:8000` | `https://api.decisao.net` |
| `baseURL` | `/` | `https://decisao.net` |
| `SITENAME` | `DEV` | (set in production config) |

Override any param in `config/production/params.yml`.

## Cloudflare rules for language detection

- setup a custom redirect rule _(below example for pt-br language)_:

```
(http.host eq "decisao.net") and starts_with(http.request.accepted_languages[0], "pt") and not starts_with(http.request.uri.path, "/pt-br") and not starts_with(http.request.uri.path, "/en") and not starts_with(http.request.uri.path, "/es") and not starts_with(http.request.uri.path, "/assets") and not starts_with(http.request.uri.path, "/favicon.ico") and not starts_with(http.request.uri.path, "/apple-touch-icon.png") and not starts_with(http.request.uri.path, "/apple-touch-icon-precomposed.png") and not starts_with(http.request.uri.path, "/cdn-cgi") and not starts_with(http.request.uri.path, "/cf-fonts")
```

- Type: **Dynamic**
- Status Code: **302 - Temporary redirect**
- Expression:
```
concat("https://",http.host,"/pt-br",http.request.uri.path)
```

- For partial language code (like only pt) create another simple rule with same Expression but with custom:

```
(http.host eq "decisao.net") and ((http.request.uri.path eq "/pt") or (http.request.uri.path eq "/pt/"))
```

## Cloudflare cache config

- Create a new cache rule with **Custom filter expression**
- Field: **URI Full**
- Operator: **Wildcard**
- Value: **https://decisao.net/***
- Cache eligibility: **Eligible for cache**
- Edge TTL: **Use cache-control header if present, cache request with Cloudflare's default TTL for the response status if not**
- Browser TTL: **Override origin and use this TTL (1 year)**
- Use Origin error page pass-thru: **Enabled**
