#!/bin/sh
set -eu
version=0.15.1
case "$1" in
  amd64|x86_64)
    target=x86_64-unknown-linux-musl
    digest=a6d077d0a95eed5a2eba715b2dae06be954f624ccbf85758a03f389ded33118c ;;
  arm64|aarch64)
    target=aarch64-unknown-linux-musl
    digest=5aa8d74a3d906e60ea12a66ac2f37f8eef1b14cbad7182a745e393a10c23dcee ;;
  *) echo "Unsupported architecture: $1" >&2; exit 1 ;;
esac
tmp=$(mktemp -d)
trap 'rm -rf "$tmp"' EXIT
archive="typst-$target.tar.xz"
curl -fsSL --retry 3 "https://github.com/typst/typst/releases/download/v$version/$archive" -o "$tmp/$archive"
printf '%s  %s\n' "$digest" "$tmp/$archive" | sha256sum --check
tar -xJf "$tmp/$archive" -C "$tmp" "typst-$target/typst"
install -D -m 755 "$tmp/typst-$target/typst" "$2/typst"
