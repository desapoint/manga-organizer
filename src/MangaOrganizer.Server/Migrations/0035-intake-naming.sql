CREATE TABLE library_intake_naming (
    root_id TEXT PRIMARY KEY REFERENCES library_folder(root_id) ON UPDATE CASCADE ON DELETE CASCADE,
    pattern TEXT NOT NULL
) WITHOUT ROWID;

ALTER TABLE release_tag ADD COLUMN source_evidence TEXT;

CREATE TABLE library_intake_rule (
    root_id TEXT NOT NULL REFERENCES library_folder(root_id) ON UPDATE CASCADE ON DELETE CASCADE,
    priority INTEGER NOT NULL,
    field TEXT NOT NULL CHECK (field IN ('language', 'edition', 'series', 'tag')),
    value TEXT NOT NULL,
    destination TEXT NOT NULL REFERENCES library_folder(root_id) ON UPDATE CASCADE ON DELETE CASCADE,
    PRIMARY KEY (root_id, priority)
) WITHOUT ROWID;
