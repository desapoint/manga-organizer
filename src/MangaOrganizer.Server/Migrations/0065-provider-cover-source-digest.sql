ALTER TABLE series_cover_preference ADD COLUMN source_sha256 BLOB CHECK (length(source_sha256) = 32);
