CREATE TABLE reader_profile_detection (
    work_key TEXT PRIMARY KEY NOT NULL,
    generation INTEGER NOT NULL DEFAULT 1,
    queued_at REAL NOT NULL DEFAULT (unixepoch('subsec')),
    completed INTEGER NOT NULL DEFAULT 0 CHECK (completed IN (0, 1)),
    profile TEXT CHECK (profile IN ('manga', 'webtoon', 'western'))
) WITHOUT ROWID;

CREATE INDEX reader_profile_pending ON reader_profile_detection(queued_at DESC, work_key) WHERE completed = 0;
