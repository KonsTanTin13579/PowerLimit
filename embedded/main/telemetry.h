#pragma once

void telemetry_start(void);
void telemetry_publish_current(double current_rms_a);
void telemetry_publish_error(const char *error_code);
