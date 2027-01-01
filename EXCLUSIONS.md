# Exclusions and omitted work items

These are ZIP exclusions only; no original file was deleted or changed.

## Excluded present files

- `dropbox/tracked-changes.patch` — Preservation patch; contains credential-bearing historical content and is not the requested commit/stash bundle. (3432640 bytes)
- `handover/SCOPE-A-ORIGINAL-DIRTY-SNAPSHOT-2026-12-18/dirty-files.tar.gz` — Preservation backup archive; may contain databases, customer data, credentials, or backup payloads. (22603514 bytes)
- `handover/SCOPE-A-ORIGINAL-DIRTY-SNAPSHOT-2026-12-18/tracked.patch` — Preservation/backup patch; contains credential-bearing historical content and is not the requested commit/stash bundle. (4807008 bytes)

## Deleted status entries

These files are absent in the working tree and are listed in `DELETED-FILES.txt`:

- `designs/docs-layout-review/01-home-wide.png`
- `designs/docs-layout-review/02-home-small.png`
- `designs/docs-layout-review/03-fields-wide.png`
- `designs/docs-layout-review/04-fields-small.png`
- `designs/docs-layout-review/05-article-wide.png`
- `designs/docs-layout-review/06-article-small-overlay.png`
- `designs/docs-layout-review/reference.jpg`

## Other notes

- The generated ZIP itself is not included recursively.
- No ignored build/database/backup files were found in the 599-entry status snapshot beyond the explicit exclusions above.
- Safe status/metadata artifacts under `dropbox/` and `handover/` are reference material only, not commit material.
- Existing patches/archives were not treated as the requested commit/stash bundle.
- No candidate group or wholesale migration copy was approved or performed.
