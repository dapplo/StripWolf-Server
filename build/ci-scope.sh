#!/usr/bin/env bash
# Decides how much a CI run builds (docs/ci.md), so a pull request does not pay for every platform on every push:
#   full     every platform: pushes to main and tags (they publish), runs started by hand, and pull requests that change
#            how the server is built or packaged (the patterns below)
#   default  a pull request that changes code: one platform per workflow (linux-x64 download, amd64 image); the others
#            still start, skip their steps and succeed, so their checks keep reporting
#   docs     a pull request that changes only documentation: no packages and no images; tests still run
# Prints "scope=<value>" for $GITHUB_OUTPUT. Needs the base branch in the history (actions/checkout with fetch-depth: 0).
set -euo pipefail

if [[ "${GITHUB_EVENT_NAME:-}" != "pull_request" ]]; then
  echo "scope=full"
  exit 0
fi

changed="$(git diff --name-only "origin/${GITHUB_BASE_REF:?}...HEAD")"
printf '%s\n' "$changed" | sed 's/^/changed: /' >&2

# Packaging, native libraries, startup and recovery: what can break on one platform while the others build
full_pattern='^(build/|\.github/workflows/|Dockerfile|\.dockerignore|global\.json|Directory\.(Build|Packages)\.props|sixlabors\.lic|src/StripWolf\.Server/|src/StripWolf\.Server\.Files/Pdf/)|\.csproj$'
docs_pattern='^docs/|\.md$'

if printf '%s\n' "$changed" | grep -qE "$full_pattern"; then
  echo "scope=full"
elif [[ -z "$changed" ]] || printf '%s\n' "$changed" | grep -qvE "$docs_pattern"; then
  echo "scope=default"
else
  echo "scope=docs"
fi
