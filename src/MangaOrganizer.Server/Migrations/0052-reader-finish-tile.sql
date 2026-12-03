ALTER TABLE reader_preference ADD COLUMN hide_finish_tile INTEGER NOT NULL DEFAULT 0 CHECK (hide_finish_tile IN (0, 1));
ALTER TABLE reading_progress ADD COLUMN resume_at_ending INTEGER NOT NULL DEFAULT 0 CHECK (resume_at_ending IN (0, 1));
