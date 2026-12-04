CREATE TABLE reader_page_delivery (
    content_id TEXT NOT NULL REFERENCES library_content(id) ON DELETE CASCADE,
    revision INTEGER NOT NULL,
    page_index INTEGER NOT NULL,
    PRIMARY KEY (content_id, revision, page_index)
) WITHOUT ROWID;
