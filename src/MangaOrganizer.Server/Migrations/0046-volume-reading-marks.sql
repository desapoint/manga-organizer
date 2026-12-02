CREATE TABLE volume_completion (
    owner_id TEXT NOT NULL,
    work_key TEXT NOT NULL,
    volume TEXT NOT NULL,
    completed INTEGER NOT NULL CHECK (completed IN (0, 1)),
    PRIMARY KEY (owner_id, work_key, volume)
) WITHOUT ROWID;
