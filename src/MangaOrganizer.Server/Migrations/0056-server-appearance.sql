ALTER TABLE library_settings ADD COLUMN theme TEXT NOT NULL DEFAULT 'yomi'
    CHECK (theme IN ('yomi', 'ink', 'paper'));
ALTER TABLE library_settings ADD COLUMN accent TEXT NOT NULL DEFAULT 'default'
    CHECK (accent IN ('default', 'mint', 'coral'));
