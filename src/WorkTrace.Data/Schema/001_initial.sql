-- WorkTrace schema v1. All timestamps are UTC unix milliseconds (INTEGER).
-- Enum columns store the numeric values of the enums in WorkTrace.Core.Model.
-- This file is the storage contract; later changes go into new numbered files.

CREATE TABLE signal (
    id              INTEGER PRIMARY KEY,
    source          INTEGER NOT NULL,
    process         TEXT    NOT NULL DEFAULT '',
    key             TEXT    NOT NULL,
    display_name    TEXT    NOT NULL,
    privacy         INTEGER NOT NULL DEFAULT 0,
    attributes      TEXT    NOT NULL DEFAULT '{}',   -- JSON object of string -> string
    first_seen_utc  INTEGER NOT NULL,
    last_seen_utc   INTEGER NOT NULL,
    UNIQUE (source, process, key)
);

CREATE TABLE span (
    id          INTEGER PRIMARY KEY,
    signal_id   INTEGER NOT NULL REFERENCES signal(id) ON DELETE CASCADE,
    kind        INTEGER NOT NULL,                    -- SpanKind
    start_utc   INTEGER NOT NULL,
    end_utc     INTEGER NOT NULL,
    is_open     INTEGER NOT NULL DEFAULT 0
);
CREATE INDEX ix_span_time ON span (start_utc, end_utc);
CREATE INDEX ix_span_signal ON span (signal_id, kind, start_utc);
CREATE UNIQUE INDEX ux_span_open ON span (signal_id, kind) WHERE is_open = 1;

CREATE TABLE session_state (
    id          INTEGER PRIMARY KEY,
    state       INTEGER NOT NULL,                    -- SessionState
    start_utc   INTEGER NOT NULL,
    end_utc     INTEGER NOT NULL,
    is_open     INTEGER NOT NULL DEFAULT 0
);
CREATE INDEX ix_session_state_time ON session_state (start_utc, end_utc);

CREATE TABLE topic (
    id              INTEGER PRIMARY KEY,
    parent_id       INTEGER REFERENCES topic(id),
    name            TEXT    NOT NULL,
    code            TEXT,
    billable        INTEGER NOT NULL DEFAULT 1,
    decay_minutes   INTEGER,
    color           TEXT,
    archived        INTEGER NOT NULL DEFAULT 0,
    notes           TEXT,
    created_utc     INTEGER NOT NULL
);

CREATE TABLE label (
    id          INTEGER PRIMARY KEY,
    signal_id   INTEGER NOT NULL REFERENCES signal(id) ON DELETE CASCADE,
    topic_id    INTEGER NOT NULL REFERENCES topic(id),
    note        TEXT,
    from_utc    INTEGER,
    to_utc      INTEGER,
    created_utc INTEGER NOT NULL
);
CREATE INDEX ix_label_signal ON label (signal_id);

CREATE TABLE rule (
    id          INTEGER PRIMARY KEY,
    action      INTEGER NOT NULL,                    -- RuleAction
    topic_id    INTEGER REFERENCES topic(id),
    source      INTEGER,                             -- SignalSource or NULL for any
    field       INTEGER NOT NULL,                    -- RuleField
    match       INTEGER NOT NULL,                    -- MatchType
    pattern     TEXT    NOT NULL,
    priority    INTEGER NOT NULL DEFAULT 100,
    origin      INTEGER NOT NULL DEFAULT 1,          -- RuleOrigin
    enabled     INTEGER NOT NULL DEFAULT 1,
    note        TEXT,
    created_utc INTEGER NOT NULL
);

CREATE TABLE assignment (
    id          INTEGER PRIMARY KEY,
    signal_id   INTEGER NOT NULL REFERENCES signal(id) ON DELETE CASCADE,
    disposition INTEGER NOT NULL,                    -- Disposition
    topic_id    INTEGER REFERENCES topic(id),
    method      INTEGER NOT NULL DEFAULT 0,          -- AssignmentMethod
    confidence  REAL    NOT NULL DEFAULT 1.0,
    rule_id     INTEGER,
    from_utc    INTEGER,
    to_utc      INTEGER
);
CREATE INDEX ix_assignment_signal ON assignment (signal_id);

CREATE TABLE suggestion (
    id          INTEGER PRIMARY KEY,
    kind        INTEGER NOT NULL,                    -- SuggestionKind
    topic_id    INTEGER REFERENCES topic(id),
    signal_id   INTEGER REFERENCES signal(id) ON DELETE CASCADE,
    payload     TEXT    NOT NULL DEFAULT '{}',
    confidence  REAL    NOT NULL DEFAULT 0,
    evidence    TEXT    NOT NULL DEFAULT '',
    status      INTEGER NOT NULL DEFAULT 0,          -- SuggestionStatus
    dedup_key   TEXT    NOT NULL UNIQUE,
    created_utc INTEGER NOT NULL
);
CREATE INDEX ix_suggestion_status ON suggestion (status);

CREATE TABLE pin (
    id          INTEGER PRIMARY KEY,
    topic_id    INTEGER NOT NULL REFERENCES topic(id),
    start_utc   INTEGER NOT NULL,
    end_utc     INTEGER,                             -- NULL while active
    note        TEXT
);

CREATE TABLE manual_entry (
    id          INTEGER PRIMARY KEY,
    topic_id    INTEGER REFERENCES topic(id),        -- NULL marks a break
    start_utc   INTEGER NOT NULL,
    end_utc     INTEGER,                             -- NULL while the manual timer runs
    activity    TEXT,
    note        TEXT,
    origin      INTEGER NOT NULL DEFAULT 2           -- ManualEntryOrigin
);
CREATE INDEX ix_manual_entry_time ON manual_entry (start_utc);

CREATE TABLE setting (
    key     TEXT PRIMARY KEY,
    value   TEXT NOT NULL
);
