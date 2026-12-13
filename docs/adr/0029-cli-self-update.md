# ADR-0029. `forest cli update`: the CLI replaces itself with a release from GitHub, trusting a signature by a key built into it

- Status: accepted
- Date: 2026-12-10

## Context

Every release attaches `forest` binaries for Linux x64 and arm64, macOS arm64 and Windows x64, with `SHA256SUMS` (ADR-0008, `docs/development.md`, "Releases"). Upgrading the CLI meant downloading a binary by hand. The system's own update (ADR-0027) covers the aggregator, `web`, the agents and the bot, not the CLI on people's machines.

The name `forest self-update` is kept for that system update, should it come to the CLI: on the panel it's *System settings → Update*, and its settings are `CF_SYSTEMUPDATES__*`. The CLI updating its own binary needs another name.

What updating a binary in place has to deal with:

- `SHA256SUMS` lives in the same release as the binaries. It catches a broken download, but whoever can change a release (a stolen token, a compromised workflow, GitHub itself) can change both.
- Windows can't overwrite a running `.exe`, but can rename it. Linux and macOS can rename a file over a running binary; the process keeps the old file.
- A binary installed by a package manager (the Nix flake) belongs to the package manager.
- The CLI and the aggregator share a version, and a newer CLI may call endpoints an older aggregator doesn't have.

## Decision

1. **A `forest cli` group** for the binary itself: `forest cli version` (this CLI's version and path, and the aggregator's when signed in, through `GET /api/info`) and `forest cli update`. Updating the system from the CLI, if it comes, is `forest system update`, next to `forest system signing-key`.
2. **Where releases come from:** GitHub's releases API for `container-forest/container-forest`, without a token (the repository is public). `GITHUB_TOKEN`, when set, goes only to `api.github.com`, for the rate limit; downloads never carry it. `forest cli update` takes the latest release, `--to X.Y.Z` a given one (older ones too), `--match-server` the aggregator's version; `--check` only reports (also as JSON), `--force` reinstalls the same version.
3. **What is trusted:** CI signs `SHA256SUMS` with an ECDSA P-256 key, the secret `CLI_RELEASE_SIGNING_KEY`, and attaches `SHA256SUMS.sig` (DER, as `openssl dgst -sha256 -sign` writes it). The public key is built into the CLI (`src/Cli/Updates/cli-release-key.pem`, an embedded resource), and CI checks the signature against that same file. The CLI installs a binary only when the signature is valid for a built-in key, the binary's SHA-256 is the one `SHA256SUMS` lists for its platform, and the downloaded binary, run with `--version`, reports the release's version. A release without `SHA256SUMS.sig` (every release before this one) is refused, not installed with a warning. Rotating the key: the CLI carries the old and new public keys for a release, then the old one goes.
4. **Replacing the binary:** the download goes to a new file next to the binary (`.forest-update-<random>`), so a directory the user can't write fails before anything is downloaded, and the final rename never crosses file systems. On Linux and macOS the old binary is copied to `forest.prev` and the new one renamed over it, so `forest` always names a complete binary. On Windows the running `forest.exe` is renamed to `forest.prev.exe` and the new one takes its name. `forest cli update --rollback` puts `forest.prev` back (on Windows the running binary goes to `forest.exe.old`, deleted on the next start).
5. **Refusals:** a binary under `/nix/store` (update it through Nix), a binary not named `forest` (a development build through `dotnet`), a platform without a release binary.
6. **The aggregator's version:** when signed in, `forest cli update` reads it and warns when it installs a newer CLI; `--match-server` installs the aggregator's version. Not reaching the aggregator only costs the warning.
7. No automatic checks: the CLI asks GitHub only when told to.

## Consequences

- The first update is by hand: older CLIs don't have the command, and releases before this one aren't signed.
- `CLI_RELEASE_SIGNING_KEY` must be set in the repository before the next release; without it the `CLI` workflow attaches the binaries and fails at signing, and `forest cli update` refuses that release until the workflow is run again by hand with the tag.
- Losing the private key means a new key in a release that people install by hand; a leaked key means the same, and the old public key leaves the CLI.
- A fork that publishes its own CLI builds it with its own public key.
