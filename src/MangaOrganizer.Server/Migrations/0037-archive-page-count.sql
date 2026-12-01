ALTER TABLE library_content ADD COLUMN archive_page_count INTEGER CHECK (archive_page_count >= 0);

UPDATE library_content AS content SET archive_page_count = (
    SELECT MAX(progress.page_count) FROM reading_progress progress WHERE progress.content_id = content.id
)
WHERE EXISTS (SELECT 1 FROM reading_progress progress WHERE progress.content_id = content.id);
