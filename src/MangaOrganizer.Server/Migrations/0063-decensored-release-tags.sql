CREATE TABLE release_tag_updated (
    content_id TEXT PRIMARY KEY REFERENCES library_content(id) ON DELETE CASCADE,
    language TEXT,
    color TEXT NOT NULL CHECK (color IN ('unknown', 'black-and-white', 'full-color', 'partial')),
    censorship TEXT NOT NULL CHECK (censorship IN ('unknown', 'uncensored', 'decensored', 'censored', 'mixed')),
    edition_name TEXT,
    group_name TEXT,
    revision INTEGER NOT NULL CHECK (revision > 0),
    updated_at TEXT NOT NULL,
    source_evidence TEXT,
    source_type TEXT NOT NULL DEFAULT 'unknown' CHECK (source_type IN ('unknown', 'digital', 'scan'))
);

INSERT INTO release_tag_updated (content_id, language, color, censorship, edition_name, group_name, revision, updated_at, source_evidence, source_type)
SELECT content_id, language, color, censorship, edition_name, group_name, revision, updated_at, source_evidence, source_type
FROM release_tag;

DROP TABLE release_tag;
ALTER TABLE release_tag_updated RENAME TO release_tag;
