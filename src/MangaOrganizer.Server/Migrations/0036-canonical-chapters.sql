CREATE TABLE canonical_chapter (
    id TEXT PRIMARY KEY DEFAULT (lower(hex(randomblob(16)))),
    work_key TEXT NOT NULL,
    source TEXT NOT NULL,
    volume TEXT NOT NULL,
    label TEXT NOT NULL,
    kind TEXT NOT NULL CHECK (kind IN ('chapter', 'part', 'extra')),
    UNIQUE(work_key, source, volume, label)
);

CREATE TABLE canonical_chapter_mapping (
    source_id TEXT PRIMARY KEY REFERENCES canonical_chapter(id),
    target_id TEXT NOT NULL REFERENCES canonical_chapter(id),
    updated_at TEXT NOT NULL
) WITHOUT ROWID;

CREATE VIEW chapter_location_work AS
    SELECT f.id, f.root_id, f.series_key, f.content_id, f.volume_hint, f.chapter_hint,
        COALESCE(linked.id, binding.metadata_id, lower(f.root_id) || '/' || f.series_key) AS work_key
    FROM library_file_numbered f
    LEFT JOIN series_metadata_binding binding ON binding.root_id = f.root_id AND binding.series_key = f.series_key
    LEFT JOIN content_metadata association ON association.content_id = f.content_id
    LEFT JOIN series_metadata linked ON linked.id = association.metadata_id
        AND (linked.series_key = f.series_key OR binding.metadata_id = linked.id)
    WHERE f.series_key IS NOT NULL AND f.content_id IS NOT NULL;

CREATE VIEW canonical_legacy_coverage AS
    SELECT f.work_key, f.content_id, c.volume, c.chapter
    FROM chapter_location_work f JOIN content_chapter c USING (content_id)
    UNION
    SELECT f.work_key, f.content_id, i.volume, label.value
    FROM chapter_location_work f JOIN active_inferred_volume_chapters i USING (content_id), json_each(i.chapters) label
    WHERE NOT EXISTS(SELECT 1 FROM content_chapter c WHERE c.content_id = f.content_id)
    UNION
    SELECT f.work_key, f.content_id, COALESCE(f.volume_hint, ''), f.chapter_hint
    FROM chapter_location_work f WHERE f.chapter_hint IS NOT NULL
        AND NOT EXISTS(SELECT 1 FROM content_chapter c WHERE c.content_id = f.content_id)
        AND NOT EXISTS(SELECT 1 FROM active_inferred_volume_chapters i WHERE i.content_id = f.content_id)
    UNION
    SELECT f.work_key, f.content_id, COALESCE(f.volume_hint, ''), '1'
    FROM chapter_location_work f JOIN content_metadata link USING (content_id)
    JOIN series_metadata metadata ON metadata.id = link.metadata_id AND metadata.id = f.work_key
    WHERE f.chapter_hint IS NULL AND metadata.provider_id IS NOT NULL
        AND metadata.status = 'FINISHED' COLLATE NOCASE AND metadata.total_chapters = 1
        AND (link.reviewed_locations_only = 0 OR EXISTS (
            SELECT 1 FROM file_association_review evidence WHERE evidence.file_id = f.id AND evidence.content_id = f.content_id))
        AND NOT EXISTS(SELECT 1 FROM content_chapter c WHERE c.content_id = f.content_id)
        AND NOT EXISTS(SELECT 1 FROM active_inferred_volume_chapters i WHERE i.content_id = f.content_id);

CREATE VIEW existing_chapter_labels AS
    SELECT work_key, '' AS source, volume, chapter AS label FROM canonical_legacy_coverage
    UNION
    SELECT work_key, '', volume, chapter FROM chapter_completion
    UNION
    SELECT work_key, '', volume, chapter FROM preferred_chapter_release
    UNION
    SELECT series_id, '', volume, chapter FROM series_release_metadata WHERE chapter <> ''
    UNION
    SELECT edition.work_key, edition.edition, edition.volume, label.value
    FROM edition_volume_manifest edition, json_each(edition.chapters) label;
