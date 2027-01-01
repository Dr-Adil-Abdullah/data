# AREA11a current-work preservation bundle

Base HEAD: `2e1146bc08ee36ca56d60ab1b4114cc7e2934b16`
Captured (UTC): 2026-12-25T15:57:29.219843+00:00

## Contents

- `tracked-changes.patch`: full binary-safe patch for 269 tracked modified files relative to the base HEAD.
- `untracked-files/`: 258 untracked files, with repository-relative paths preserved.
- `full-status.txt`: raw `git status --porcelain=v1 -uall` output captured before this bundle was created.
- `BASE-HEAD.txt`: the base commit above.
- `SHA256SUMS`: hashes of the bundle's payload and metadata files (except SHA256SUMS itself).

The 269 modified tracked files are represented by the patch, not duplicated as full source files.
The 258 untracked files are physically included below `untracked-files/`.

## Exclusions

- `AREA11a-external-backup-pre-A-2e1146bc.tar.gz` is not included again.
- This output bundle, `AREA11a-current-work-2e1146bc.tar.gz`, is not included recursively.
- Ignored generated files are not included (0 ignored files at capture time).
- No real shop database, ProgramData data, customer-record dump, credentials, private keys, or secret files are included.
- Migration SQL files are source files only; no migration was executed.

## Apply and compare in a separate clean clone

Do not apply this bundle over the only existing working copy. Prepare a separate clean clone at the exact base HEAD, then from the extracted bundle directory run:

```sh
git apply --check --ignore-whitespace tracked-changes.patch
git apply --ignore-whitespace tracked-changes.patch
```

Copy each file below `untracked-files/` into the clean clone's repository root, preserving its relative path. `--ignore-whitespace` is provided because archived Windows CRLF files can otherwise cause context mismatches.

Compare the result with:

```sh
git status --porcelain=v1 -uall
git diff --check
sha256sum -c SHA256SUMS
```

`full-status.txt` is the pre-bundle status snapshot; the newly created output bundle is intentionally absent from it. The new A work is in the tracked patch, including `ReviewCommand`, `PurchaseReviewOkButton`, mandatory-expiry checks, and `PurchaseDetailsScrollViewer`.
