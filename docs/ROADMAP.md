# Roadmap and acceptance gates

The table orders the approved scope and records the remaining acceptance gates.

| Phase | Work | Exit gate |
| --- | --- | --- |
| 0 | Complete source/runtime audit and record the approved initial scope, stack and license | Evidence and acceptance criteria for each initial feature. [Completion ledger](source-audit/COMPLETION-LEDGER.md) |
| 1 | Shared API/UI, auth, config, DB, Windows/Docker smoke builds | Same fixture on both, restart persists |
| 2A | Responsive catalog and folder picker, then series grouping, cover previews, content hashes and chapter associations | Group and review folder and title candidates. Relink moved files by verified hash. Distinguish exact copies, physical aliases and different releases of the same chapter. Preserve original files. [Catalog identity and association](CATALOG-ASSOCIATION.md) |
| 2B | Start with CBZ and image ZIP in the shared WebUI, then expand formats in the approved order | Verify right-to-left paging, vertical scrolling and progress handoff across Android, Windows and Linux. [Reader formats and acceptance](REMOTE-READING.md#reader-formats) |
| 2C | Required physical file organization, duplicate resolution and intake moves after verified or manual association | Verify backup and restore before enabling managed changes. Verify no-overwrite, revalidation and recovery across conflicts, mount loss and interrupted operations. Unmatched files remain eligible to read. [Import intake and association](FILE-ORGANIZATION.md#import-intake-and-association) |
| 3 | Required separately managed Suwayomi companion, manual authorized downloads, persistent queue and reviewed import | Exercise a synthetic extension on Windows and Unraid. Verify retries and repeat requests create one verified import with provenance. |
| 4 | Optional device uploads and server subscriptions | Upload retries create one verified import. Subscribed libraries retain separate identity and credential contexts. |
| 5 | Target qualification for the installer, portable builds, Docker and Unraid template | Actual installs, nonroot operation, backup and rollback, and release qualification on the selected targets. |

Tests: corrupt archive, traversal, oversized images, decimals/splits, language editions, related title collisions; no rename overwrite; missing mount/locked file/full disk and restart recovery; copy/hardlink on actual target filesystem; auth bootstrap/token revocation/CSRF/user isolation; offline progress conflict; extension package/API compatibility and failure; backup restore and upgrade/rollback. Record exact build, OS, filesystem, test fixture, steps and actual result; CI alone isn't platform qualification.

## WebUI MVP

1. Configure library and intake roles and browse grouped series and physical files. A folder serving both roles shares one scan and inventory.
2. Show file-backed covers with searchable series browsing. Use `cover.png` or the first readable CBZ or image ZIP page. Preserve files when an image or archive is unavailable.
3. Version SQLite migrations and provide a migration command and verification job. Report live scan stages and counts.
4. Search local files and metadata. Fetch basic manga and doujin metadata, record series, volume and chapter links, and show availability against known total chapters.
5. Read CBZ and image ZIP files right to left and resume on another signed-in browser. Count completed chapters against known totals and retain progress through moves of verified content.
6. Preview and confirm file moves and renames. Preserve content identity, prevent overwrite, and record operation and recovery state.

Build and validate each feature in a stacked pull request based on the preceding checked branch. The owner merges and tests them in order. Downloads and complex metadata scraping follow the MVP. A right-to-left layout is sufficient for the first reader. Managed rename and move workflows retain their storage qualification and recovery gates. [Remote reading](REMOTE-READING.md) · [Managed changes](FILE-ORGANIZATION.md)

## Series detail enhancements

Track the responsive series layout, More info dialog, library coverage and chapter browsing in the dedicated checklist. The checklist links to the interactive design reference and records data dependencies such as the release manifest needed to confirm missing chapters or volumes. [Series detail checklist](SERIES-DETAIL-TODO.md)

- [x] Move in-page editing panels into dialogs so editing metadata, coverage, folders, and file operations keeps the underlying layout and scroll position steady. Return focus to the action that opened the dialog and keep validation and unsaved changes visible while editing.

## Metadata enhancements

- [ ] Add opt-in automatic series matching with high-confidence criteria, provenance and manual review for ambiguous results. Keep confirmed matches and local overrides stable across scans.
- [ ] Support multiple metadata providers with per-server provider priority and per-series overrides. Record the source of imported metadata and let owners choose which provider to use when results conflict.
- [ ] Let owners set preferred title and metadata languages. Reading language, publication language and release attributes are tracked in the expanded release and preference work below.
- [ ] Support multiple alternate titles with language labels, use them in local search, and let owners choose the display title and which alternates appear in series details.
- [ ] Match volume files that only have a volume number using verified edition-specific volume-to-chapter manifests. Review gaps and conflicting editions. An aggregate AniList chapter or volume count cannot supply this mapping.

## Expanded catalog, duplicate and reader work

1. Design stable chapter identity and release records now. Ship and qualify the verified pre-upgrade backup gate before applying the additive chapter and release migrations. [Upgrade recovery](UPGRADE-RECOVERY.md) · [Identity and migration](RELEASE-IDENTITY.md)
2. Persist release provenance and manual overrides. Add bulk correction, a library-wide duplicate queue, persistent alternatives and full coverage previews. [Duplicate review](DUPLICATE-AND-TRASH.md#findings-and-persistent-alternatives)
3. Qualify managed-trash admission and restore before enabling configurable expiration and confirmed manual purge on supported storage. [Trash lifecycle](DUPLICATE-AND-TRASH.md#trash-records-and-lifecycle)
4. Add deterministic release preferences, verified chapter boundaries, cross-release page matching and the in-reader selector. [Selection and continuity](READING-CONTINUITY.md)

The backlog defines dependencies, PR boundaries, tests and existing implementation per task. Gather hosted and real-platform evidence as each slice lands. [Implementation backlog](EXPANDED-BACKLOG.md) · [Qualification requirements](EXPANDED-ACCEPTANCE.md)

### Planned reader types

- [ ] Detect and save a series' media type on first open using available metadata and reliable page-layout evidence. Load its **Webtoon**, **Western comics**, or **Manga** reader profile automatically. Use the **Default** profile when the evidence is inconclusive. Let the owner correct the detected type.
- [ ] Make all four profiles configurable separately. Start the Webtoon profile in Vertical scroll and the Manga and Western comics profiles in Paged mode. A customized profile can choose its own viewer mode, direction, page layout, fit, starting zoom and page-turn zones. **Use defaults** keeps the initial mode selected for the media type and inherits the other settings from the Default profile. A saved series override takes precedence over its profile, and reader changes can still be tried for the current session.
- [ ] Add a **Viewer mode** dropdown with **Paged**, **Vertical scroll**, and **Horizontal scroll** so the reader can override the profile's mode. Paged mode offers single pages and two-page spreads. Vertical scroll stitches consecutive pages into one strip that can be scrolled up or down. Horizontal scroll stitches pages side by side in the selected reading direction. Both scrolling modes load nearby images as needed to keep long chapters responsive.
- [ ] Evaluate a configurable reading width for vertical scroll that caps the strip on wide displays and fits within narrow screens. A narrower setting should let readers see more of a tall strip at once while keeping text readable.

The Tools follow-up starts with playable volume actions and filtered file navigation, followed by the Duplicates and Versions modules, intake eligibility and per-folder target routing, and guarded maintenance actions. The confirmed Library admission and reset rules are documented separately. [Tools and intake](TOOLS-AND-INTAKE.md)

## Decisions

The remaining candidates, including scheduled acquisition, torrent and Usenet integrations, automated media cleanup outside managed trash, household accounts, offline reading and external reader or tracker integrations, are deferred. [Approved scope](IMPLEMENTATION-DECISIONS.md#owner-feature-selection) · [Feature selection](FEATURE-SELECTION.csv)

The import-to-reading MVP is the implementation baseline for this expansion. [MVP baseline](NEXT-MVP.md)
