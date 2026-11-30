# ADR-0020. Secrets in the panel: reveal, download and edit a stack's sops files; the aggregator commits the edit with a record that endorses it

- Status: accepted
- Date: 2026-11-29

## Context

Since ADR-0010 the only way to read or change a secret kept in a deployment repository is the `forest` git filter, or `sops` with a key of your own (`forest secrets init --recovery`). A person who can't install the CLI has no way at all, even when they are an Editor of the stack: the aggregator holds the keys and checks the permissions, but only the filter asks it. A real case: a teammate had to recover a secret from a deployment repository on a machine where the CLI couldn't be installed. The only workaround is calling `POST /api/sops/decrypt` with curl and an API token with the `secrets` flag.

Two needs:

1. **Read** a secret file of a stack, at the branch head or at an older commit (recovering a value someone overwrote or deleted).
2. **Change** it and get the change deployed, without a clone.

Reading is cheap: the endpoint, the permissions and the keys exist. Changing is not, for two reasons:

- **Endorsement (ADR-0011).** On a stack with *Deploy only signed commits*, every deployed commit is endorsed by a person's signature, an approval by SHA, or an image update record on top of an endorsed parent (ADR-0015). A commit the aggregator writes for a person in the panel has no person's signature.
- **Writing to git.** Only image updates write today, through the connection's write account (`PushCredential`, ADR-0015 point 5).

Options considered:

1. **Only reveal and download in the panel**; changes still need the CLI. Closes the reading half only.
2. **Decrypt in the browser** with the private key sent to it. Breaks invariant 1. Rejected.
3. **The panel encrypts through `/api/sops/encrypt` and the person commits the ciphertext themselves** (the git server's web editor). Two tools, a base64 blob pasted by hand, and on a signed-only stack the commit still needs an approval by SHA. Rejected as the main way; the API stays usable for it.
4. **The aggregator commits the edit and signs it with its own key, and that key endorses it.** ADR-0015 point 6 already rejected trusting the aggregator's key: after a leak it would endorse anything.
5. **The aggregator commits the edit with a record, as for image updates, and the person who edited it endorses the changed file** (chosen). The record binds the commit to exactly one changed blob, the editing person and an endorsed parent. The person is authenticated by a session with a fresh identity confirmation (ADR-0013), which is at least as strong as an approval by SHA in the panel.
6. **A pull request with the edit** that a person merges with a signature. Cleanest for trusted environments, but needs the git servers' APIs; deferred together with ADR-0015's PR mode.

## Decision

### 1. What the panel shows

A *Secrets* card on the stack's page lists the **sops files of the stack's directory** (`SopsFile.IsEncrypted`, the same detection as `SopsDecryptStep`) at the branch head:

- the path, the format, the last commit that changed the file;
- the recipients, named: an environment key (`R2`), a stack key (`R2/app`), or *unknown key* (a registered recovery key gets its name in a later ADR);
- whether the aggregator can decrypt it for this stack: a recipient must be one of the keys a deployment of this stack uses (the environment's and this stack's own, ADR-0012 point 3.2).

A commit picker switches to any commit in the file's history (the commits on the branch's first-parent line whose blob of the path differs from their parent's, the newest 50, looking through at most 5000 commits), so a value from an older commit can be recovered.

**Who sees the list:** anyone who sees the stack. Paths and key names are no secret: they're in git.

### 2. Reveal and download

`POST /api/stacks/{id}/secrets/reveal` with `{path, commit, ignoreMac?}` returns the plain text and the paths of the values encrypted in git (point 3a).

- **Permission:** the stack's deploy permission (the same people as the git filter for a file of that stack, ADR-0012 point 3.3) and `AccessScope.CanDecryptSecrets`. A session has it; a token only with the `secrets` flag.
- **Fresh identity confirmation** (ADR-0013, the 5-minute `IdentityConfirmations` token) for a session; a token with the `secrets` flag doesn't need it, as for the filter. A stolen panel cookie alone must not read every secret of the stack. A Discord-only account adds a passkey first, as for sensitive settings.
- **Keys:** only those a deployment of this stack would use. A file whose only aggregator key is another stack's is a 422 with the same message as at deployment.
- **Commit:** must be reachable from the stack's branch in the aggregator's clone; the path must be inside the stack's directory (the `StackFile.Path` rules).
- **Audit:** `SecretRevealed` (who, stack, path, commit). The application log has the same, never the content (invariant 6).
- **Transport:** `Cache-Control: no-store`; the plain text is never in a URL. The panel keeps it only in component state (no TanStack Query cache, no persistence), hides it again after 5 minutes without input or when the tab is left, and offers *Copy* and *Download*. Download is a `Blob` made in the browser from the same response, not a second request.
- **Binary files** (the `{"data", "sops"}` format, which sops uses for every extension it doesn't know, such as `.conf`) are one encrypted value: the panel masks the whole file. *(Amended: first download only, but configs like copyparty's `accounts.conf` are text in this format.)*
- Rate limit: the existing per-user `sops` bucket. Size: up to 1 MiB, as for the filter.

### 3. Edit

`PUT /api/stacks/{id}/secrets` with `{path, baseCommit, content, message?, allowPlainValues?, ignoreMac?}` (the flags: point 3a). Only a session with a fresh identity confirmation and the stack's deploy permission; API tokens can't edit (the CLI has the filter). Text formats (YAML, JSON, dotenv, INI), and a binary-format file whose plain text is valid UTF-8 without NUL bytes (the panel decides; anything else is download only); only files that already exist and are already encrypted. Creating, deleting and renaming secret files stay with the CLI for now.

1. **Base.** The aggregator fetches the branch. If the file's blob at the head differs from the one at `baseCommit`, the edit is a 409 with "the file changed since you opened it" and the new commit; the panel offers to reload. A different head with the same blob is fine: the edit goes on top of the head.
2. **The head must be endorsed** on a stack with *Deploy only signed commits*, checked as an automatic trigger (ADR-0011: endorsed and descending from `DeployedCommit`). Otherwise the aggregator would put a person's endorsement on top of content nobody endorsed. The same check as image updates (ADR-0015 point 5.1).
3. **Encrypt** with the head's `.sops.yaml`, the same code as `/api/sops/encrypt` (`YamlSopsConfigReader`, age only, `SopsCli.EncryptAsync`; plain text through stdin, nothing on disk). Then:
   - the new file's recipients must include a key a deployment of this stack uses; otherwise a 422 ("this file would not deploy"), nothing committed;
   - if they differ from the old file's recipients, the panel has already shown that before the commit (point 4), since `.sops.yaml` changed after the file was last encrypted;
   - a sops error (invalid YAML, JSON) goes back to the editor in the response, since it may quote their own plain text; the log gets only the exit code, as today.
4. **Preview.** Before committing, the panel shows a diff of the plain text (old against new) and any recipient change, and asks for the confirmation. For dotenv, values in the diff are masked by default with a per-line reveal.
5. **Commit.** Parent: the head. Tree: the parent's with one blob replaced at `path`, keeping the file mode. Author: the editing user, by name, with `<user id>@<domain of the aggregator's author email>` (users have no email of their own); committer: `container-forest`. Message: the person's message or `secrets: edit <path>`, plus a trailer `Forest-Secret-Edit: <record id>`. Signed with the aggregator's key (ADR-0015 point 6: for the history's sake, not for trust).
6. **Record** (point 5) saved **before** the push, as for image updates: the webhook of our own push may arrive first.
7. **Push** as a fast-forward with the connection's `PushCredential`; without one, the edit is refused before step 3 with a hint for the administrator. On a rejection: fetch, and if the file's blob is unchanged, repeat from step 2 on the new head (up to `MaxPushAttempts`); if it changed, a 409 as in step 1.
8. **Deploy** like an image update (ADR-0015 points 5.4–5.5): exactly the SHA the aggregator created, through `PushDeploymentGate`, trigger `SecretEdit`; the deployment notifications cover it.
9. **Audit:** `SecretEdited` (who, stack, path, the new commit, the recipients before and after). Never the content.

A stack held after a rollback (ADR-0018) refuses edits, as it refuses image updates: the edit would deploy the branch head. Edits of one stack run one at a time, under the same lock as its image updates. A dry run (`dryRun: true`) does everything up to the commit and returns what the preview of point 4 shows.

### 3a. Partially encrypted files

A sops file may encrypt only some values (`encrypted_regex`, `unencrypted_regex`, `encrypted_suffix`, `unencrypted_suffix`, the comment regexes; `/api/sops/encrypt` already accepts them). The rest of the file is plain text in git. Everything above works on such files; these points are specific to them:

- **The list** marks the file *partially encrypted* and shows the selectors from the file's own `sops` metadata, and *plain values not covered by the MAC* when it has `mac_only_encrypted`.
- **Reveal** returns the whole document and, next to it, the paths of the values that are encrypted in git (the aggregator reads them from the ciphertext: values in `ENC[…]`). The panel masks only those, by default; values that are plain in git are shown as they are, marked *plain in git*. The same in the diff of point 3.4, for YAML and JSON as for dotenv.
- **Edit** encrypts with the head's `.sops.yaml` rule, selectors included, as the filter does. Before committing, the aggregator compares the encrypted value paths of the old file and the new one and returns, for the preview:
  - values that were encrypted and would now be **plain in git** (the rule's selectors changed, or a key was renamed out of them);
  - new values that **don't match the selectors** and would be plain in git: the usual mistake is adding `db_pass` under `encrypted_regex: ^password$`.

  Either list non-empty means the `PUT` needs `allowPlainValues: true`; the panel asks for it with the lists shown. Without it, a 409 with the lists and nothing committed.
- **A broken MAC.** By default the MAC covers the plain values too, so editing one in the git server's web editor breaks the file: deployment fails, and so do the filter and a plain reveal. The reveal answers 422 *the file was changed outside sops* with the last commit that touched it. A reveal with `ignoreMac: true` (`sops decrypt --ignore-mac`) then shows the content marked *integrity not verified*, audited as `SecretRevealedUnverified`; it's for recovery and for fixing the file, never used by a deployment. An edit from such a base needs `ignoreMac: true` too: the person has seen the content in the diff, and saving encrypts it again with a valid MAC.
- **The record** (point 5) binds the whole blob, so plain values changed by an edit are endorsed by the editor like the encrypted ones.

### 4. Aggregator commits: one mechanism, several kinds of record

Image updates and secret edits are the same thing: **a commit the aggregator writes on top of an endorsed parent, with a record that says exactly what changed and on whose behalf, and that `VerifyCommitStep` checks against the commit itself.** The ADR generalises ADR-0015 point 6 instead of adding a second walker:

- **A record kind** is an implementation of one interface: given the record, the commit and its parent, check that the diff is exactly what the record allows, and name the people it adds to the endorsement. `ImageUpdateRecord` (ADR-0015) is the first kind, `SecretEditRecord` the second; re-encrypting repositories for recovery keys (the next ADR) will be the third.
- **The chain** in `CommitEndorsementService` walks records of any kind, up to the existing `MaxUpdateChain`: an image update on top of a secret edit on top of a signed commit is endorsed.
- **Tables stay separate** (no migration of `ImageUpdateRecord`); the trailer names the kind (`Forest-Image-Update`, `Forest-Secret-Edit`).

### 5. `SecretEditRecord` and its endorsement

The record: `Commit`, `Parent`, `StackId`, `Path`, `BlobSha` (the new ciphertext's blob), `EditedBy` (user id), `Recipients` (before, after), the time. Unique by (stack, commit), cascading with the stack.

`VerifyCommitStep` endorses a commit with such a record when:

1. the commit's only parent is `Parent`;
2. the tree differs from the parent's **only** at `Path`, the mode is unchanged, and the new blob is exactly `BlobSha` (the aggregator recomputes the diff; it doesn't trust the record). Since the record binds the blob, it binds the content: the aggregator can't check the plain text without decrypting, and doesn't need to;
3. the parent is endorsed (a signature, an approval by SHA, or another record);
4. **`EditedBy` may still deploy the stack** at deployment time, as a signer's permissions are checked for signed commits. A person who lost the role between the edit and a later deployment no longer endorses it.

The endorsement status is `SecretEdit`. The deployment shows the chain's root endorser (as `SignedBy` for image updates) **and** the editors on top of it.

**Compose policy exemption (ADR-0012).** An encrypted `.env` feeds compose's variable substitution, so a secret edit can change images, mounts or ports. The exemption for endorsed content therefore holds only if the root endorser **and every editor in the chain** are administrators or this environment's administrators (plus ADR-0015 point 7 for image updates in the chain). An Editor's secret edit on top of an administrator's signed commit loses the exemption.

### 6. API and clients

| Endpoint | Who |
|---|---|
| `GET /api/stacks/{id}/secrets?commit=` | anyone who sees the stack |
| `GET /api/stacks/{id}/secrets/history?path=` | anyone who sees the stack |
| `POST /api/stacks/{id}/secrets/reveal` | deploy permission + `CanDecryptSecrets`; a session needs a fresh confirmation |
| `PUT /api/stacks/{id}/secrets` | deploy permission, a session with a fresh confirmation |

Request contracts override `ToString` without the content, as `SopsContracts` do. A system stack is a 409. The CLI gets no new commands: the filter does the same in a clone. The bot gets nothing.

## Consequences

- **A person without the CLI can read, recover and change a stack's secrets**, with the same permissions as the filter, from any browser.
- **Plain text appears in a browser.** It isn't stored there, but screen sharing, a shoulder or a browser extension can see it. The fresh confirmation, the auto-hide and the audit log limit this; they don't remove it.
- **Endorsement gains a second kind of record.** ADR-0011's "who endorsed this content" can now be "the signer of the root, plus the people who edited secret files on top of it in the panel". The deployment view and the audit log show all of them.
- **The aggregator writes to git for more than images.** The same write account and the same caveats as ADR-0015 (limit it to deployment repositories; branch protection must allow it). Stacks whose connection has no write account get reveal and download only.
- **The record kind interface** is what the next ADR (central recovery keys and re-encrypting repositories) builds on: a re-encrypt commit is a record whose check is "only sops files changed, and each decrypts to the same plain text as before".
- **`.proto` doesn't change.** The agent doesn't change. EF Core: one new table (`SecretEditRecords`), no changes to existing ones.
- **Not covered:** creating, deleting or renaming secret files; edits of real binary files (upload a replacement); files outside the stack's directory; repositories no stack deploys from; the PR mode.
