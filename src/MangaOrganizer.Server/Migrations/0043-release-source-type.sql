ALTER TABLE release_tag ADD COLUMN source_type TEXT NOT NULL DEFAULT 'unknown'
    CHECK (source_type IN ('unknown', 'digital', 'scan'));
