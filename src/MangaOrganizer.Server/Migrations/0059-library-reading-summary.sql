CREATE TABLE cover_reading_summary (
    id INTEGER PRIMARY KEY,
    root_id TEXT NOT NULL,
    series_key TEXT NOT NULL,
    owner_id TEXT NOT NULL,
    status TEXT NOT NULL,
    unit TEXT,
    read_count INTEGER NOT NULL,
    total_count INTEGER NOT NULL,
    UNIQUE (root_id, series_key, owner_id)
);

CREATE TABLE cover_reading_dependency (
    summary_id INTEGER NOT NULL,
    work_key TEXT NOT NULL,
    PRIMARY KEY (work_key, summary_id)
) WITHOUT ROWID;
CREATE INDEX cover_reading_dependency_summary ON cover_reading_dependency(summary_id);

CREATE TRIGGER cover_reading_summary_delete AFTER DELETE ON cover_reading_summary
BEGIN
    DELETE FROM cover_reading_dependency WHERE summary_id = OLD.id;
END;

-- Include catalog membership so new or changed locations can refresh an existing summary.
CREATE VIEW cover_reading_content_work AS
    SELECT f.content_id, lower(f.root_id) || '/' || f.series_key AS work_key
    FROM library_file f WHERE f.series_key IS NOT NULL
    UNION ALL
    SELECT content_id, metadata_id FROM content_metadata
    UNION ALL
    SELECT f.content_id, binding.metadata_id
    FROM library_file f JOIN series_metadata_binding binding USING (root_id, series_key);

CREATE VIEW cover_reading_invalidate(work_key, owner_id) AS SELECT NULL, NULL WHERE 0;
CREATE TRIGGER cover_reading_invalidate_work INSTEAD OF INSERT ON cover_reading_invalidate
BEGIN
    DELETE FROM cover_reading_summary
    WHERE id IN (SELECT summary_id FROM cover_reading_dependency WHERE work_key = NEW.work_key)
        AND (NEW.owner_id IS NULL OR owner_id = NEW.owner_id);
END;

CREATE TRIGGER cover_reading_root_availability AFTER UPDATE OF state ON library_root
WHEN (NEW.state = 'unavailable') <> (OLD.state = 'unavailable')
BEGIN
    DELETE FROM cover_reading_summary WHERE root_id = NEW.id;
END;

CREATE TRIGGER cover_reading_root_removed AFTER DELETE ON library_root
BEGIN
    DELETE FROM cover_reading_summary WHERE root_id = OLD.id;
END;

CREATE TRIGGER cover_reading_folder_role AFTER UPDATE OF kind ON library_folder
WHEN (NEW.kind IN ('library', 'both')) <> (OLD.kind IN ('library', 'both'))
BEGIN
    DELETE FROM cover_reading_summary WHERE root_id = NEW.root_id;
END;

CREATE TRIGGER cover_reading_folder_removed AFTER DELETE ON library_folder
BEGIN
    DELETE FROM cover_reading_summary WHERE root_id = OLD.root_id;
END;
