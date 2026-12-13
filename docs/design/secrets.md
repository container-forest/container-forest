# Secrets: SOPS, the git filter, rehydrate

Decisions: [ADR-0003](../adr/0003-secrets-at-rest.md), [ADR-0010](../adr/0010-git-secrets-filter.md). How the agent writes secrets: [src/Agent/CLAUDE.md](../../src/Agent/CLAUDE.md). Aggregator paths are relative to `src/Aggregator`.

## Keys

- **Model:** `AgeKey` (table `AgeKeys`), an X25519 age key pair per environment or stack (ADR-0012). The private part is encrypted with `ISecretProtector` with `SecretPurpose.AgeIdentity`; responses carry only the `recipient`.
- **Rotation:** an environment can have several keys: the new one encrypts new files, and all of them decrypt.
- **Access** (`AgeKeyService`): an administrator or the environment's administrator creates and deletes keys. Everyone who sees the environment sees the public keys: `.sops.yaml` needs them.
- **Generation:** `age-keygen` (`AgeKeygenCli`) creates the pair; its output is parsed and never logged.
- **Recovery keys** (ADR-0024, `RecoveryKey`, table `RecoveryKeys`): public keys only, by name, for every environment or one. `RecoveryKeyService`: an administrator registers and removes any, an environment's administrator those of the environment; a session needs `IdentityConfirmations.Require`, a token doesn't. Removing sets `RemovedAt` and keeps the row (unique name and recipient only among keys in use), so a removed key is still named. Audit `RecoveryKeyRegistered`/`RecoveryKeyRemoved`; both notify `AccountSecurityChanged`.
- **Naming recipients:** `SecretKeyDirectory` (all `AgeKey`s with their owners, all recovery keys) classifies a recipient for an environment: the aggregator's key of an environment or a stack, a recovery key that applies, one of another environment, a removed one, or unknown. Registered = the aggregator's keys and recovery keys that apply.

## Decrypting during a deployment

`SopsDecryptStep` runs right after `GitFetchStep`.

- **What counts as encrypted:** only a file with sops metadata in its own format (`SopsFile.IsEncrypted`), since a file that merely mentions sops or `ENC[` must deploy as it is. The format is chosen by extension, as sops itself does:

  | Format | Marker |
  |---|---|
  | YAML | a top-level `sops:` key |
  | JSON | a `sops` object |
  | dotenv | `sops_version=` |
  | INI | `[sops]` |
  | anything else (binary) | `{"data", "sops"}` |

- **Keys:** only the target environment's. No key, someone else's key or an unreadable private key is a deployment error with a hint.
- **Recipients** (ADR-0024 point 3): before decrypting, every age recipient in each file's metadata is classified (`SecretKeyDirectory`) and every other master key type (`SopsFile.OtherMasterKeys`: pgp, kms, …) counts as unregistered. Unregistered ones are a warning naming the file and the key; under an `Enforce` compose policy they fail the deployment before anything is decrypted, with no exemption for endorsed content. A recovery key that applies and that a file encrypted for the stack lacks is an info line. The identities used are kept in `DeployContext.DecryptionIdentities`.
- **Unchanged pushes** (ADR-0024 point 7, `SkipUnchangedStep`, right after): a `Webhook` deployment whose commits since the deployed one all carry `Forest-Reencrypt: true` (`ICommitInspector.MessagesSinceAsync`, at most 50) is compared with the deployed commit (`ChangedPathsAsync`): within the stack's directory and the `.gitattributes` above it, only sops files may have changed, each decrypting with the same identities to the bytes that run, and `.sops.yaml` only in its recipients (`ISopsConfigReader.SameExceptRecipients`). Then `Deployment.MarkUnchanged`: `DeployPipeline` stops after the step, the deployment succeeds without reaching the agent, and `Stack.RecordUnchangedDeployment` moves only the deployed commit (secrets and compose facts stay). Anything else is an info line and a normal deployment.
- **Result:** the file goes to the agent with `StackFile.secret = true` (tmpfs + a symbolic link); the deployment log shows only paths.
- **`.gitattributes`:** the step checks them first (`GitAttributes`, with `.gitignore` rules for the `filter` attribute only): a file under `filter=forest` without sops metadata is a deployment error. `LibGit2SharpGitSource` puts the `.gitattributes` files of directories above the stack into `GitSnapshot.OuterAttributes`.

## Calling sops

- **`SopsCli`** runs `sops decrypt --filename-override <path> /dev/stdin`: the ciphertext goes through stdin and the plain text through stdout; nothing is written to the aggregator's disk.
- **Environment:** keys are passed in `SOPS_AGE_KEY` (separated by `\n`). `CliProcess` clears the child process's environment (keeping `PATH`), so the aggregator's `CF_*` never reach sops.
- **Errors:** exit code 128 (`CouldNotRetrieveKey`) means "none of the environment's keys is a recipient"; anything else is stderr's first line (sops prints no plain text when decrypting).
- **Binaries:** `scripts/install-sops.sh` installs `sops` and `age-keygen` into the aggregator's image (versions and SHA-256 for amd64/arm64 are in the script; update them there) in a separate Dockerfile stage. Paths and the timeout: `Sops:SopsPath`, `Sops:AgeKeygenPath`, `Sops:Timeout`.
- **Tests:** `SopsToolsTests` with the real tools are skipped without them and fail in CI (`CF_TEST_REQUIRE_SOPS=1`; the same script installs the tools).

## The API for the git filter

`SopsSecretsService`, `Api/Contracts/SopsContracts.cs`, ADR-0010. Both endpoints accept up to 1 MiB of content and have a per-user `sops` rate limit (a token bucket: 300, +60 per 10 s).

**`POST /api/sops/decrypt`**

- **Permission:** `AccessScope.CanDecryptSecrets`. A session has it; a token only with the `secrets` flag (claim `cf:secrets`, never together with read-only).
- **Keys:** those whose `recipient` is in the file's metadata (`SopsFile.AgeRecipients`, only a hint) and whose environment is in the actor's `AccessPolicy.EditorEnvironments`. An unrestricted administrator gets all of them.
- **Refusals:** no aggregator key among the recipients is a `SopsDecryptionException` (422); only other people's environments is a 403.
- **Log:** who and which path, no content.

**`POST /api/sops/encrypt`**

- **Permission:** any actor except a read-only one.
- **Rule:** `YamlSopsConfigReader` picks the first `.sops.yaml` rule by `path_regex` (the path from the repository root, `RegexOptions.NonBacktracking` in place of RE2) and accepts only `age` and the "what to encrypt" parameters. Another key type is a `SopsConfigException` (400).
- **Running:** `SopsCli.EncryptAsync` writes a temporary JSON config with only that rule and runs `sops --config <file> encrypt`. The repository's `.sops.yaml` never reaches sops, so the aggregator never calls KMS, Vault or PGP.
- **Errors:** a sops error is a 422, and only the exit code is logged, since stderr may quote plain text.

## The git filter in the CLI

`src/Cli/Secrets`, ADR-0010; the commands around it: ADR-0021.

**Setup**

- `forest git setup` writes `filter.forest.process` (`forest git filter-process`, the binary's absolute path in single quotes if it's `forest` itself), `filter.forest.required`, `diff.forest.textconv` and `forest.context` to the clone's local config. It also installs a pre-commit hook (`forest secrets check --staged`; it doesn't overwrite someone else's hook) and checks out unchanged encrypted files again under the filter.
- `git teardown` (`GitFilterSetup.Remove`) is the opposite of `setup`: it removes the `filter.forest` and `diff.forest` sections, the `forest.*` keys, its hook and `.git/forest`, and puts the ciphertext back into the working files. Uncommitted changes mean a refusal.

**The filter itself**

- `GitFilterProcess` implements the pkt-line protocol version 2 (`PktLineReader`/`PktLineWriter`) with the clean and smudge capabilities.
- Each file is a `SmudgeOperation` or a `CleanOperation` (Template Method over `FilterOperation`); backends are `ISopsBackend` (`AggregatorSops` through `ForestApi`, `LocalSops` with `forest.localSops`).
- Smudge without access returns the ciphertext and success (the reason goes to stderr once); clean returns `status=error` on any error.
- `FilterCache` (`.git/forest/cache.json`, HMAC key `.git/forest/key`, 0600) gives unchanged plain text the same ciphertext back. Re-encrypting (`Reencryption.Run`) forgets the entries and runs `git add --renormalize`, only in a clone with the filter on (otherwise git would stage the plain text) and only for files decrypted there.

**Finding the stacks** (`AggregatorKeys` in `src/Cli/Commands/SecretsLookup.cs`). The CLI lists the environments, their stacks and keys, and keeps the stacks whose `repositoryUrl` (on the stack response; no credentials) matches one of the clone's remotes. `RepositoryUrls.Normalize` compares host (lower case) and path without the scheme, user, port and `.git`, so the scp form, `ssh://…:2226/…` and `https://…` are one repository. A stack's directory is its compose file's; its key is the stack's own newest one, else the environment's (the aggregator lists the newest first). Directories deployed by several stacks get all their keys.

**Commands** (`src/Cli/Commands/SecretsCommands.cs`, `src/Cli/Commands/SecretsAccessCommands.cs`, `SecretsSyncCommand`):

- `secrets init` without `.sops.yaml` (or with `--force`) writes a rule per stack directory, or a rule without `path_regex` for `--for` or the default environment when no stack is found; with one, it keeps it, puts the repository's sops files under the filter (what `adopt` did) and notes stack directories whose rule doesn't encrypt for their keys (`SecretsRules.NoteDisagreements`). Then `GitFilterSetup.Apply`.
- `secrets protect <path|pattern>` writes the `.gitattributes` lines and checks each file's rule (`SopsConfigFile.RuleFor`, sops' first match). Without a rule it adds one for the directory of the stack that deploys the file, or of the file with `--for`; with one, a different `--for` or selectors give the file's directory a rule of its own, put before the wider rule (the targets' keys or the wider rule's, the wider rule's selectors changed by the flags); it is refused, pointing to `access set`, when the directory has a rule already, is the repository root, or holds protected files the wider rule encrypts now. It needs the aggregator only to add a rule (`ForestCommand.UsesConnectionIfSignedIn`).
- `secrets unprotect` takes the filter off a file: it deletes its own `.gitattributes` line, or for a pattern appends `/<path> -filter -diff`; a deeper `.gitattributes` that still turns the filter on means a rollback and a refusal. By default the clone gets the ciphertext from git back (uncommitted changes mean a refusal); `--plain --yes` stages the plain text. `.sops.yaml` stays.
- `secrets access [list]|set|remove` edit `.sops.yaml`: `set` gives a directory's rule new `age` keys (`Rule.SetAge`, keeping its other keys and comments; of the keys that are no aggregator key it drops removed recovery keys, and unregistered ones with `--drop-unregistered`, and it adds the recovery keys registered for the rule's environments, `AggregatorKeys.WithRecoveryKeys`) or adds a rule; `remove` refuses when a protected file would match no rule. Both re-encrypt the files the rule covered.
- `secrets sync`: `eol=lf` and CRLF ciphertext as described below; each rule key whose environment or stack has a newer key gets the newer one, and rules with a key of the aggregator gain the recovery keys registered for their environments and lose removed ones; it ends with the commit command with the `Forest-Reencrypt: true` trailer; files out of date with their rule are re-encrypted (`--all`: every decrypted file); rules that disagree with the stacks are only reported. `--check` changes nothing and fails when something would change.
- `secrets check` fails on a plain-text file under the filter, on ciphertext with CRLF, and on a file that was a sops file at the base commit (`HEAD`, or `--since` in CI) and is plain text in the index while its `filter` attribute is unspecified: its line was removed by hand. An explicit `-filter` passes; `unprotect --plain` always writes `/<file> -filter -diff` for that reason.
- `secrets sync` leaves files without a rule out of re-encryption (the clean filter would fail the whole `git add`) and reports them; an unreadable `.sops.yaml` only skips the key and rule checks.
- The old names (`adopt`, `add`, `remove`, `updatekeys`, `fix-eol`, `rule list|add|remove`) are hidden commands with `ForestCommand.Renamed`, which prints the new name to stderr.

**Out of date** (`SecretsRules.Staleness`): the age recipients in the file's sops metadata (`SopsFiles.MetadataRecipients`, the `recipient` entries only) differ from its rule's, or its selectors do. `SopsMetadata.Selectors` reads them from the metadata of each format (YAML `sops:` scalars, JSON `sops` object, dotenv `sops_*`, INI `[sops]`); `SopsSelectors` compares the six selectors and `mac_only_encrypted`. sops writes `unencrypted_suffix: _unencrypted` into a file encrypted without a selector, which counts as none.

**`.sops.yaml` editing** (`SopsConfigFile`):

- It works with the lines of the block list `creation_rules`: a comment before a rule belongs to it, and unchanged rules are written as they were. Another shape (flow style, block scalars, key lists) means a refusal.
- A rule's keys are edited in place: `SetAge` replaces the `age` value, `SetSelectors` writes or removes the selector keys and `mac_only_encrypted` (a regex single-quoted); removing a rule's first key moves the list dash to the next one.
- A new rule goes before the first one it overlaps, with the recovery keys registered for its environments (ADR-0024; `--recovery` is a hidden option that fails with the way forward); a rule without `path_regex` goes last. `--encrypted-regex`, `--unencrypted-regex`, `--encrypted-suffix`, `--unencrypted-suffix`, the two comment regexes, `--mac-only-encrypted` and `--encrypt-all` (`SelectorOptions`) set its selectors; two selectors at once are refused, as sops refuses them.

**Line endings.** Git converts them before smudge, so:

- `.gitattributes` lines are written as `filter=forest diff=forest eol=lf` (`SecretsFiles.FilterAttributes`; old ones without `eol` are `LegacyFilterAttributes`, and `AddAttributes` appends `eol=lf` to them).
- `secrets sync` does the same for the root `.gitattributes`, stages ciphertext without CR through `hash-object` + `update-index` (not `git add`, which would also take uncommitted changes to the plain text) and rereads the files.
- `GitFilterSetup.Refresh` also rereads ciphertext that differs from git's only by CR, and returns the checkout's stderr (the reason from the filter).
- `setup`, `status` and `check` warn about rules without `eol=lf`; `check` rejects ciphertext with CRLF.
- Clean strips CR from dotenv and INI (`SopsFiles.PlainForSops`) before caching and encrypting. The aggregator doesn't normalise ciphertext; it only names CRLF in the error (`SopsCli`).

## Secrets in the panel

`StackSecretsService`, `Api/Contracts/SecretContracts.cs`, ADR-0020.

- **Listing** (`GET /api/stacks/{id}/secrets`, anyone who sees the stack) reads the stack's directory at the head or a commit on the branch and keeps the files `SopsFile.IsEncrypted` recognises. Recipients are named from `AgeKey` (`SecretKeyKind`); `Decryptable` means one of them `Serves` the stack. The last commit and `GET …/history` come from `ICommitInspector.HistoryAsync`: the first-parent line, a commit counts when the path's blob differs from its parent's.
- **Revealing** (`POST …/reveal`) needs `Permission.Deploy` on the stack and `AccessScope.CanDecryptSecrets`; a session also needs `IdentityConfirmations.Require`. It decrypts with the keys a deployment of the stack uses (the environment's and the stack's own), not the actor's editable environments as `/api/sops/decrypt` does. The file is read with `ICommitInspector.ReadFileAsync` at a commit `DescendsFromAsync` puts on the branch.
- **A broken MAC.** `SopsCli` maps sops' exit code 51 to `SopsDecryptionException.MacMismatch`; `ignoreMac` adds `--ignore-mac`, only here, never in `SopsDecryptStep`.
- **Partly encrypted files.** `ISopsValueReader` (`YamlSopsValueReader`) reads which values are `ENC[…]` from the ciphertext (YAML and JSON as a node tree, dotenv and INI by lines, without the sops metadata; a binary-format file is one value, `data`, covering the whole plain text) and where those values are in the plain text, so the panel masks only them.
- **Editing** (`PUT …/secrets`, a session with a confirmation, under `ImageUpdateLocks` for the stack) checks that the blob at the head equals the one at `baseCommit`, that the head passes `CommitEndorsementService.CheckHeadAsync`, that the old file decrypts for the stack (and passes its MAC unless `ignoreMac`), and that the head's `.sops.yaml` rule encrypts for a key that serves the stack. It encrypts with `ISopsEncryptor`, compares the values encrypted before and after (`BecomingPlain`, `NewPlain`; either needs `allowPlainValues`), and with `dryRun` stops there. The result carries the ranges of the values the new file encrypts (`ISopsValueReader.Locate` on the edited plain text), so the review masks the added lines as the viewer masks the old ones.
- **The commit**: `IGitWriter.CreateCommitAsync` with the editor as author and the aggregator as committer (`GitFileCommit.CommitterName`), the trailer `Forest-Secret-Edit: <record id>`, signed with the aggregator's key; the `SecretEditRecord` (blob id from `GitObjects.BlobSha`) is saved before the push; a refused push is retried on the new head while the file is unchanged; then `Deployment.QueueFromSecretEdit` through `PushDeploymentGate`, as for image updates.
- **Endorsement**: `CommitEndorsementService` treats a `SecretEditRecord` as one more kind of aggregator commit: the only changed path is the record's, its blob is `BlobSha`, the mode is unchanged, and the editor is active and may still deploy the stack. `VerifyCommitStep` records `CommitEndorsement.SecretEdit`; `ComposePolicyStep` keeps the exemption only when every editor in the chain administers the environment.

## Re-encrypting repositories

ADR-0024 point 5, `ReencryptionService`, `POST /api/reencryptions` (`forest repo reencrypt`, the *Keys* page).

- **Scope and permissions:** repository branches stacks deploy from, all or one repository or those an environment's stacks use; an administrator any, an environment's administrator those every stack of which is in environments they administer. A read-only token gets the dry run only.
- **Plan** per branch at its head: a public repository or a connection without a push token, and a head `CommitEndorsementService.CheckHeadAsync` refuses, are *Skipped* (the plan is still shown). `.sops.yaml` rules are read with `ISopsConfigReader.ReadRules`; a rule with a key of the aggregator (and no other key type) gets each owner's newest key, the recovery keys of its owners' environments, loses removed recovery keys, and keeps unregistered keys unless `dropUnregistered`. Every sops file of the tree (`ICommitInspector.ReadFilesAsync`, up to 1 MiB each) under such a rule (`RuleIndexFor`) whose recipients differ is planned, with a new data key when a recipient goes; files the aggregator can't decrypt or with other key types are left out with a reason.
- **Run:** each file through `ISopsReencryptor` (`SopsCli`: a ciphertext temp file in a 0700 directory, `sops updatekeys --yes` with a one-rule config, or `sops rotate --in-place --add-age … --rm-age …` for a new data key), `.sops.yaml` through `WithRecipients` (each `age` scalar replaced by position, quoting kept), one commit of all of them (`GitFileCommit.OtherFiles`) by the aggregator, signed, with the trailers `Forest-Reencrypt: true` and `Forest-Reencryption: <record id>`. The `ReencryptionRecord` (files with their new blobs and whether the data key changed, the `.sops.yaml` blob, who asked, the reason) is saved before the push; a refused push is planned again on the new head. Audit `ReencryptionRun`, and `ReencryptionCommitted` or `ReencryptionFailed` per branch.
- **Endorsement:** `CommitEndorsementService` finds a re-encryption record by the stack's repository; the commit must change exactly the recorded blobs, `.sops.yaml` only in recipients, and each re-encrypted file of the stack must decrypt to the parent's plain text. It adds nobody: the endorser is the chain's root, and `ComposePolicyStep` walks over it for the exemption. `CommitEndorsement.Reencryption`, `EndorsementProblem.ReencryptionMismatch`.

## Rehydrate

File secrets live in tmpfs and disappear when the host reboots. Docker starts containers before the agent connects, so containers with file secrets fail until rehydrate. The aggregator's signal to send the secrets again is a new `boot_id` in `Hello`.

- **Start:** `DockerEnvironment.RecordConnection` compares the `boot_id` with the previous one. If it's new, `AgentGatewayService` calls `SecretRehydrationService` after `registry.Open` (so deployments go to this agent).
- **Which stacks:** it queues `Deployment.QueueRehydrate` for every stack with `Stack.NeedsRehydration`: there's a `DeployedCommit`, the last successful deployment had secret files (`DeployedWithSecrets`, from `DeployContext.HasSecretFiles`), and the stack isn't a system stack. A stack with an unfinished deployment is skipped: that deployment will send the secrets itself.
- **No action:** the first `Hello` after enrollment (`LastBootId` = null) and a reconnect without a reboot deploy nothing. A failure to queue is only logged; the connection doesn't suffer.
- **A pinned commit** (`IsPinned`, trigger `Rehydrate`, no user, `pull: missing`): the branch may have moved on, and restoring secrets mustn't deploy anything new. `GitFetchStep` still fetches the branch (the cache may be gone) but reads the pinned commit; an unreachable git server is only a warning, and the commit comes from the aggregator's cache.
- **The result** goes to the deployment history and notifications like an ordinary deployment.
- **Caveat:** the stack's source (`ChangeSource`) after the last deployment isn't tracked, and rehydrate reads the pinned commit through the current source.
