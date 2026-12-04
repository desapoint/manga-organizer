CREATE TABLE yomi_reader_token (
    singleton INTEGER PRIMARY KEY CHECK (singleton = 1),
    digest BLOB NOT NULL CHECK (length(digest) = 32)
);
