CREATE TABLE IF NOT EXISTS load_warnings (
    id bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    device_id text NOT NULL,
    opened_at timestamptz NOT NULL,
    opened_current_a double precision NOT NULL,
    opened_limit_a double precision NOT NULL,
    closed_at timestamptz,
    closed_current_a double precision,
    closed_limit_a double precision
);

CREATE UNIQUE INDEX IF NOT EXISTS ux_load_warnings_active
    ON load_warnings (device_id) WHERE closed_at IS NULL;
CREATE INDEX IF NOT EXISTS ix_load_warnings_history
    ON load_warnings (device_id, id DESC);
