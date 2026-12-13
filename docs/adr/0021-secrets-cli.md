# ADR-0021. The `forest secrets` commands: `init` works out the rules from the stacks, `protect` and `access` each answer one question, `sync` keeps the repository consistent

- Status: accepted
- Date: 2026-11-30

## Context

ADR-0010 point 10 and ADR-0012 point 3.4 gave `forest secrets` nine commands and a sub-group:

| Command | Writes | Answers |
|---|---|---|
| `init --env --rule <prefix>=<env>[/<stack>] --recovery --pattern` | `.sops.yaml`, `.gitattributes`, the filter | everything at once, from flags |
| `adopt` | `.gitattributes`, the filter | "these sops files exist already" |
| `add <file>` | `.gitattributes` | which files are secret |
| `remove <file>` | `.gitattributes` | which files are no longer under the filter |
| `rule list \| add <prefix>=<env>[/<stack>] \| remove <prefix>` | `.sops.yaml` | who can read a directory |
| `updatekeys` | the index | re-encrypt after a rule changed |
| `fix-eol` | `.gitattributes`, the index | CRLF repair |
| `status`, `check` | nothing | |

What goes wrong in practice:

- **`secrets add` and `secrets rule add` sound alike but answer different questions.** Making a new stack's `.env` secret takes both, in the right order, plus `updatekeys`. People mix them up. ADR-0012 already lists this as a follow-up.
- **`init` needs to be told what the aggregator already knows.** Which stacks deploy from this repository, from which directories, in which environments, and whether each stack has its own key: all of this is in the aggregator. Yet `init` asks for `--rule r2/=R2/app --rule l1/=L1/app`, and without flags it encrypts every file for one environment, which is the setup ADR-0010's consequences warn about.
- **A rule change is a three-step chore**: `rule add`, then `updatekeys`, then commit. Forgetting `updatekeys` leaves files in git encrypted for the old keys. The aggregator then refuses to deploy them, or another stack's Editor can still read them.
- **Maintenance commands are separate**: `updatekeys` (a rule or an environment key changed) and `fix-eol` (Windows clones) fix the same kind of problem: what is in git no longer matches what `.sops.yaml` and `.gitattributes` say.
- **`adopt` versus `init`**: a person cloning a repository that is already set up has to know that the right command is `forest git setup`, not either of these.
- **Recovery keys are a guess**: `rule add` keeps "the keys every rule has that belong to no environment". Step 3 of the roadmap (central recovery keys, a separate ADR) replaces the guess. This ADR leaves room for it and keeps `--recovery` until then.

The format, the filter, the API and the permissions of ADR-0010 and ADR-0012 don't change. This ADR is about the command surface only.

## Decision

### 1. Four questions, four commands

| Question | Command | Writes |
|---|---|---|
| Set this repository (or this clone) up | `forest secrets init` | `.sops.yaml`, `.gitattributes`, the filter |
| Which files are secret | `forest secrets protect <path>…`, `unprotect <path>…` | `.gitattributes`, and `.sops.yaml` when no rule covers the file |
| Who can read a directory's secrets | `forest secrets access [list]`, `access set <dir> --for …`, `access remove <dir>` | `.sops.yaml` |
| Is everything consistent | `forest secrets sync` | `.gitattributes`, the index, `.sops.yaml` keys |

`status` and `check` stay. `forest git setup` and `forest git teardown` stay: `init` calls `setup` itself.

Every command that changes which keys a file is encrypted for re-encrypts that file in the same run and stages it. The decrypted files in the clone go through the clean filter, as `add` and `updatekeys` do today. What's left is one commit. A file that this clone can't decrypt stays as it is; the command names it and says who can re-encrypt it.

Partly encrypted files (ADR-0020 point 3a) are covered by point 6a.

### 2. Which stacks deploy from this repository

`init`, `protect` and `access` use the same lookup:

1. The clone's remotes (`git remote -v`, fetch URLs) are matched against `repositoryUrl` of the stacks in every environment the user can see. URLs are compared by host (case-insensitive) and path, without the scheme, user, port and a trailing `.git`. This makes `git@gitea.example:org/app.git`, `ssh://git@gitea.example:2226/org/app` and `https://gitea.example/org/app` the same repository.
2. A stack's directory is the directory of its `composePath`. The root directory means "every file".
3. The key for a directory is the stack's own newest key (ADR-0012) when it has one, otherwise the environment's newest key. Several stacks in one directory (the same directory deployed to two environments) give the rule all of their keys. A note says that an Editor of either can read the files.

**Server change:** the stack response gains `repositoryUrl` (the repository's URL, which holds no credentials: they live on the git connection). Today only `repositoryName` is there. `/api/repositories` isn't usable here because an Editor of a single stack can't list repositories. No new endpoint and no new permission are needed: the CLI sees only stacks the user sees, and says so ("stacks you can't see aren't included").

### 3. `forest secrets init`

- **No `.sops.yaml`:**
  1. With the lookup of point 2, it writes one rule per stack directory, most specific first: `r2/` → `R2/app`, `l1/` → `L1/app`.
  2. Then come the `.gitattributes` defaults (`.env`, `**/secrets/**`, or `--pattern`), and the filter is turned on.
  3. It prints the rules it wrote, with the environment or stack each key belongs to, before the usual summary.
  - With no matching stack (a new repository, a stack not created yet) it falls back to today's behaviour: `--for <env>[/<stack>]` (the renamed `--env`), else the context's environment. The note suggests `forest secrets access set` once the stacks exist.
  - `--for` and `--rule <dir>=<env>[/<stack>]` override the lookup, as today.
- **`.sops.yaml` exists** (the usual case: a teammate's fresh clone):
  1. It doesn't touch `.sops.yaml`.
  2. It puts any sops file that isn't yet under the filter into `.gitattributes`, which is what `adopt` does today.
  3. It turns the filter on and reports the result.
  - It compares the rules with the lookup and adds a note for each difference, for example "r2/ is for R2, but the stack R2/app has its own key: forest secrets access set r2/ --for R2/app". It doesn't change the rules on its own.
  - `--force` rewrites `.sops.yaml` from the lookup, as `--force` does today. Without it, `--for`, `--rule`, `--recovery` and the selector flags are refused here and point to `access set`: they would otherwise be silently ignored.
  - Only writing `.sops.yaml` needs a sign-in; a clone that just turns the filter on works without one, as `adopt` and `git setup` did.
- `--recovery age1…` stays until step 3. Without it, the warning about depending on the aggregator's data volume stays too.

### 4. `forest secrets protect <path|pattern>…` and `unprotect`

- **`protect`** writes the `.gitattributes` line (`filter=forest diff=forest eol=lf`), as `add` does. It also checks the rule that will encrypt each file:
  - **No rule matches:** it adds one for the directory of the stack that deploys the file (the innermost stack directory containing it), keyed as in point 2, so the stack's other secret files share the rule. With `--for`, the rule is for the file's own directory. If no stack deploys from it, it refuses and asks for `--for`.
  - The aggregator is needed only to add a rule; protecting a file an existing rule covers works offline, as `add` did.
  - **A rule matches:** it uses that rule. If `--for` names a different owner, it refuses and points to `access set`, because changing that rule changes every file under it. It doesn't quietly add a narrower second rule. *(Amended 2026-12-13, see the amendment below: a rule wider than the file's directory gets a narrower one for that directory.)*
  - The selector flags of point 6a go into a rule `protect` creates. For a file an existing rule covers, they must equal that rule's selectors, otherwise `protect` refuses and points to `access set`. *(Amended 2026-12-13, see below.)*
  - A quoted pattern (`'r2/**/*.env'`) is written as a pattern line, as `init --pattern` does. The rule check uses the pattern's directory part, up to the first wildcard.
  - Tracked files are staged through the clean filter. A file already in git as plain text gets today's note: "change that secret once the encrypted file is committed".
- **`unprotect`** is today's `remove`, with the same semantics: by default the file stays a sops file in git and becomes ciphertext in the clone; `--plain --yes` stages the plain text. It doesn't touch `.sops.yaml`, because the rule may serve other files. When no protected file is left under a rule's directory, a note says so.

### 5. `forest secrets access`

- **`access`** or **`access list`** is today's `rule list`. For each rule, in the order sops tries them, it shows:
  - the directory (or `/regex/`);
  - who can read it, by name: an environment, a stack, or later a registered key (step 3);
  - the number of other keys;
  - the number of protected files under the rule.
  - `-o json` works as today.
- **`access set <dir> --for <env>[/<stack>][,…]`** (`<dir>` from the repository root, always taken as a directory: `r2` means `r2/`; `.` is the rule without `path_regex`) changes the keys of the rule for that directory, or adds one as `rule add` does today: placed before the first rule it overlaps, keeping the recovery keys.
  - On an existing rule it rewrites only the `age` line. Everything else in the rule stays as written: `encrypted_regex` and the other selectors, `mac_only_encrypted`, comments.
  - The selector flags of point 6a change the rule's selectors; `--encrypt-all` removes them, so the whole file is encrypted again.
  - It then re-encrypts and stages the decrypted files the rule covers (point 1).
  - `--recovery` is accepted until step 3.
- **`access remove <dir>`** is today's `rule remove`. It also re-encrypts the files that fall to the next matching rule. If no rule is left for them, it refuses, because they couldn't be encrypted any more.
- A rule that isn't a plain prefix (a hand-written regex) is shown but not changed. Unsupported `.sops.yaml` shapes are still refused, as `SopsConfigFile` does today.

### 6. `forest secrets sync`

`sync` brings what's in git and in the clone in line with `.sops.yaml`, `.gitattributes` and the aggregator. It absorbs `updatekeys` and `fix-eol`:

1. **Line endings**: what `fix-eol` does today (`eol=lf` on the forest lines, CRLF ciphertext staged without CR, files reread).
2. **Rotated keys**: when a rule's key belongs to an environment or stack that has a newer key, the newer one replaces it in the rule. Older keys still decrypt (an `AgeKey` stays until deleted), but new files should use the newest. Keys that belong to no environment or stack aren't touched.
3. **Stale files**: each decrypted file that is out of date (point 6a: its recipients or its selectors differ from its rule's) is re-encrypted and staged. `--all` re-encrypts every decrypted file, which is today's `updatekeys`, for example to get a new data key after someone lost access. Files this clone can't decrypt are listed.
4. **Report only**: rules that disagree with the lookup of point 2, for example when a stack got its own key after the rule was written. These are access decisions, so `sync` prints the `access set` command instead of running it.

`sync --check` changes nothing and exits non-zero if anything would change, for CI next to `secrets check`.

### 6a. Partly encrypted files

A rule may encrypt only some values (`encrypted_regex`, `unencrypted_regex`, `encrypted_suffix`, `unencrypted_suffix`, `encrypted_comment_regex`, `unencrypted_comment_regex`, `mac_only_encrypted`). The filter already honours them: the aggregator's encryption takes these parameters from the matching rule (ADR-0010 point 7). The commands keep that working:

1. **Rules are edited, not replaced.** `SopsConfigFile` keeps every line of a rule it doesn't change, so `access set`, `sync` (rotated keys) and the alias `rule add` change only `age`.
2. **Selector flags** on `init`, `protect` and `access set`, one per sops parameter, written into a rule they create or change:

   | Flag | Rule key | Encrypts |
   |---|---|---|
   | `--encrypted-regex <re>` | `encrypted_regex` | only keys matching `re` |
   | `--unencrypted-regex <re>` | `unencrypted_regex` | all keys except those matching `re` |
   | `--encrypted-suffix <s>` | `encrypted_suffix` | only keys ending in `s` |
   | `--unencrypted-suffix <s>` | `unencrypted_suffix` | all keys except those ending in `s` |
   | `--encrypted-comment-regex <re>` | `encrypted_comment_regex` | only values after a comment matching `re` |
   | `--unencrypted-comment-regex <re>` | `unencrypted_comment_regex` | all values except those after a comment matching `re` |
   | `--mac-only-encrypted` | `mac_only_encrypted: true` | (the MAC covers only encrypted values) |
   | `--encrypt-all` | removes all of the above | everything |

   sops accepts only one of the six selectors per rule, so the CLI refuses two of them at once, and a selector flag on a rule that has a different one replaces it. `--mac-only-encrypted` combines with any selector. The regexes are passed to sops as written; the CLI checks only that they compile in .NET, the same check the aggregator makes for `path_regex`.
3. **Out of date means keys or selectors.** A file in git is out of date when its age recipients differ from its rule's, or when the selectors in its own `sops` metadata differ from the rule's. Only the parameters above are compared, by value; a missing one equals its sops default. `sync` re-encrypts such a file, `status` shows *UP TO DATE* `no` with the reason (`keys` or `selectors`), and `sync --check` fails on it.
4. **`status`** marks a partly encrypted file as `partial` next to its recipients, as the panel does.

### 7. `status` and `check`

- **`status`** gains two columns:
  - *READABLE BY*: environments and stacks by name, plus `+N other keys`;
  - *UP TO DATE*: whether the recipients and the selectors in git equal the rule's (point 6a), so `no` means "run `forest secrets sync`".
  - It also notes sops files that aren't under the filter ("run `forest secrets init`").
- **`check`** stays the pre-commit hook and the CI gate for plain text and CRLF, and also catches a secret file taken out of the filter by hand. Editing `.gitattributes` can't be forbidden (it's a text file anyone with push access can change), so `check` makes an accidental removal fail and lets a deliberate one through:
  - it fails when a file that was a sops file at a base commit is plain text in the index while its `filter` attribute is *unspecified* (its line was deleted, so git no longer runs the filter and the decrypted text would be committed as it is);
  - an explicit `-filter` (*unset*) is a decision: `unprotect --plain --yes` now always writes `/<file> -filter -diff`, even when it only removes its own line;
  - the base is `HEAD` (the hook), or `--since <commit>` in CI (the base branch, e.g. `forest secrets check --since origin/main`), since in CI the index equals `HEAD`. The hook can be skipped with `--no-verify`; CI is the real gate.
  - The aggregator doesn't check this at deployment: the secret is already in the history by then, and a refusal would also block a deliberate `unprotect --plain`.
- **`sync`** leaves out files that no rule covers (re-encrypting them would make `git add` fail) and names them with the command to add a rule; `--check` still fails on them. A `.sops.yaml` the CLI can't read stops only the key and rule checks; line endings are still fixed.

### 8. Old names

The old names stay as **hidden aliases** for one minor release:

| Old | New |
|---|---|
| `add` | `protect` |
| `remove` | `unprotect` |
| `adopt` | `init` on an existing `.sops.yaml` |
| `updatekeys` | `sync --all` |
| `fix-eol` | `sync` |
| `rule list`, `rule add <prefix>=<target>`, `rule remove` | `access list`, `access set <prefix> --for <target>`, `access remove` |
| `init --env`, `-e` | `init --for` (`--env` and `-e` stay as its aliases) |

- Each alias does what its new command does and prints one line to stderr: "`forest secrets add` is now `forest secrets protect`".
- They're hidden from `--help`, and the pre-commit hook (`secrets check`) doesn't change.
- The change is a `feat!` in the changelog, which 0.x allows. The aliases are removed in the minor release after the one that introduces this.

### 9. Room for step 3

Step 3 (central recovery keys, its own ADR) plugs in at three places:

- the lookup of point 2 returns the registered keys for each directory;
- `access list` and `status` name those keys;
- `sync` adds them where they're missing.

Until then, `--recovery` and today's "keys every rule has" guess stay, only in `init` and `access set`.

## Consequences

- **The common tasks become one command each.**
  - A new repository: `forest secrets init`.
  - A teammate's clone: `forest secrets init` (or `forest git setup`, as before).
  - A new secret file: `forest secrets protect r2/app.env`.
  - A stack that gets its own key: `forest secrets access set r2/ --for R2/app`.
  - After a key rotation or on Windows: `forest secrets sync`.
  - Each of these ends with "commit".
- **Rule changes no longer leave stale files** in a clone that can decrypt them. Files only someone else can decrypt still need that person's `sync`; `status` and `sync --check` show them.
- **A small API change** (`repositoryUrl` on the stack response) and a regenerated CLI client. Old CLIs ignore the field.
- **Breaking the command line** for scripts that call the old names: one minor release of aliases with a note.
- **Docs:** ADR-0010 point 10 and ADR-0012 point 3.4 get an amendment pointing here, and `docs/design/secrets.md` and the CLI help are updated.
- **Tests:**
  - `tests/Cli` for parsing, the alias notes, URL matching and the rule placement;
  - `CliEndToEndTests` for `init` with discovered stacks, `protect` adding a rule, `access set` re-encrypting, `sync` after a key rotation and after a selector change, and `access set` keeping a rule's selectors, against the in-memory aggregator with real sops where installed.

## Amendment (2026-12-13): a rule for the file's directory

`init` without stacks writes one rule for every file, and in a repository with one environment that's the usual state. Then `protect app/appsettings.json --encrypted-regex …` was refused and pointed to `access set .`, which would change the selectors of every protected file in the repository: the fix offered was wider than the request.

- When the matching rule is wider than the file's directory (the rule for every other file, a prefix of a parent directory, or a regex) and `--for` or the selector flags disagree with it, `protect` adds a rule for the file's own directory, placed before the wider rule. Its keys are those of `--for` (with their recovery keys) or the wider rule's, and its selectors are the wider rule's changed by the flags. The wider rule doesn't change, and a note says what was added.
- It still refuses and points to `access set` when the file is at the repository root, when its directory already has a rule, or when the directory holds protected files the wider rule encrypts now: the new rule would change their keys or selectors, and with an `--encrypted-regex` that means values that were encrypted would no longer be.
- So the new rule isn't quiet: it's printed, and it touches only files that weren't protected yet.
