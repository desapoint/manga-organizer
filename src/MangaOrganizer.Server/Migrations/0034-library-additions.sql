CREATE TABLE library_addition (
    file_id TEXT NOT NULL,
    content_id TEXT NOT NULL REFERENCES library_content(id),
    added_at TEXT,
    PRIMARY KEY (file_id, content_id)
) WITHOUT ROWID;
