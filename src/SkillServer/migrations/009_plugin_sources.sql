-- Retain the original check's review and automatic intent with the private write.
-- An interrupted attempt may only retry the same commit under the same policy.
ALTER TABLE plugin_checks ADD COLUMN source_review TEXT;
ALTER TABLE plugin_checks ADD COLUMN auto_epoch INTEGER;
ALTER TABLE plugin_checks ADD COLUMN auto_generation INTEGER;

CREATE TABLE IF NOT EXISTS plugin_sources (
    plugin_id TEXT PRIMARY KEY,
    source_id TEXT NOT NULL UNIQUE,
    manifest_name TEXT NOT NULL,
    repository TEXT NOT NULL,
    root TEXT NOT NULL,
    branch TEXT,
    tag TEXT,
    commit_pin TEXT,
    interval_minutes INTEGER CHECK (interval_minutes > 0),
    auto_publish INTEGER NOT NULL,
    enabled INTEGER NOT NULL DEFAULT 1,
    epoch INTEGER NOT NULL DEFAULT 1,
    last_check TEXT,
    last_result TEXT,
    last_error TEXT,
    last_commit TEXT,
    last_digest TEXT,
    next_check TEXT,
    retry_after TEXT,
    CHECK ((branch IS NOT NULL) + (tag IS NOT NULL) + (commit_pin IS NOT NULL) = 1),
    FOREIGN KEY (plugin_id, last_digest) REFERENCES plugin_revisions(plugin_id, digest)
);

-- A policy edit, or switching refs and back, must never move a tag pin.
CREATE TABLE IF NOT EXISTS plugin_source_tags (
    source_id TEXT NOT NULL REFERENCES plugin_sources(source_id),
    tag TEXT NOT NULL,
    resolved_commit TEXT NOT NULL,
    PRIMARY KEY (source_id, tag)
);

CREATE TABLE IF NOT EXISTS plugin_source_history (
    source_id TEXT NOT NULL REFERENCES plugin_sources(source_id),
    epoch INTEGER NOT NULL,
    operator_key_id INTEGER NOT NULL,
    changed_at TEXT NOT NULL,
    action TEXT NOT NULL,
    branch TEXT,
    tag TEXT,
    commit_pin TEXT,
    interval_minutes INTEGER,
    auto_publish INTEGER NOT NULL,
    enabled INTEGER NOT NULL,
    PRIMARY KEY (source_id, epoch)
);
