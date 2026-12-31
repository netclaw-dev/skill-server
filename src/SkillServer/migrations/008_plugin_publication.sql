-- A release contains the exact approved projection, including any aliases.
-- Historical links keep resolving after publication, withdrawal and rollback.
CREATE TABLE IF NOT EXISTS plugin_releases (
    id INTEGER PRIMARY KEY,
    plugin_id TEXT NOT NULL,
    digest TEXT NOT NULL,
    version TEXT,
    check_id INTEGER NOT NULL REFERENCES plugin_checks(id),
    UNIQUE (plugin_id, id),
    FOREIGN KEY (plugin_id, digest) REFERENCES plugin_revisions(plugin_id, digest)
);

CREATE TABLE IF NOT EXISTS plugin_members (
    release_id INTEGER NOT NULL REFERENCES plugin_releases(id),
    original_name TEXT NOT NULL,
    name TEXT NOT NULL COLLATE NOCASE,
    description TEXT NOT NULL,
    digest TEXT NOT NULL,
    archive BLOB NOT NULL,
    PRIMARY KEY (release_id, original_name),
    UNIQUE (release_id, name)
);

-- Only this pointer changes when a release becomes visible.
CREATE TABLE IF NOT EXISTS plugin_active (
    plugin_id TEXT PRIMARY KEY,
    generation INTEGER NOT NULL CHECK (generation >= 0),
    release_id INTEGER,
    paused INTEGER NOT NULL DEFAULT 0 CHECK (paused IN (0, 1)),
    FOREIGN KEY (plugin_id, release_id) REFERENCES plugin_releases(plugin_id, id)
);

CREATE TABLE IF NOT EXISTS plugin_history (
    id INTEGER PRIMARY KEY,
    plugin_id TEXT NOT NULL,
    generation INTEGER NOT NULL,
    action TEXT NOT NULL,
    actor TEXT NOT NULL,
    occurred_at TEXT NOT NULL,
    previous_id INTEGER REFERENCES plugin_releases(id),
    release_id INTEGER REFERENCES plugin_releases(id),
    candidate TEXT,
    mode TEXT NOT NULL,
    review TEXT
);
CREATE INDEX IF NOT EXISTS idx_plugin_history ON plugin_history (plugin_id, id);

-- Legacy uploads commit their version separately. Reserve a name at the
-- version insert, under the same SQLite writer lock used by activation.
CREATE TRIGGER IF NOT EXISTS plugin_guard_standalone
BEFORE INSERT ON skill_versions
WHEN EXISTS (
    SELECT 1 FROM skills s
    JOIN plugin_members m ON m.name = s.name
    JOIN plugin_active a ON a.release_id = m.release_id
    WHERE s.id = NEW.skill_id
)
BEGIN
    SELECT RAISE(ABORT, 'plugin_name_conflict');
END;
