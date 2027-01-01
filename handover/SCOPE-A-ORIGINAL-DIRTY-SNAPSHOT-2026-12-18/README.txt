AREA11 original dirty-state snapshot
Captured before Scope A clean-copy work: 2026-12-18 UTC
Branch: arena/b6be4952-area11a
Base HEAD: 2e1146bc08ee36ca56d60ab1b4114cc7e2934b16
Entries captured: 581

This directory is a preservation artifact, not part of the Scope A code commit.
pre-change-status.txt: exact porcelain status list captured before this snapshot.
tracked.patch: git diff --binary HEAD for tracked modifications and deletions.
dirty-files.tar.gz: every existing modified/untracked file, including binary files.
index.json: path/status/presence/SHA-256 index.
SHA256SUMS.txt: hashes of the snapshot artifacts.

To inspect/restore in a separate disposable directory only: start from the base HEAD,
apply tracked.patch, then extract dirty-files.tar.gz over it. Do not run this in the
original workspace. No original file was deleted, reset, stashed, checkout-ed, or overwritten.
