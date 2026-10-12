#!/usr/bin/env bash
#
# Recreates the Hugo project layout from the built HTML (../dist) and the theme
# source (../src). It does NOT overwrite hand-written files — use it as a
# reference for how the conversion was done.
#
# Sources:
#   ../dist/blog.html           list header/footer + blog card markup
#   ../dist/blog-details.html   blog post markup (share/comments)
#   ../dist/index.html          home page body
#   ../dist/assets, ../dist/images, ../dist/vendor, ...   static assets
set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
DIST="$ROOT/../dist"
HERE="$ROOT"

echo "This script documents the manual migration. See README.md for the layout."
echo "Static assets and non-blog pages are already copied into static/."

mkdir -p "$HERE/content/blog" "$HERE/layouts/_default" "$HERE/layouts/partials" \
  "$HERE/assets" "$HERE/static" "$HERE/static/cache" "$HERE/archetypes"

# 1. Copy all static assets except the three pages that became templates.
#    Theme assets are split:
#      assets/cache/...  -> processed by Hugo Pipes (fingerprint; raster -> WebP q90)
#      static/cache/...  -> served verbatim (fonts, audio, video) plus the files
#                           embedded in the compiled CSS (checkmark-white.svg,
#                           ns-img-221.png, ns-img-501.png).
for item in assets vendor images fonts audio video; do
  [ -e "$DIST/$item" ] && cp -R "$DIST/$item" "$HERE/static/cache/"
done

# 1b. Move the pipeline-processed files into assets/, keeping CSS-embedded ones
#     in static/.
mkdir -p "$HERE/assets/cache"
for item in assets vendor; do
  [ -e "$HERE/static/cache/$item" ] && mv "$HERE/static/cache/$item" "$HERE/assets/cache/"
done
if [ -d "$HERE/static/cache/images" ]; then
  (
    cd "$HERE/static/cache/images"
    find . -type f \( -name '*.svg' -o -name '*.png' -o -name '*.jpg' -o -name '*.jpeg' \) \
      ! -name 'checkmark-white.svg' ! -name 'ns-img-221.png' ! -name 'ns-img-501.png' -print0 |
      while IFS= read -r -d '' f; do
        rel="${f#./}"
        mkdir -p "$HERE/assets/cache/images/$(dirname "$rel")"
        mv "$f" "$HERE/assets/cache/images/$rel"
      done
  )
fi

for item in favicon.ico favicon-96x96.png apple-touch-icon.png site.webmanifest; do
  [ -e "$DIST/$item" ] && cp -R "$DIST/$item" "$HERE/static/"
done
# Favicon SVG is fingerprinted via Hugo Pipes.
[ -e "$DIST/favicon.svg" ] && cp -R "$DIST/favicon.svg" "$HERE/assets/"

# 2. Copy every page except index/blog/blog-details.
for f in "$DIST"/*.html; do
  base="$(basename "$f")"
  case "$base" in
    index.html|blog.html|blog-details.html) ;;
    *) cp "$f" "$HERE/static/$base" ;;
  esac
done

echo
echo "Done copying. Template files (layouts/**, content/**, config) are versioned by hand."

# 3. Remove leftover {=$...} inject placeholders from the copied pages.
python3 "$HERE/scripts/clean-placeholders.py"

# 4. Turn the copied static pages into content/*.md rendered by baseof.html.
python3 "$HERE/scripts/to-baseof.py"