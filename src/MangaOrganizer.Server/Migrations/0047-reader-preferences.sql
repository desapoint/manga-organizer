CREATE TABLE reader_preference (
    owner_id TEXT NOT NULL,
    work_key TEXT NOT NULL,
    direction TEXT NOT NULL CHECK (direction IN ('rtl', 'ltr')),
    layout TEXT NOT NULL CHECK (layout IN ('single', 'spread')),
    fit TEXT NOT NULL CHECK (fit IN ('page', 'width', 'height', 'original')),
    zoom INTEGER NOT NULL CHECK (zoom BETWEEN 50 AND 300),
    zone_width INTEGER NOT NULL CHECK (zone_width BETWEEN 0 AND 50),
    updated_at TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP,
    PRIMARY KEY (owner_id, work_key)
) WITHOUT ROWID;
