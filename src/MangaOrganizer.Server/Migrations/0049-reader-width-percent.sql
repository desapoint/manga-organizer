ALTER TABLE reader_preference ADD COLUMN reading_width_percent INTEGER
    CHECK (reading_width_percent BETWEEN 25 AND 100);
