#!/usr/bin/env sh
# Regenerates nix/forest-deps.json, the NuGet packages the Nix build of the forest CLI (flake.nix) restores
# offline. Run it after changing the CLI's packages (Directory.Packages.props, src/Cli/*.csproj) or updating
# flake.lock; the Nix workflow fails while the file is stale. Needs Nix with flakes; run from anywhere.
set -eu
cd "$(dirname "$0")/.."

script=$(nix build .#forest.fetch-deps --no-link --print-out-paths)
"$script" nix/forest-deps.json
