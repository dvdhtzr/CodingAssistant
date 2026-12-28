#!/usr/bin/env bash
set -u
root="$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")" && pwd)"
cd "$root" || exit 2
if command -v node >/dev/null 2>&1; then
  node "$root/src/CodingAssistant.Web/scripts/ensure-built.mjs" || exit 1
elif [[ ! -f "$root/src/CodingAssistant.Host/wwwroot/product/product.html" ]]; then
  echo "Node.js is required to build the CodingAssistant frontend. Install Node.js 22 or later, then start again." >&2
  exit 1
else
  echo "Node.js was not found, so the existing frontend build is used as it is." >&2
fi
exec dotnet run --project "$root/src/CodingAssistant.Host/CodingAssistant.Host.csproj"
