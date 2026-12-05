CREATE TABLE provider_metadata_cache (
    series_id TEXT NOT NULL REFERENCES series_metadata(id) ON DELETE CASCADE,
    provider TEXT NOT NULL,
    field TEXT NOT NULL,
    external_id TEXT NOT NULL,
    fetched_at INTEGER NOT NULL,
    value TEXT NOT NULL CHECK (json_valid(value)),
    PRIMARY KEY (series_id, provider, field)
) WITHOUT ROWID;

CREATE INDEX provider_metadata_cache_age ON provider_metadata_cache(fetched_at);
