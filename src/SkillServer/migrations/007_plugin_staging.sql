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
    submitter_key_id INTEGER NOT NULL,
    reported_commit TEXT,
    checked_at TEXT NOT NULL,
    FOREIGN KEY (plugin_id, digest) REFERENCES plugin_revisions(plugin_id, digest)
);
