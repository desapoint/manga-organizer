ALTER TABLE library_folder ADD COLUMN allow_deletion INTEGER NOT NULL DEFAULT 0 CHECK (allow_deletion IN (0, 1));
