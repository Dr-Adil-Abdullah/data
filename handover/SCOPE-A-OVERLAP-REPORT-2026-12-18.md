# Scope A overlap review — read-only checkpoint

Date: 2026-12-18  
Local base: `2e1146bc08ee36ca56d60ab1b4114cc7e2934b16`  
Remote branch tip inspected: `4899ac4cca9a794c81f692f73ebb8b3ff186bf55`

## Outcome

**Do not merge, commit, or push the mixed work in its current state.** The owner-approved A1–A7 work is not yet a clean, independently reviewed change set. B1/B2 remain Next-only and have not been implemented by this pass.

The original dirty workspace and its restorable snapshot were not changed. The comparisons below are read-only review artifacts, not approval to apply patches.

## Baseline and remote mismatch

- The local checkout is based on `2e1146bc08`.
- The remote branch contains that commit as an ancestor, but its tip is `4899ac4c` after **425 commits** of intervening history.
- The 581-entry comparison therefore cannot be treated as a simple comparison of two equivalent Scope A baselines.
- `gh pr list --state open --head arena/b6be4952-area11a` returned no open PR. The session note saying `pr_open` is obsolete for the inspected state. PRs `#6`–`#11` were previously found merged.

## Preserved inventory classification

The saved baseline contains **581 entries**:

| Classification | Count | Meaning |
|---|---:|---|
| Byte-identical to remote tip | 442 | Existing remote work, not new local Scope A work |
| Deleted in current local tree | 7 | Seven design images; preserve the saved deletion |
| Old/unrelated or mixed candidate outside automatic inclusion | 94 | Preserve; do not copy wholesale |
| Scope A candidate or mixed implementation surface | 38 | Requires per-file and per-hunk review and dependency checks |

The detailed 581-row table is `SCOPE-A-FILE-CLASSIFICATION-2026-12-18.tsv` in this folder.

The comparison also checked whether each local file's Git blob exists somewhere in the fetched remote object database. That is only a historical clue. It does **not** establish that the current local bytes were reviewed, approved, or authored for Scope A.

## Hunk-level review result

The saved patch review artifacts contain **145 hunks** across 14 tracked files (the earlier mixed-hunk set also includes files whose local/remote comparison needs separate review):

| Proposed review class | Count |
|---|---:|
| Scope A candidate | 21 |
| Mixed Scope A and older work; split before use | 33 |
| Dependency only | 1 |
| Old or unrelated | 90 |

The detailed table is `SCOPE-A-HUNK-REVIEW-2026-12-18.tsv`. “Scope A candidate” still does not mean approved or compilable: each hunk must be applied to a clean baseline together with its required declarations, XAML resources, model fields, service calls, and tests.

Important examples found in review:

- `Product.cs` mixes Scope A catalog/location projection fields with older `IsPrescription` work.
- `SettingsService.cs` mixes the `stock.view` choice with unrelated appearance, advance, returns, credit, and branding settings.
- `ProductService.cs` and `ProductsViewModel.cs` contain both Scope A changes and older operation-identity, alert-navigation, unit-step, and other work.
- The base `Theme.xaml` lacks shared resources referenced by copied views, including `ProductDataGridRowStyle`, `ProductListBoxItemStyle`, and `BrandEmphasisBrush`.
- `tools/RUN-TESTS.cmd` mixes rebranding/logging changes with a test-count change. The count must not be copied without the actual new test suite.
- Existing open-run synchronization and the temporary migration `074` compatibility bypass must not be restored as approved Scope A behavior.

## Checks run in this read-only pass

These checks passed, but they do **not** establish that the mixed Scope A patch compiles or works:

- `python3 tools/check_repo.py` with the real C# grammar dependencies: **OK, 176 checks**; 667 C# files parsed with no grammar error nodes; 7,518 call and 16,544 member references resolved with zero reported problems.
- `python3 tools/build_rules_matrix.py --check`: **up to date**.
- `git diff --check`: **clean**.
- Fresh synthetic SQLite database: all **74 migrations applied successfully**; 91 tables created. This used no shop database, real database, or `ProgramData`.

There is still **no current `dotnet` runtime** in this environment (`dotnet: command not found`). Therefore there is no new C# build, xUnit result, WPF run, small/large-screen test, or real-shop acceptance result to report.

## Required next decision

Choose one recovery path before implementation resumes:

1. **Rebase/rebuild A1–A7 on the current remote tip** in a separate reviewed clean copy, while preserving the original workspace. This is the cleaner path because the remote tip already contains later history.
2. **Obtain a corrected, owner-approved clean patch/baseline for `2e1146bc08`**, then rebuild only the reviewed Scope A changes without applying the mixed hunks above.

After the path is chosen, regenerate the clean-copy manifest, apply only reviewed A1–A7 changes, run the C# build and synthetic tests on a machine with `dotnet`, and test WPF behavior on small and large screens. Do not infer a passing test count from source discovery or static checks.
