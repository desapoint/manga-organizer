CREATE TABLE reader_series_profile (
    owner_id TEXT NOT NULL,
    work_key TEXT NOT NULL,
    profile TEXT NOT NULL CHECK (profile IN ('default', 'manga', 'webtoon', 'western')),
    PRIMARY KEY (owner_id, work_key)
) WITHOUT ROWID;
