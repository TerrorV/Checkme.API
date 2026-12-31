#!/usr/bin/env bash
# Restore, build and test the solution, then test the brand choice of the stack scripts. Exits non-zero on the first failure.
set -euo pipefail

repo_root="$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")/.." && pwd)"
cd "$repo_root"

solution="Checkme.API.sln"

echo "==> Restoring $solution"
dotnet restore "$solution"

echo "==> Building $solution"
dotnet build "$solution" --no-restore --configuration Release --verbosity minimal

echo "==> Testing $solution"
dotnet test "$solution" --no-build --no-restore --configuration Release --verbosity minimal

echo "==> Testing the brand of the stacks"
scripts/test-stack-brand.sh
