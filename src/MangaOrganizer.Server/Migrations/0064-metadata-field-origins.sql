ALTER TABLE series_metadata ADD COLUMN field_origins TEXT;

CREATE TABLE series_metadata_provider (
    series_id TEXT NOT NULL REFERENCES series_metadata(id) ON DELETE CASCADE,
    provider TEXT NOT NULL,
    external_id TEXT NOT NULL,
    linked_at TEXT,
    PRIMARY KEY (series_id, provider),
    UNIQUE (provider, external_id)
) WITHOUT ROWID;

INSERT INTO series_metadata_provider (series_id, provider, external_id)
    SELECT id, 'anilist', CAST(provider_id AS TEXT) FROM series_metadata WHERE provider_id IS NOT NULL;

DROP VIEW canonical_legacy_coverage;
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
    WHERE f.chapter_hint IS NULL AND EXISTS(SELECT 1 FROM series_metadata_provider provider WHERE provider.series_id = metadata.id AND provider.provider = 'anilist')
        AND metadata.status = 'FINISHED' COLLATE NOCASE AND metadata.total_chapters = 1
        AND (link.reviewed_locations_only = 0 OR EXISTS (
            SELECT 1 FROM file_association_review evidence WHERE evidence.file_id = f.id AND evidence.content_id = f.content_id))
        AND NOT EXISTS(SELECT 1 FROM content_chapter c WHERE c.content_id = f.content_id)
        AND NOT EXISTS(SELECT 1 FROM active_inferred_volume_chapters i WHERE i.content_id = f.content_id);

DROP INDEX series_metadata_anilist_id;
DROP TRIGGER cover_reading_series_metadata_update;
ALTER TABLE series_metadata DROP COLUMN provider_id;

CREATE TRIGGER cover_reading_series_metadata_provider_insert AFTER INSERT ON series_metadata_provider
BEGIN INSERT INTO cover_reading_invalidate SELECT NEW.series_id, NULL; END;
CREATE TRIGGER cover_reading_series_metadata_provider_update AFTER UPDATE ON series_metadata_provider
BEGIN INSERT INTO cover_reading_invalidate SELECT OLD.series_id, NULL UNION SELECT NEW.series_id, NULL; END;
CREATE TRIGGER cover_reading_series_metadata_provider_delete AFTER DELETE ON series_metadata_provider
BEGIN INSERT INTO cover_reading_invalidate SELECT OLD.series_id, NULL; END;

CREATE TRIGGER cover_reading_series_metadata_update AFTER UPDATE OF id, series_key, status, total_chapters, total_volumes ON series_metadata
WHEN OLD.id IS NOT NEW.id OR OLD.series_key IS NOT NEW.series_key OR OLD.status IS NOT NEW.status OR
    OLD.total_chapters IS NOT NEW.total_chapters OR OLD.total_volumes IS NOT NEW.total_volumes
BEGIN INSERT INTO cover_reading_invalidate SELECT OLD.id, NULL UNION SELECT NEW.id, NULL; END;
