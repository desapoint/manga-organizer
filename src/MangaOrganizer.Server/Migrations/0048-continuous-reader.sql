ALTER TABLE reader_preference ADD COLUMN viewer_mode TEXT NOT NULL DEFAULT 'paged'
    CHECK (viewer_mode IN ('paged', 'vertical', 'horizontal'));
ALTER TABLE reader_preference ADD COLUMN reading_width INTEGER NOT NULL DEFAULT 800
    CHECK (reading_width BETWEEN 320 AND 1600);
ALTER TABLE reading_progress ADD COLUMN scroll_offset INTEGER
    CHECK (scroll_offset BETWEEN 0 AND 1000);
