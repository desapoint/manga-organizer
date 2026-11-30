CREATE TABLE release_alternative (
    work_key TEXT NOT NULL,
    content_id TEXT NOT NULL REFERENCES library_content(id),
    evidence TEXT NOT NULL,
    reason TEXT NOT NULL,
    note TEXT,
    updated_at TEXT NOT NULL,
    PRIMARY KEY(work_key, content_id)
);
CREATE INDEX release_alternative_content ON release_alternative(content_id, work_key);

ALTER TABLE file_operation ADD COLUMN trash_retention_days INTEGER CHECK(trash_retention_days BETWEEN 0 AND 3650);
CREATE TABLE managed_trash_entry (
    operation_id TEXT NOT NULL PRIMARY KEY REFERENCES file_operation(id),
    added_at TEXT NOT NULL,
    expires_at TEXT,
    protected INTEGER NOT NULL DEFAULT 0 CHECK(protected IN (0, 1)),
    revision INTEGER NOT NULL DEFAULT 0
);
