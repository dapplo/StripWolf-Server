#!/usr/bin/env bash
# Prints the version of the current build, the same for the standalone downloads (release.yml) and the image (docker.yml):
#   tag v1.2.0 / v1.2.0-beta.1   ->  1.2.0 / 1.2.0-beta.1                       (a release)
#   push to main                 ->  <next version>-ci.<commits on main>        (a pre-release, e.g. 0.2.0-ci.137)
#   anything else                ->  the branch name ("my-feature")             (never published as a release)
# The next version is the newest stable tag (vX.Y.Z without a suffix) with its minor version raised, or 0.1.0 before the first
# release; the commit count rises with every merge, so pre-releases sort in merge order and below the release they lead to.
# Needs the whole history and the tags (actions/checkout with fetch-depth: 0).
set -euo pipefail

ref="${GITHUB_REF:-}"
ref_name="${GITHUB_REF_NAME:-}"

if [[ "$ref" == refs/tags/v* ]]; then
  echo "${ref_name#v}"
elif [[ "$ref" == refs/heads/main && "${GITHUB_EVENT_NAME:-}" == "push" ]]; then
  latest="$(git tag --list 'v[0-9]*' --sort=-v:refname | grep -E '^v[0-9]+\.[0-9]+\.[0-9]+$' | head -n 1 || true)"
  if [[ -z "$latest" ]]; then
    next="0.1.0"
  else
    IFS=. read -r major minor _ <<< "${latest#v}"
    next="$major.$((minor + 1)).0"
  fi
  echo "$next-ci.$(git rev-list --count HEAD)"
else
  echo "${GITHUB_HEAD_REF:-${ref_name:-dev}}"
fi
