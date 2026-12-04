CREATE TABLE catalog_work (
    id TEXT PRIMARY KEY DEFAULT (lower(hex(randomblob(16)))),
    first_key TEXT NOT NULL UNIQUE
);
CREATE TABLE catalog_work_alias (
    work_key TEXT PRIMARY KEY NOT NULL,
    work_id TEXT NOT NULL REFERENCES catalog_work(id)
) WITHOUT ROWID;
CREATE INDEX catalog_work_alias_work ON catalog_work_alias(work_id);
CREATE TABLE catalog_work_redirect (
    previous_id TEXT PRIMARY KEY REFERENCES catalog_work(id),
    work_id TEXT NOT NULL REFERENCES catalog_work(id)
) WITHOUT ROWID;

ALTER TABLE edition_volume_manifest ADD COLUMN absolute_numbering INTEGER NOT NULL DEFAULT 0
    CHECK (absolute_numbering IN (0, 1));

CREATE TABLE chapter_automatic_mapping (
    source_id TEXT PRIMARY KEY REFERENCES canonical_chapter(id),
    target_id TEXT NOT NULL REFERENCES canonical_chapter(id),
    basis TEXT NOT NULL CHECK (basis IN ('legacy alias', 'absolute numbering'))
) WITHOUT ROWID;
CREATE INDEX chapter_automatic_mapping_target ON chapter_automatic_mapping(target_id);
CREATE INDEX canonical_chapter_mapping_target ON canonical_chapter_mapping(target_id);

CREATE TABLE chapter_mapping_exclusion (
    reference_id TEXT PRIMARY KEY REFERENCES canonical_chapter(id)
) WITHOUT ROWID;

CREATE TABLE chapter_mapping_history (
    id INTEGER PRIMARY KEY,
    reference_id TEXT NOT NULL REFERENCES canonical_chapter(id),
    previous_id TEXT NOT NULL REFERENCES canonical_chapter(id),
    target_id TEXT REFERENCES canonical_chapter(id),
    changed_at TEXT NOT NULL
);

CREATE TABLE canonical_chapter_state (
    owner_id TEXT NOT NULL,
    chapter_id TEXT NOT NULL REFERENCES canonical_chapter(id),
    completed INTEGER CHECK (completed IN (0, 1)),
    completion_members TEXT,
    preference_set INTEGER NOT NULL DEFAULT 0 CHECK (preference_set IN (0, 1)),
    preferred_content_id TEXT,
    preference_members TEXT,
    PRIMARY KEY (owner_id, chapter_id)
) WITHOUT ROWID;

CREATE VIEW chapter_reference AS
SELECT c.*, work.work_id, COALESCE(explicit.target_id, anchor.target_id,
    CASE WHEN suppressed.reference_id IS NULL THEN automatic.target_id END, c.id) AS canonical_id,
    CASE WHEN explicit.target_id IS NOT NULL THEN 'reviewed'
        WHEN suppressed.reference_id IS NOT NULL THEN 'separate'
        WHEN automatic.target_id IS NOT NULL THEN automatic.basis
        WHEN c.source <> '' OR c.volume <> '' THEN 'unresolved'
        ELSE 'local' END AS resolution
FROM canonical_chapter c
JOIN catalog_work_alias work ON work.work_key = c.work_key
LEFT JOIN canonical_chapter_mapping explicit ON explicit.source_id = c.id
LEFT JOIN chapter_mapping_exclusion suppressed ON suppressed.reference_id = c.id
LEFT JOIN chapter_automatic_mapping automatic ON automatic.source_id = c.id AND suppressed.reference_id IS NULL
LEFT JOIN canonical_chapter_mapping anchor ON anchor.source_id = automatic.target_id;

CREATE VIEW chapter_edition_member AS
SELECT manifest.id AS manifest_id, manifest.absolute_numbering, manifest.work_key, manifest.edition,
    manifest.volume, member.value AS label, CAST(member.key AS INTEGER) AS ordinal,
    reference.id AS reference_id, reference.canonical_id
FROM edition_volume_manifest manifest
JOIN json_each(manifest.chapters) member
JOIN chapter_reference reference ON reference.work_key = manifest.work_key AND reference.source = manifest.edition
    AND reference.volume = manifest.volume AND reference.label = member.value;
