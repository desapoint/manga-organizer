CREATE TABLE intake_review_queue (
    id INTEGER PRIMARY KEY AUTOINCREMENT,
    root_id TEXT NOT NULL REFERENCES library_folder(root_id) ON DELETE CASCADE,
    kind TEXT NOT NULL CHECK (kind IN ('group', 'split')),
    label TEXT NOT NULL,
    file_count INTEGER NOT NULL CHECK (file_count > 0),
    plan TEXT NOT NULL,
    state TEXT NOT NULL DEFAULT 'queued' CHECK (state IN ('queued', 'complete', 'review')),
    problem TEXT
);
CREATE INDEX intake_review_queue_root ON intake_review_queue(root_id, state, id);
