#!/usr/bin/env sh
# Regenerates the forest CLI's API client (src/Cli/Api/Generated) from the committed OpenAPI document with Kiota
# (ADR-0008). CI runs it and fails when the committed client differs. Run from anywhere: dotnet tool restore first.
set -eu
cd "$(dirname "$0")/.."

# Left out: endpoints the CLI never calls. Webhooks, deploy hooks and image hooks are for git servers and CI; signing in with a
# password, passkeys, one's own signing keys (ADR-0011) and two-factor authentication (ADR-0019), the Discord link and the
# approval of a CLI login need a session in the panel, which the CLI never has. So do the system's settings, which also
# ask for a fresh password or passkey (ADR-0013), and so does a stack's secrets page (ADR-0020), for which the CLI has the git
# filter. A stack's files (the Compose tab) are for the panel's viewer and editor. Resource usage series are for the panel's graphs; the CLI shows only the current usage.
dotnet kiota generate \
  --language CSharp \
  --openapi src/Aggregator/Api/openapi/ContainerForest.Aggregator.Api.json \
  --output src/Cli/Api/Generated \
  --class-name ForestApiClient \
  --namespace-name ContainerForest.Cli.Api.Generated \
  --exclude-backward-compatible \
  --clean-output \
  --log-level Error \
  --exclude-path "/api/webhooks/**" \
  --exclude-path "/api/deploy-hooks/**" \
  --exclude-path "/api/image-hooks/**" \
  --exclude-path "/api/auth/**" \
  --exclude-path "/api/audit" \
  --exclude-path "/api/settings/**" \
  --exclude-path "/api/stacks/{id}/secrets" \
  --exclude-path "/api/stacks/{id}/secrets/**" \
  --exclude-path "/api/stacks/{id}/files" \
  --exclude-path "/api/stacks/{id}/files/**" \
  --exclude-path "/api/environments/{id}/metrics" \
  --exclude-path "/api/stacks/{id}/metrics" \
  --exclude-path "/api/environments/{id}/unmanaged-stacks/{name}/metrics" \
  --exclude-path "/api/environments/{id}/containers/{containerId}/metrics" \
  --exclude-path "/api/me/discord" \
  --exclude-path "/api/me/passkeys" \
  --exclude-path "/api/me/two-factor" \
  --exclude-path "/api/me/two-factor/**" \
  --exclude-path "/api/me/signing-keys" \
  --exclude-path "/api/me/signing-keys/**" \
  --exclude-path "/api/me/passkeys/**" \
  --exclude-path "/api/me/discord/**" \
  --exclude-path "/api/cli/authorizations/{userCode}/**" \
  --exclude-path "/api/cli/authorizations/{userCode}"
