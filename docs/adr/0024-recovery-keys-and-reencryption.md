# ADR-0024. Recovery keys registered on the aggregator, re-encrypting repositories, and skipping a deploy whose plain text didn't change

- Status: accepted
- Date: 2026-12-06

## Context

A sops file in a deployment repository is encrypted for the age keys its `.sops.yaml` rule lists:

- the keys of the environments and stacks that deploy it (ADR-0010, ADR-0012), whose private parts only the aggregator has;
- anything else someone wrote into the rule.

The "anything else" is today's recovery mechanism: `forest secrets init --recovery age1…` adds a backup key to every rule, and `access set` keeps "the keys every rule has that belong to no environment". ADR-0021 called this a guess and left it for this step. What goes wrong:

- **Nobody controls who can read the secrets.** Anyone who can push can add their own key to a rule and run `sync`: from then on they decrypt every file under that rule without the aggregator, its permissions or its audit log. The aggregator decrypts these files at every deployment but can't tell a backup key from a stranger's.
- **A recovery key is unnamed.** The panel (ADR-0020) and `access list` show it as *unknown key*. Nobody can say whose key it is, whether it is still kept, or which repositories have it.
- **Changing the set of keys means visiting every clone.** Adding a backup key, retiring one, or moving to an environment's new key (`forest env key create`) takes `access set` or `sync` in a clone of every repository, run by someone who can decrypt it there. For a dozen deployment repositories this doesn't happen.
- **Re-encrypting redeploys.** A commit that only re-encrypts files is a push like any other: every stack deploying from the branch redeploys, and a stack with *restart on file change* restarts its containers, for content that is exactly the same.
- **Losing the aggregator's key ring loses the secrets** unless a recovery key is in every file (ADR-0010's consequences; ADR-0014's backup helps only if the backup itself survives).

The roadmap of 2026-11-29 settled the outline:

- only administrators register keys, and an environment's administrators for their own environment;
- a file encrypted for a key that isn't registered is a deploy warning, and a refusal when the environment's compose policy is *Enforce*;
- the aggregator re-encrypts repositories itself, with a dry run first;
- a commit marked with a trailer whose plain text didn't change can skip the deploy;
- removing a key is not revoking it.

Options considered:

1. **Keep recovery keys in the clones** and only name them in a local file. Changes nothing about control or reach. Rejected.
2. **Let the aggregator hold the recovery keys' private parts** as well. Then it isn't a recovery key: losing the aggregator loses it too. Rejected; the aggregator stores only the public recipient.
3. **Register recipients on the aggregator; the CLI and the aggregator write them into rules; deployments check every file's recipients against the register; the aggregator re-encrypts repositories with an aggregator commit record** (chosen).
4. **Open a pull request per repository** instead of committing. Needs the git servers' APIs, as ADR-0015's and ADR-0020's PR modes; deferred with them.

## Decision

### 1. Registered recovery keys

A **recovery key** is an age recipient registered on the aggregator by name:

| Field | |
|---|---|
| `Name` | "offline-backup", "alice-yubikey"; unique among keys that aren't removed |
| `Recipient` | `age1…`, X25519 only (as `AgeKey`); unique among keys that aren't removed |
| `EnvironmentId` | null: every environment; otherwise one environment |
| `Description` | optional: where it is kept, who holds it |
| `CreatedBy`, `CreatedAt` | |
| `RemovedBy`, `RemovedAt` | set on removal; the row stays (point 6) |

- **The aggregator stores only the public recipient.** The private part stays wherever its holder keeps it (offline, a password manager, a YubiKey's paper backup). Invariant 1 doesn't change: the only private age keys on the aggregator are its own.
- **Who:** an administrator registers and removes any key. An environment's administrator (ADR-0012) registers and removes keys of that environment only. Everyone signed in can list the keys that apply to environments they see: names and public keys aren't secret, and the CLI needs them (point 4).
- **A session needs a fresh identity confirmation** (ADR-0013) to register or remove a key: a registered key reads secrets. A token needs to be not read-only.
- **Audit and notifications:** `RecoveryKeyRegistered`, `RecoveryKeyRemoved`, with the name, the recipient and the environment. Both raise the existing *account security changed* notification event: a registered key is a way into the secrets, like a new administrator.
- **A key applies to a rule** when it is global, or its environment is one of the rule's owners' environments (an environment key `R2`, or a stack key `R2/app`, means environment R2).
- Plugin recipients (`age1yubikey1…`, `age1tpm1…`) and SSH recipients are out of scope for now: the aggregator would need the plugin to encrypt for them.

### 2. Registered and unregistered recipients

For a sops file deployed to environment E, a recipient is **registered** when it is:

- an `AgeKey` of any environment or stack (the aggregator's own keys: reading through them goes through the aggregator's permissions), or
- a recovery key that isn't removed and is global or E's.

Everything else is **unregistered**: an age key nobody registered, a recovery key of another environment, a removed recovery key, and any non-age master key in the metadata (`pgp`, `kms`, `gcp_kms`, `azure_kv`, `hc_vault`), which the register can't hold.

### 3. The deploy check

`SopsDecryptStep` reads each file's metadata before decrypting it, and for each unregistered recipient:

- logs a warning naming the file and the key (the recipient, or "removed recovery key *offline-2025*", or "recovery key *x* of environment L1"), under every compose policy mode;
- refuses the deployment when the environment's compose policy is *Enforce*, before anything is decrypted. ADR-0012's exemption for endorsed content does not apply: the fix is registering the key, which the same administrator can do in a minute.

A registered key that a file **lacks** is a note in the log, not a warning ("not yet re-encrypted for recovery key *offline-backup*").

The check is detection, not prevention: by the time a file encrypted for a stranger's key is deployed, the stranger can already read it in git. What it adds is that nobody can quietly do so, and that the deployment's log and the policy say who else can read the secrets. Preventing the push is the git server's job (branch protection, signed commits).

### 4. The CLI

The lookup of ADR-0021 point 2 also returns the recovery keys (`GET /api/recovery-keys`):

- **`init`, `protect` (a new rule) and `access set`** add the keys that apply to the rule, named in the output.
- **`sync`** adds the applying keys a rule lacks and removes removed ones, alongside the rotation of ADR-0021 point 6.2. It then re-encrypts the files as it does today (ADR-0021 point 1). Removing a key needs a new data key, so files that lose a recipient are re-encrypted with `sops rotate` semantics, not `updatekeys` (point 6).
- **Unregistered keys are kept, not removed,** in rules the CLI changes: removing them is an access decision. `access list`, `status` and `check` name each one, and `sync` prints the command that removes it (`forest secrets access set <dir> --drop-unregistered`).
- **`sync` ends with the commit to make:** `git commit -m "…" --trailer "Forest-Reencrypt: true"` (point 7).
- **`--recovery` is removed** from `init` and `access set`. Given, it fails with a usage error that points to `forest recovery-key add`. The "keys every rule has" guess goes away.
- **New commands:** `forest recovery-key list | add <name> <age1…> [--env <environment>] [--description …] | remove <name>`, and `forest repo reencrypt` (point 5).

Without a sign-in the CLI works offline as before; it just can't name or add recovery keys.

### 5. The aggregator re-encrypts repositories

After registering or removing a key, or creating an environment's new key, a person asks the aggregator to bring repositories in line:

`POST /api/reencryptions` with a scope (all repositories, an environment's, or one) and `dryRun`. The CLI is `forest repo reencrypt [<repository>] [--env <environment>] [--drop-unregistered] [--dry-run]`; the panel offers it after a key changes.

**Which repositories:** those stacks deploy from, on each branch a stack deploys, through the connection's write account (ADR-0015 point 5). Repositories the aggregator doesn't know, or can't write to, are listed and left for `forest secrets sync` in a clone.

**For each repository branch, at its head:**

1. **The rules.** For each rule of `.sops.yaml` whose keys include at least one of the aggregator's keys (others are left alone):
   - each owner's older keys are replaced by its newest (ADR-0021 point 6.2);
   - recovery keys that apply are added, removed ones are dropped;
   - unregistered keys stay, unless `--drop-unregistered`.

   Only the `age` values change; selectors, comments and everything else stay. The aggregator replaces each `age` scalar in place by its YAML position (as `YamlComposeImageRewriter` replaces tags), keeping its quoting; a rule whose recipients aren't on one line (a list, a block scalar) is refused. The CLI keeps its own line editor (ADR-0021).
2. **The files.** Each sops file in the tree (by content, as the deployment finds them) whose rule changed, or whose recipients differ from its rule's, is re-encrypted for the rule's recipients:
   - decrypted with whichever of the aggregator's keys it is encrypted for;
   - encrypted again keeping its metadata as it is (selectors, `mac_only_encrypted`), with the same data key when recipients are only added (`sops updatekeys`), and a **new data key** when any recipient is removed (`sops rotate --add-age … --rm-age …`, one step, so the aggregator's own key may be the one removed);
   - a file the aggregator can't decrypt (encrypted for no key of its own) is listed and left as it is.
3. **The dry run** returns, per repository branch: the rule changes with keys by name, the files to re-encrypt (and which get a new data key), the files left out and why, the unregistered keys, and why a repository is skipped (no write account; the stack requires signed commits and the head isn't endorsed, `CommitEndorsementService.CheckHeadAsync`; a rollback hold, ADR-0018, does **not** skip it: the commit doesn't deploy anyway, point 7). It returns paths and key names, never content.
4. **The run** takes the heads the dry run saw (`expectedHeads`) and plans each branch again at its head: a branch whose head moved is marked as such in the result. It runs within the request, one repository branch at a time, and returns a result per branch; there is no background job to follow. Like an image update: one commit per repository branch, signed with the aggregator's key, the record saved before the push, the push retried on a rejection.

**Who:** an administrator for any repository. An environment's administrator for repositories from which only stacks of environments they administer deploy: a re-encryption also touches the files of every other environment in the repository. The dry run is open to the same people. Audit: `ReencryptionRun` (the scope, the person), and `ReencryptionCommitted` or `ReencryptionFailed` per repository branch.

### 6. Removing a key is not revoking it

- The aggregator never had the private part, so it can't make a removed key stop working. Every commit in git before the re-encryption stays readable with it forever.
- The re-encryption gives files that lose a recipient a new data key, so the next versions of the files are closed to it. With `updatekeys` (same data key) the removed key's holder could read future versions with the data key they could already unwrap; that's why point 5.2 differs.
- **The secret values must be changed** to take access away. The dry run, the panel and the CLI say so when a key is removed, and list the files the removed key could read.
- The removed key's row stays, so the deploy check, `access list` and the panel name it ("removed recovery key *offline-2025*") instead of showing an unknown key, and `sync` and the re-encryption know to drop it.

### 7. A commit whose plain text didn't change skips the deploy

A commit with the trailer **`Forest-Reencrypt: true`** tells the aggregator that it only re-encrypts. A deployment triggered by the **push webhook** checks whether that's true for the stack:

- every commit from the stack's deployed commit to the head carries the trailer, and the deployed commit is an ancestor of the head;
- in the stack's bundle (its directory, plus `.gitattributes` above it), only sops files and `.sops.yaml` differ between the deployed commit and the head;
- each changed sops file decrypts, with the stack's keys, to exactly the plain text it had at the deployed commit;
- a changed `.sops.yaml` differs only in recipients.

If all hold, the deployment runs up to decrypting and then ends **unchanged**: nothing reaches the agent, the stack's deployed commit moves to the head, and the log says why. A rehydration after a reboot then decrypts the new files to the same plain text. If any fails, it deploys as usual and the log says which check failed. A commit without the trailer deploys as today.

- The trailer only asks for the check; nobody can skip a real change with it. It's opt-in because the check decrypts the deployed commit's files as well, which a normal push shouldn't pay for.
- Deployments a person starts, the deploy hook and image updates ignore the trailer: someone asked for a deployment.
- `forest secrets sync` suggests the trailer (point 4); the aggregator's own commits always carry it.

### 8. `ReencryptionRecord`: the third kind of aggregator commit

The record (ADR-0020 point 4): `Commit`, `Parent`, `RepositoryId`, `Branch`, the files with their old and new blobs and whether the data key changed, `.sops.yaml`'s old and new blobs, `RequestedBy`, the reason, the time. Trailer `Forest-Reencryption: <record id>` next to `Forest-Reencrypt: true`. Unlike the other two kinds it belongs to a repository, not a stack: one commit serves every stack on the branch, so the chain looks it up by the stack's repository.

`VerifyCommitStep` endorses a commit with such a record when:

1. its only parent is `Parent`;
2. the tree differs from the parent's only at the recorded paths, with exactly the recorded blobs and unchanged modes;
3. `.sops.yaml` differs only in recipients, and each re-encrypted file in the stack's bundle decrypts to the same plain text as in the parent;
4. the parent is endorsed (a signature, an approval by SHA, or another record).

The record adds **no person** to the endorsement: the content is the parent's, so its endorser is the chain's root, and the compose policy exemption (ADR-0012, ADR-0020 point 5) is decided as if the commit weren't there. `RequestedBy` is shown, as who asked, not as an endorser. The endorsement status is `Reencryption`.

### 9. The panel

- *Settings → Recovery keys* for administrators, and each environment's *Keys* tab for its administrators: list, register (with a fresh confirmation), remove (with the warning of point 6).
- After a change: *Re-encrypt repositories*, showing the dry run and then each repository's result.
- The secrets card (ADR-0020) names recovery keys and marks unregistered ones.
- The deployment view shows an unchanged deployment as such, and the unregistered-key warnings.

## Implementation notes

- Domain: `RecoveryKey`, `ReencryptionRecord` (`Domain/Secrets`); `Deployment.Unchanged`, `CommitEndorsement.Reencryption`, `EndorsementProblem.ReencryptionMismatch`; `Stack.RecordUnchangedDeployment`. `IAggregatorCommitRecord` no longer names a stack, since a re-encryption belongs to a repository branch.
- Application: `SecretKeyDirectory` classifies recipients for the deploy check, the secrets card and the re-encryption; `SopsDecryptStep` checks them; `SkipUnchangedStep` follows it; `RecoveryKeyService`, `ReencryptionService`.
- Infrastructure: `ISopsReencryptor` (`SopsCli`), `ISopsConfigReader.ReadRules / RuleIndexFor / WithRecipients / SameExceptRecipients`, `IGitWriter` commits several files (`GitFileCommit.OtherFiles`), `ICommitInspector.ReadFilesAsync / ChangedPathsAsync / MessagesSinceAsync`.
- API: `/api/recovery-keys` (`POST …/{id}/remove` with the confirmation in the body), `POST /api/reencryptions`.
- CLI: `forest recovery-key list|add|remove`, `forest repo reencrypt`; `--recovery` stays as a hidden option that fails with the way forward.
- Panel: the *Keys* page lists the environment's recovery keys, registers and removes them, and runs the re-encryption (dry run, then commit).

## Consequences

- **The register says who besides the aggregator can read a repository's secrets**, and a deployment says when a file disagrees. Under *Enforce* a key nobody registered stops the deployment.
- **One run re-encrypts every repository** after a key changes, without anybody's clone, and with *restart on file change* nothing restarts.
- **The aggregator writes to git for a third reason**, with the same write account and caveats as ADR-0015 and ADR-0020. Repositories without a write account still need `forest secrets sync` in a clone.
- **Removed keys keep reading the history.** Re-encryption limits a removed key to what was already in git; only new secret values close it.
- **Recovery is real only if the keys are kept and tested.** Nothing here checks that a registered key's holder still has its private part. A yearly `sops decrypt` with each key is up to the people holding them.
- **Breaking for the CLI:** `--recovery` is gone (point 4). Repositories set up with it keep their keys; until an administrator registers them, deployments warn about them, and under *Enforce* refuse.
- **EF Core:** two new tables (`RecoveryKeys`, `ReencryptionRecords`); `Deployment` gets the *unchanged* outcome. **`.proto` doesn't change.** The agent doesn't change: a skipped deployment never reaches it.
- **Not covered:** plugin and SSH recipients; repositories no stack deploys from (the CLI covers them); a pull-request mode; scheduled re-encryption; checking `.sops.yaml` itself at deploy time (only the files are checked, since only they hold secrets).
