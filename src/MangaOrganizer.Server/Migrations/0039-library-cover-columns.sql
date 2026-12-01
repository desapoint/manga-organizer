ALTER TABLE library_settings ADD COLUMN cover_columns INTEGER NOT NULL DEFAULT 10 CHECK (cover_columns BETWEEN 2 AND 14);
