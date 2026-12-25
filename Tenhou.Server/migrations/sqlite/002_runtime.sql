-- D03 runtime fields required by the current lobby protocol.
-- Friend rooms, practice panel, room membership and contest entries stay until Q03/I01 retire them.
-- Online connections and FIFO reservation tickets remain unstored.

ALTER TABLE sessions ADD COLUMN practice_panel INTEGER NOT NULL DEFAULT 0 CHECK (practice_panel IN (0, 1));
ALTER TABLE sessions ADD COLUMN room INTEGER NOT NULL DEFAULT 0 CHECK (room >= 0 AND room <= 9999);

CREATE TABLE rooms (
    number INTEGER PRIMARY KEY CHECK (number >= 1000 AND number <= 9999),
    owner_player_id TEXT NOT NULL REFERENCES players(player_id),
    full_table INTEGER NOT NULL CHECK (full_table IN (0, 1)),
    rule TEXT NOT NULL,
    options_json TEXT NOT NULL,
    revision INTEGER NOT NULL CHECK (revision >= 1)
);

CREATE TABLE contest_entries (
    player_id TEXT NOT NULL REFERENCES players(player_id),
    contest_id TEXT NOT NULL,
    starts_at_ms INTEGER NOT NULL,
    PRIMARY KEY (player_id, contest_id)
);
