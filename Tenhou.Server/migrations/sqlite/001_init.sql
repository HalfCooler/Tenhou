-- D01 schema v1. Time unit: Unix milliseconds UTC unless noted.
-- Rule version: INTEGER matching RuleDescriptor.Version.
-- Online connections and FIFO reservations are not stored.

PRAGMA foreign_keys = ON;

CREATE TABLE schema_info (
    id INTEGER PRIMARY KEY CHECK (id = 1),
    schema_version INTEGER NOT NULL,
    created_at_ms INTEGER NOT NULL,
    updated_at_ms INTEGER NOT NULL
);

CREATE TABLE schema_migrations (
    version INTEGER PRIMARY KEY,
    name TEXT NOT NULL,
    applied_at_ms INTEGER NOT NULL
);

CREATE TABLE players (
    player_id TEXT PRIMARY KEY,
    kind TEXT NOT NULL CHECK (kind IN ('registered', 'guest')),
    public_name TEXT NOT NULL,
    gender TEXT NOT NULL CHECK (gender IN ('M', 'F')),
    played INTEGER NOT NULL DEFAULT 0 CHECK (played >= 0),
    membership_until_ms INTEGER,
    created_at_ms INTEGER NOT NULL,
    updated_at_ms INTEGER NOT NULL
);

CREATE TABLE identities (
    identity_id TEXT PRIMARY KEY,
    player_id TEXT NOT NULL REFERENCES players(player_id),
    kind TEXT NOT NULL CHECK (kind IN ('login', 'guest')),
    value TEXT NOT NULL,
    created_at_ms INTEGER NOT NULL,
    UNIQUE (kind, value)
);

CREATE TABLE credentials (
    player_id TEXT PRIMARY KEY REFERENCES players(player_id),
    algorithm TEXT NOT NULL,
    salt_hex TEXT NOT NULL,
    hash_hex TEXT NOT NULL,
    iterations INTEGER NOT NULL CHECK (iterations > 0),
    updated_at_ms INTEGER NOT NULL
);

CREATE TABLE sessions (
    session_id TEXT PRIMARY KEY,
    player_id TEXT NOT NULL REFERENCES players(player_id),
    origin_lobby TEXT NOT NULL,
    source_token TEXT,
    created_at_ms INTEGER NOT NULL,
    UNIQUE (player_id),
    UNIQUE (source_token)
);

CREATE TABLE player_stats (
    player_id TEXT NOT NULL REFERENCES players(player_id),
    category TEXT NOT NULL,
    rule_version INTEGER NOT NULL,
    level INTEGER NOT NULL,
    points INTEGER NOT NULL,
    games INTEGER NOT NULL CHECK (games >= 0),
    rating REAL NOT NULL,
    place0 INTEGER NOT NULL CHECK (place0 >= 0),
    place1 INTEGER NOT NULL CHECK (place1 >= 0),
    place2 INTEGER NOT NULL CHECK (place2 >= 0),
    place3 INTEGER NOT NULL CHECK (place3 >= 0),
    PRIMARY KEY (player_id, category)
);

CREATE TABLE tables (
    table_id TEXT PRIMARY KEY,
    rule TEXT NOT NULL,
    rule_version INTEGER NOT NULL,
    options_json TEXT NOT NULL,
    stage TEXT NOT NULL,
    ranked INTEGER NOT NULL CHECK (ranked IN (0, 1)),
    origin_lobby TEXT NOT NULL,
    reservation_type INTEGER NOT NULL,
    table_kind TEXT NOT NULL CHECK (table_kind IN ('ranked', 'contest', 'practice', 'legacy_room', 'variant')),
    player_count INTEGER NOT NULL CHECK (player_count IN (3, 4)),
    settled INTEGER NOT NULL DEFAULT 0 CHECK (settled IN (0, 1)),
    created_at_ms INTEGER NOT NULL,
    updated_at_ms INTEGER NOT NULL
);

CREATE TABLE seats (
    table_id TEXT NOT NULL REFERENCES tables(table_id),
    seat INTEGER NOT NULL CHECK (seat >= 0 AND seat <= 3),
    player_id TEXT REFERENCES players(player_id),
    occupant_kind TEXT NOT NULL CHECK (occupant_kind IN ('human', 'bot')),
    display_name TEXT NOT NULL,
    PRIMARY KEY (table_id, seat),
    UNIQUE (table_id, player_id),
    CHECK (
        (occupant_kind = 'bot' AND player_id IS NULL) OR
        (occupant_kind = 'human' AND player_id IS NOT NULL)
    )
);

CREATE TABLE recovery_links (
    recovery_id TEXT PRIMARY KEY,
    player_id TEXT NOT NULL REFERENCES players(player_id),
    session_id TEXT NOT NULL REFERENCES sessions(session_id),
    token_hash TEXT NOT NULL UNIQUE,
    table_id TEXT REFERENCES tables(table_id),
    seat INTEGER,
    created_at_ms INTEGER NOT NULL,
    expires_at_ms INTEGER,
    UNIQUE (player_id),
    CHECK (
        (table_id IS NULL AND seat IS NULL) OR
        (table_id IS NOT NULL AND seat IS NOT NULL AND seat >= 0 AND seat <= 3)
    )
);

CREATE TABLE table_events (
    table_id TEXT NOT NULL REFERENCES tables(table_id),
    seq INTEGER NOT NULL CHECK (seq >= 0),
    kind TEXT NOT NULL CHECK (kind IN ('start', 'action')),
    seat INTEGER,
    action_kind TEXT,
    action_tiles_json TEXT,
    wall_json TEXT,
    created_at_ms INTEGER NOT NULL,
    PRIMARY KEY (table_id, seq)
);

CREATE TABLE checkpoints (
    table_id TEXT PRIMARY KEY REFERENCES tables(table_id),
    command_seq INTEGER NOT NULL CHECK (command_seq >= -1),
    stage TEXT NOT NULL,
    remaining_json TEXT NOT NULL,
    elapsed_json TEXT NOT NULL,
    reserve_json TEXT NOT NULL,
    updated_at_ms INTEGER NOT NULL
);

CREATE TABLE results (
    table_id TEXT NOT NULL REFERENCES tables(table_id),
    seat INTEGER NOT NULL CHECK (seat >= 0 AND seat <= 3),
    player_id TEXT REFERENCES players(player_id),
    place INTEGER NOT NULL CHECK (place >= 0 AND place <= 3),
    score INTEGER NOT NULL,
    settled_at_ms INTEGER NOT NULL,
    PRIMARY KEY (table_id, seat)
);

CREATE TABLE paifu_index (
    table_id TEXT PRIMARY KEY REFERENCES tables(table_id),
    format TEXT NOT NULL CHECK (format IN ('xml', 'json')),
    relative_path TEXT NOT NULL,
    sha256 TEXT,
    byte_length INTEGER,
    created_at_ms INTEGER NOT NULL
);

CREATE INDEX ix_identities_player ON identities(player_id);
CREATE INDEX ix_seats_player ON seats(player_id);
CREATE INDEX ix_recovery_table ON recovery_links(table_id);
CREATE INDEX ix_tables_settled ON tables(settled);
