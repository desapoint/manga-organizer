CREATE TABLE chapter_volume_link (
    root_id TEXT NOT NULL REFERENCES library_root(id) ON DELETE CASCADE,
    series_key TEXT NOT NULL,
    chapter TEXT NOT NULL,
    volume TEXT NOT NULL,
    PRIMARY KEY (root_id, series_key, chapter)
) WITHOUT ROWID;
