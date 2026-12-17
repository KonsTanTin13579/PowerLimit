CREATE TABLE IF NOT EXISTS telemetry_readings (
    id bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    device_id text NOT NULL CHECK (device_id <> ''),
    received_at timestamptz NOT NULL,
    status text NOT NULL,
    current_rms_a double precision,
    error_code text,
    CHECK (
        (status = 'ok' AND current_rms_a IS NOT NULL AND current_rms_a >= 0
            AND current_rms_a < 'Infinity'::double precision AND error_code IS NULL)
        OR (status = 'error' AND current_rms_a IS NULL
            AND error_code IS NOT NULL AND btrim(error_code) <> '')
    )
);

CREATE INDEX IF NOT EXISTS ix_telemetry_readings_device_time
    ON telemetry_readings (device_id, received_at DESC, id DESC);
