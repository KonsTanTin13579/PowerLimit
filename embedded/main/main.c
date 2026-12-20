#include <math.h>
#include <stdbool.h>
#include <stdint.h>
#include <stdio.h>
#include <string.h>

#include "driver/gpio.h"
#include "driver/spi_master.h"
#include "esp_check.h"
#include "esp_log.h"
#include "esp_timer.h"
#include "freertos/FreeRTOS.h"
#include "freertos/task.h"
#include "sdkconfig.h"
#include "telemetry.h"

#if CONFIG_POWERLIMIT_MODE_REAL

enum {
    ADS_CS = GPIO_NUM_21,
    ADS_MISO = GPIO_NUM_19,
    ADS_RESET = 0x06,
    ADS_START = 0x08,
    ADS_READ_CONFIG = 0x23,
    ADS_WRITE_CONFIG = 0x43,
    WINDOW_US = 1000000,
    READY_POLL_US = 500,
    MIN_WINDOW_SAMPLES = 500,
    ADC_FULL_SCALE_CODE = 1 << 23,
};

static const char *const TAG = "powerlimit_current";
static const double ADC_VOLTS_PER_CODE = 2.048 / ADC_FULL_SCALE_CODE;

typedef struct {
    unsigned count;
    int64_t sum;
    int64_t sum_squares;
    bool clipped;
} current_window_t;

static esp_err_t ads_transfer(spi_device_handle_t adc, spi_transaction_t *transaction)
{
    gpio_set_level(ADS_CS, 0);
    const esp_err_t result = spi_device_polling_transmit(adc, transaction);
    gpio_set_level(ADS_CS, 1);
    return result;
}

static esp_err_t ads_configure(spi_device_handle_t adc)
{
    spi_transaction_t reset = {
        .length = 8, .flags = SPI_TRANS_USE_TXDATA, .tx_data = {ADS_RESET},
    };
    ESP_RETURN_ON_ERROR(ads_transfer(adc, &reset), TAG, "Reset failed");
    vTaskDelay(pdMS_TO_TICKS(20));

    const uint8_t config[] = {
        ADS_WRITE_CONFIG,
        0x81, // AIN0 relative to AVSS, gain 1, PGA bypassed.
        0xA4, // 600 samples/s, normal mode, continuous conversion.
        0x00, // Internal 2.048 V reference.
        0x02, // Signal data-ready on DOUT/DRDY.
    };
    spi_transaction_t write = {.length = sizeof(config) * 8, .tx_buffer = config};
    ESP_RETURN_ON_ERROR(ads_transfer(adc, &write), TAG, "Config write failed");

    const uint8_t read_command[sizeof(config)] = {ADS_READ_CONFIG};
    uint8_t response[sizeof(config)];
    spi_transaction_t read = {
        .length = sizeof(config) * 8, .tx_buffer = read_command, .rx_buffer = response,
    };
    ESP_RETURN_ON_ERROR(ads_transfer(adc, &read), TAG, "Config read failed");
    if (memcmp(response + 1, config + 1, sizeof(config) - 1) != 0) {
        ESP_LOGE(TAG, "ADS1220 config mismatch. Check SPI wiring and power");
        return ESP_ERR_INVALID_RESPONSE;
    }

    spi_transaction_t start = {
        .length = 8, .flags = SPI_TRANS_USE_TXDATA, .tx_data = {ADS_START},
    };
    return ads_transfer(adc, &start);
}

static esp_err_t ads_read_if_ready(spi_device_handle_t adc, current_window_t *window)
{
    gpio_set_level(ADS_CS, 0);
    if (gpio_get_level(ADS_MISO) != 0) {
        gpio_set_level(ADS_CS, 1);
        return ESP_OK;
    }

    // Clock 24 data bits and 8 more to restore DOUT/DRDY to its idle level.
    spi_transaction_t transaction = {
        .length = 32, .flags = SPI_TRANS_USE_TXDATA | SPI_TRANS_USE_RXDATA,
    };
    const esp_err_t result = spi_device_polling_transmit(adc, &transaction);
    gpio_set_level(ADS_CS, 1);
    if (result != ESP_OK) {
        return result;
    }

    int32_t raw = ((int32_t)transaction.rx_data[0] << 16)
                  | ((int32_t)transaction.rx_data[1] << 8)
                  | transaction.rx_data[2];
    if (raw >= ADC_FULL_SCALE_CODE) {
        raw -= 2 * ADC_FULL_SCALE_CODE;
    }
    window->clipped |= raw == -ADC_FULL_SCALE_CODE || raw == ADC_FULL_SCALE_CODE - 1;
    window->count++;
    window->sum += raw;
    window->sum_squares += (int64_t)raw * raw;
    return ESP_OK;
}

static void report_current(const current_window_t *window)
{
    if (window->count < MIN_WINDOW_SAMPLES) {
        ESP_LOGW(TAG, "Only %u samples in window", window->count);
        telemetry_publish_error("adc_insufficient_samples");
        return;
    }
    if (window->clipped) {
        telemetry_publish_error("adc_clipped");
        return;
    }

    // The mean estimates the DC bias. RMS uses the remaining AC component.
    const double mean = (double)window->sum / window->count;
    const double mean_square = (double)window->sum_squares / window->count;
    const double rms_voltage = sqrt(fmax(0.0, mean_square - mean * mean)) * ADC_VOLTS_PER_CODE;
    ESP_LOGI(TAG, "samples=%u adc_dc_v=%.6f adc_ac_rms_v=%.6f",
             window->count, mean * ADC_VOLTS_PER_CODE, rms_voltage);

    const double amps_per_volt = CONFIG_POWERLIMIT_CURRENT_MA_PER_V / 1000.0;
    if (amps_per_volt == 0.0) {
        telemetry_publish_error("current_uncalibrated");
        return;
    }

    telemetry_publish_current(rms_voltage * amps_per_volt);
}

static void notify_sample_poll(void *task)
{
    xTaskNotifyGive((TaskHandle_t)task);
}

static void run_real(void)
{
    const spi_bus_config_t bus = {
        .sclk_io_num = GPIO_NUM_14, .mosi_io_num = GPIO_NUM_13, .miso_io_num = ADS_MISO,
        .quadwp_io_num = -1, .quadhd_io_num = -1,
        .data4_io_num = -1, .data5_io_num = -1, .data6_io_num = -1, .data7_io_num = -1,
    };
    const spi_device_interface_config_t device = {
        .clock_speed_hz = 1000000, .mode = 1, .spics_io_num = -1, .queue_size = 1,
    };
    spi_device_handle_t adc;
    ESP_ERROR_CHECK(gpio_set_level(ADS_CS, 1));
    ESP_ERROR_CHECK(gpio_set_direction(ADS_CS, GPIO_MODE_OUTPUT));
    ESP_ERROR_CHECK(spi_bus_initialize(SPI2_HOST, &bus, SPI_DMA_DISABLED));
    ESP_ERROR_CHECK(spi_bus_add_device(SPI2_HOST, &device, &adc));
    ESP_ERROR_CHECK(gpio_pullup_en(ADS_MISO));

    const esp_timer_create_args_t poll_config = {
        .callback = notify_sample_poll,
        .arg = xTaskGetCurrentTaskHandle(),
        .name = "ads1220_poll",
        .skip_unhandled_events = true,
    };
    esp_timer_handle_t poll_timer;
    ESP_ERROR_CHECK(esp_timer_create(&poll_config, &poll_timer));
    ESP_ERROR_CHECK(esp_timer_start_periodic(poll_timer, READY_POLL_US));

    while (true) {
        if (ads_configure(adc) != ESP_OK) {
            telemetry_publish_error("adc_config_failed");
            vTaskDelay(pdMS_TO_TICKS(1000));
            continue;
        }

        esp_err_t result = ESP_OK;
        bool have_samples = true;
        int64_t deadline = esp_timer_get_time() + WINDOW_US;
        while (result == ESP_OK && have_samples) {
            current_window_t window = {0};
            while (esp_timer_get_time() < deadline) {
                ulTaskNotifyTake(pdTRUE, portMAX_DELAY);
                if (esp_timer_get_time() >= deadline) {
                    break;
                }
                result = ads_read_if_ready(adc, &window);
                if (result != ESP_OK) {
                    ESP_LOGW(TAG, "SPI read failed: %s", esp_err_to_name(result));
                    break;
                }
            }
            if (result == ESP_OK) {
                report_current(&window);
                have_samples = window.count != 0;
            } else {
                telemetry_publish_error("adc_read_failed");
                vTaskDelay(pdMS_TO_TICKS(1000));
            }
            deadline += WINDOW_US;
        }
    }
}
#else
static void run_demo(void)
{
    ESP_LOGI("powerlimit_demo", "DEMO mode, repeating 60-second current scenario");
    const double current_steps[] = {4.0, 8.0, 13.0, 17.0, 12.0, 6.0};
    const TickType_t period = pdMS_TO_TICKS(1000);
    const TickType_t start = xTaskGetTickCount();
    TickType_t next_sample = start;
    while (true) {
        const int second = (int)(((xTaskGetTickCount() - start) / period) % 60);
        if (second == CONFIG_POWERLIMIT_DEMO_ERROR_SECOND) {
            telemetry_publish_error("adc_read_failed");
        } else {
            telemetry_publish_current(current_steps[second / 10]);
        }
        if (xTaskDelayUntil(&next_sample, period) == pdFALSE) {
            next_sample = xTaskGetTickCount();
            xTaskDelayUntil(&next_sample, period);
        }
    }
}
#endif

void app_main(void)
{
    telemetry_start();
#if CONFIG_POWERLIMIT_MODE_REAL
    run_real();
#else
    run_demo();
#endif
}
