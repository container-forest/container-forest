# ADR-0028. Editing a stack's files in the panel: the aggregator commits changes to several plain files with a record that binds every new blob and the editor

- Status: accepted
- Date: 2026-12-10

## Context

The stack page's *Compose* tab shows the stack directory as git has it at the deployed commit, what the branch head would change, and what each service mounts. Sops files open there through ADR-0020's reveal and edit. Every other file is read-only: changing the compose file or a mounted config still needs a clone, an editor and a push.

ADR-0020 already makes the aggregator write commits for a person: it commits one secret file with a `SecretEditRecord`, and `CommitEndorsementService` endorses the commit through the record when the parent is endorsed and the editor may deploy the stack. A plain file differs in three ways:

1. **There is nothing to encrypt.** The new content is the blob; the record binds it as it binds a secret's ciphertext.
2. **A useful change often spans files.** Adding a service with its config file, or renaming a mounted file, is one change. One commit per file would deploy half-finished states.
3. **Creating and deleting files are part of it.** ADR-0020 left them to the CLI, since sops files need `.sops.yaml` rules to be created correctly. Plain files don't.

## Decision

### 1. What can be edited

Through `PUT /api/stacks/{id}/files`, with `{baseCommit, files: [{path, content | null}], message?, dryRun, confirmation?}`:

- **Files in the stack directory** (the compose file's directory): change, create (`content` for a path that doesn't exist) and delete (`content: null`). Paths follow the `StackFile.Path` rules and stay inside the directory.
- **Text only:** UTF-8 without NUL bytes, at most 512 KiB a file (the Compose tab's viewer limit), at most 50 files a commit.
- **Not:** sops files (ADR-0020's edit encrypts them; the panel opens them there); files the forest git filter applies to, by `.gitattributes`, whether or not git holds them encrypted, since this endpoint would commit their plain text; `.gitattributes` and `.sops.yaml`, which decide what is encrypted; symbolic links, and paths whose parent is a file.

### 2. Who

Those who may deploy the stack, from a panel session (API tokens can't: the CLI has a clone), as for secret edits. A fresh identity confirmation (ADR-0013) is required **when the stack requires signed commits**: there the person's session endorses content that otherwise needs a signature, as with ADR-0020. On other stacks an Editor can push the same change with git anyway, so the confirmation would only be friction.

### 3. The edit

As ADR-0020 point 3, with these differences:

1. **Base.** Every file's blob at the head must equal its blob at `baseCommit` (absent at both for a new file); otherwise a 409 names the files that changed. Other files may have changed: the edit goes on top of the head.
2. **The head must be endorsed** on a stack with *Deploy only signed commits* (`CommitEndorsementService.CheckHeadAsync`), unchanged.
3. **Validation instead of encryption.** The edited stack directory is checked before anything is committed: the compose file must still be a YAML mapping, and the answer carries the Compose tab's change summary between the head and the edited tree: changed files, what compose would do to each service, new volumes. The compose policy isn't checked here: it needs the agent's rendering with decrypted secrets, and the deployment checks it as for any commit.
4. **Commit.** One commit on the head, author the editor, committer `container-forest`, message the person's or `files: edit <path>` (`files: edit N files`), trailer `Forest-File-Edit: <record id>`, signed with the aggregator's key for the history's sake.
5. **Record** saved before the push, **push** fast-forward with retries on a moved branch (repeating from step 1), **deploy** that exact commit (trigger `FileEdit`), as ADR-0020. A held stack refuses edits; edits run under the stack's image update lock.
6. **Audit:** `FilesEdited` (who, stack, paths, the commit). Never the content.

A dry run does steps 1–3 and returns what the review shows.

### 4. `FileEditRecord`, the fourth kind of aggregator commit

The record: `Commit`, `Parent`, `StackId`, `Files` (each a path from the repository root and the new blob, or none for a deleted file), `EditedBy`, the editor's name, the time. Unique by (stack, commit), cascading with the stack.

`CommitEndorsementService` endorses a commit with such a record when:

1. the commit's only parent is `Parent`;
2. the paths the commit changes are exactly the recorded ones; each changed file's new blob is the recorded one, with its mode unchanged; each created file is a regular, non-executable file; each deleted file is gone;
3. the parent is endorsed (a signature, an approval by SHA, or another record, up to `MaxUpdateChain`);
4. `EditedBy` may still deploy the stack at deployment time.

The endorsement status is `FileEdit`, the problem `FileEditMismatch`. As for secret edits, **the compose policy exemption** for endorsed content holds through a file edit only if its editor administers the system or the environment: an Editor's edit of the compose file on top of an administrator's signed commit loses the exemption.

`SecretEditRecord` stays as it is: its table, endpoint and check are unchanged. A secret edit and a file edit are separate commits even when made in one sitting.

### 5. The panel

The *Files* view of the *Compose* tab gets an editor: CodeMirror 6, loaded only when someone edits. Changes to several files, new files and deletions collect in a draft for the tab; *Review* runs the dry run and shows each file's diff and the summary; *Commit and deploy* asks for the identity confirmation when the stack needs it. ADR-0020's secret editor uses the same editor instead of a text area.

## Consequences

- **A person can change a stack's compose file and configs from any browser**, with the permissions git would need, and the change deploys like an image update.
- **The aggregator writes more to git.** The same write account and caveats as ADR-0015 and ADR-0020; stacks whose connection has no push token stay read-only.
- **Endorsement gains a fourth kind of record**, binding several blobs. The deployment view and the audit log name the editor.
- **No `.proto` change.** EF Core: one new table (`FileEditRecords`) and a nullable `FileEditId` on deployments.
- **A new panel dependency:** CodeMirror 6 (MIT), lazy-loaded.
- **Not covered:** binary files and uploads; renaming as such (a delete and a create); files outside the stack directory; editing several stacks' files in one commit; merging with concurrent changes to the same file (the person reloads).
