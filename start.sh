#!/usr/bin/env bash
set -u
root="$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")" && pwd)"
cd "$root" || exit 2
exec dotnet run --project "$root/src/CodingAssistant.Host/CodingAssistant.Host.csproj"
