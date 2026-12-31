-- Intentionally independent of skill versions, files, FTS and the public blob store.
CREATE TABLE IF NOT EXISTS plugin_revisions (
    plugin_id TEXT NOT NULL,
    digest TEXT NOT NULL,
    manifest_name TEXT NOT NULL,
    version TEXT,
    report TEXT NOT NULL,
    policy INTEGER NOT NULL,
    archive BLOB NOT NULL,
    status TEXT NOT NULL DEFAULT 'pending' CHECK (status IN ('pending', 'rejected', 'approved')),
    PRIMARY KEY (plugin_id, digest)
);

CREATE UNIQUE INDEX IF NOT EXISTS idx_plugin_claimed_label
    ON plugin_revisions(plugin_id, version) WHERE status = 'approved' AND version IS NOT NULL;

-- Retain provenance when an API key is retired.
CREATE TABLE IF NOT EXISTS plugin_checks (
    id INTEGER PRIMARY KEY AUTOINCREMENT,
    plugin_id TEXT NOT NULL,
    digest TEXT NOT NULL,
    submitter_key_id INTEGER,
    reported_commit TEXT,
    source_id TEXT,
    resolved_commit TEXT,
    checked_at TEXT NOT NULL,
    CHECK (
        (submitter_key_id IS NOT NULL AND source_id IS NULL AND resolved_commit IS NULL)
        OR
        (submitter_key_id IS NULL AND reported_commit IS NULL
         AND source_id IS NOT NULL AND length(source_id) > 0
         AND resolved_commit IS NOT NULL AND length(resolved_commit) IN (40, 64)
         AND resolved_commit NOT GLOB '*[^0-9a-f]*')
    ),
    FOREIGN KEY (plugin_id, digest) REFERENCES plugin_revisions(plugin_id, digest)
);

CREATE INDEX IF NOT EXISTS idx_plugin_sync_source ON plugin_checks(plugin_id, source_id)
    WHERE source_id IS NOT NULL;
