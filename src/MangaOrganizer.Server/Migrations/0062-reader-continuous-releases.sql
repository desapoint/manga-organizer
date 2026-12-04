ALTER TABLE reader_preference ADD COLUMN continuous_releases INTEGER NOT NULL DEFAULT 0
    CHECK (continuous_releases IN (0, 1));
