ALTER TABLE file_operation ADD COLUMN deletion_kind TEXT CHECK (deletion_kind IN ('file', 'series', 'cover'));
