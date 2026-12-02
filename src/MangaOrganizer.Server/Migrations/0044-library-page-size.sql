ALTER TABLE library_settings ADD COLUMN page_size INTEGER NOT NULL DEFAULT 50
    CHECK (page_size IN (50, 100, 200, 500));
