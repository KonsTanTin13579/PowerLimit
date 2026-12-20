#include "telemetry.h"

#include <stdbool.h>
#include <stdio.h>
#include <string.h>

#include "esp_event.h"
#include "esp_log.h"
#include "esp_netif.h"
#include "esp_netif_sntp.h"
#include "esp_timer.h"
#include "esp_wifi.h"
#include "freertos/FreeRTOS.h"
#include "freertos/event_groups.h"
#include "freertos/queue.h"
#include "freertos/task.h"
#include "mqtt_client.h"
#include "nvs_flash.h"
#include "sdkconfig.h"

#define DEVICE_ID "powerlimit-demo"
#define WIFI_READY BIT0
#define MQTT_READY BIT1

static const char *const TAG = "powerlimit_mqtt";
static const char *const TOPIC = "powerlimit/v1/devices/" DEVICE_ID "/telemetry";

#ifdef POWERLIMIT_HAS_CERTIFICATES
extern const char ca_cert[] asm("_binary_ca_crt_start");
extern const char client_cert[] asm("_binary_cert_pem_start");
extern const char client_key[] asm("_binary_key_pem_start");
#else
static const char ca_cert[] = "";
static const char client_cert[] = "";
static const char client_key[] = "";
#endif

typedef struct {
    char json[128];
    int64_t generated_us;
} telemetry_message_t;

static EventGroupHandle_t connection_events;
static QueueHandle_t pending_message;
static esp_timer_handle_t wifi_retry_timer;
static esp_mqtt_client_handle_t mqtt;

static bool is_connected(void)
{
    const EventBits_t ready = WIFI_READY | MQTT_READY;
    return connection_events && (xEventGroupGetBits(connection_events) & ready) == ready;
}

static void queue_message(telemetry_message_t *message)
{
    message->generated_us = esp_timer_get_time();
    ESP_LOGI(TAG, "topic=%s payload=%s", TOPIC, message->json);
    if (is_connected()) {
        xQueueOverwrite(pending_message, message);
    } else {
        ESP_LOGI(TAG, "Offline: skipped publication");
    }
}

void telemetry_publish_current(double current_rms_a)
{
    telemetry_message_t message = {0};
    snprintf(message.json, sizeof(message.json),
             "{\"device_id\":\"" DEVICE_ID "\",\"status\":\"ok\",\"current_rms_a\":%.3f}",
             current_rms_a);
    queue_message(&message);
}

void telemetry_publish_error(const char *error_code)
{
    telemetry_message_t message = {0};
    snprintf(message.json, sizeof(message.json),
             "{\"device_id\":\"" DEVICE_ID "\",\"status\":\"error\",\"error_code\":\"%s\"}",
             error_code);
    queue_message(&message);
}

static void schedule_wifi_retry(void)
{
    const esp_err_t result = esp_timer_start_once(wifi_retry_timer, 5000000);
    if (result != ESP_OK && result != ESP_ERR_INVALID_STATE) {
        ESP_LOGW(TAG, "Cannot schedule Wi-Fi retry: %s", esp_err_to_name(result));
    }
}

static void retry_wifi(void *arg)
{
    (void)arg;
    if (xEventGroupGetBits(connection_events) & WIFI_READY) {
        return;
    }
    const esp_err_t result = esp_wifi_connect();
    if (result != ESP_OK) {
        ESP_LOGW(TAG, "Wi-Fi connection attempt failed: %s", esp_err_to_name(result));
        schedule_wifi_retry();
    }
}

static void wifi_event(void *arg, esp_event_base_t base, int32_t id, void *data)
{
    (void)arg;
    if (base == WIFI_EVENT && id == WIFI_EVENT_STA_START) {
        retry_wifi(NULL);
    } else if (base == WIFI_EVENT && id == WIFI_EVENT_STA_DISCONNECTED) {
        const wifi_event_sta_disconnected_t *event = data;
        xEventGroupClearBits(connection_events, WIFI_READY);
        xQueueReset(pending_message);
        ESP_LOGW(TAG, "Wi-Fi disconnected (reason %u); retry in 5 s", event->reason);
        schedule_wifi_retry();
    } else if (base == IP_EVENT && id == IP_EVENT_STA_GOT_IP) {
        const ip_event_got_ip_t *event = data;
        esp_timer_stop(wifi_retry_timer);
        ESP_LOGI(TAG, "Wi-Fi connected, IP=" IPSTR, IP2STR(&event->ip_info.ip));
        xEventGroupSetBits(connection_events, WIFI_READY);
    } else if (base == IP_EVENT && id == IP_EVENT_STA_LOST_IP) {
        xEventGroupClearBits(connection_events, WIFI_READY);
        xQueueReset(pending_message);
        ESP_LOGW(TAG, "Wi-Fi lost IP address");
    }
}

static void mqtt_event(void *arg, esp_event_base_t base, int32_t id, void *data)
{
    (void)arg;
    (void)base;
    const esp_mqtt_event_handle_t event = data;
    switch ((esp_mqtt_event_id_t)id) {
        case MQTT_EVENT_BEFORE_CONNECT:
            ESP_LOGI(TAG, "Connecting to MQTT broker with mTLS");
            break;
        case MQTT_EVENT_CONNECTED:
            ESP_LOGI(TAG, "MQTT connected");
            xEventGroupSetBits(connection_events, MQTT_READY);
            break;
        case MQTT_EVENT_DISCONNECTED:
            xEventGroupClearBits(connection_events, MQTT_READY);
            xQueueReset(pending_message);
            ESP_LOGW(TAG, "MQTT disconnected; automatic reconnection enabled");
            break;
        case MQTT_EVENT_ERROR:
            xEventGroupClearBits(connection_events, MQTT_READY);
            ESP_LOGE(TAG, "MQTT error: type=%d TLS=%#x stack=%#x socket=%d",
                     event->error_handle->error_type,
                     event->error_handle->esp_tls_last_esp_err,
                     event->error_handle->esp_tls_stack_err,
                     event->error_handle->esp_transport_sock_errno);
            break;
        default:
            break;
    }
}

static void init_wifi(void)
{
    esp_err_t result = nvs_flash_init();
    if (result == ESP_ERR_NVS_NO_FREE_PAGES || result == ESP_ERR_NVS_NEW_VERSION_FOUND) {
        ESP_ERROR_CHECK(nvs_flash_erase());
        result = nvs_flash_init();
    }
    ESP_ERROR_CHECK(result);
    ESP_ERROR_CHECK(esp_netif_init());
    ESP_ERROR_CHECK(esp_event_loop_create_default());
    ESP_ERROR_CHECK(esp_netif_create_default_wifi_sta() ? ESP_OK : ESP_ERR_NO_MEM);
    const wifi_init_config_t init_config = WIFI_INIT_CONFIG_DEFAULT();
    ESP_ERROR_CHECK(esp_wifi_init(&init_config));
    ESP_ERROR_CHECK(esp_wifi_set_storage(WIFI_STORAGE_RAM));
    ESP_ERROR_CHECK(esp_wifi_set_mode(WIFI_MODE_STA));
    wifi_config_t wifi_config = {0};
    memcpy(wifi_config.sta.ssid, CONFIG_POWERLIMIT_WIFI_SSID, strlen(CONFIG_POWERLIMIT_WIFI_SSID));
    memcpy(wifi_config.sta.password, CONFIG_POWERLIMIT_WIFI_PASSWORD, strlen(CONFIG_POWERLIMIT_WIFI_PASSWORD));
    ESP_ERROR_CHECK(esp_wifi_set_config(WIFI_IF_STA, &wifi_config));
    const esp_timer_create_args_t retry_config = {
        .callback = retry_wifi, .name = "wifi_retry",
    };
    ESP_ERROR_CHECK(esp_timer_create(&retry_config, &wifi_retry_timer));
    ESP_ERROR_CHECK(esp_event_handler_register(WIFI_EVENT, ESP_EVENT_ANY_ID, wifi_event, NULL));
    ESP_ERROR_CHECK(esp_event_handler_register(IP_EVENT, ESP_EVENT_ANY_ID, wifi_event, NULL));
    ESP_LOGI(TAG, "Connecting to Wi-Fi");
    ESP_ERROR_CHECK(esp_wifi_start());
}

static void publisher_task(void *arg)
{
    (void)arg;
    init_wifi();
    xEventGroupWaitBits(connection_events, WIFI_READY, pdFALSE, pdTRUE, portMAX_DELAY);

    // TLS certificate validation requires a real clock, even though telemetry uses server time.
    esp_sntp_config_t time_config = ESP_NETIF_SNTP_DEFAULT_CONFIG(CONFIG_POWERLIMIT_NTP_SERVER);
    ESP_ERROR_CHECK(esp_netif_sntp_init(&time_config));
    while (esp_netif_sntp_sync_wait(pdMS_TO_TICKS(10000)) != ESP_OK) {
        ESP_LOGW(TAG, "Waiting for NTP time synchronization");
    }
    ESP_LOGI(TAG, "Time synchronized");
    xEventGroupWaitBits(connection_events, WIFI_READY, pdFALSE, pdTRUE, portMAX_DELAY);

    const esp_mqtt_client_config_t config = {
        .broker.address.hostname = CONFIG_POWERLIMIT_MQTT_HOST,
        .broker.address.transport = MQTT_TRANSPORT_OVER_SSL,
        .broker.address.port = 8883,
        .broker.verification.certificate = ca_cert,
        .credentials.client_id = DEVICE_ID,
        .credentials.authentication.certificate = client_cert,
        .credentials.authentication.key = client_key,
        .session.protocol_ver = MQTT_PROTOCOL_V_3_1_1,
        .session.keepalive = 10,
        .network.reconnect_timeout_ms = 5000,
        .network.timeout_ms = 5000,
    };
    mqtt = esp_mqtt_client_init(&config);
    ESP_ERROR_CHECK(mqtt ? ESP_OK : ESP_ERR_NO_MEM);
    ESP_ERROR_CHECK(esp_mqtt_client_register_event(mqtt, ESP_EVENT_ANY_ID, mqtt_event, NULL));
    ESP_ERROR_CHECK(esp_mqtt_client_start(mqtt));
    while (true) {
        telemetry_message_t message;
        if (xQueueReceive(pending_message, &message, portMAX_DELAY) == pdTRUE &&
            is_connected() && esp_timer_get_time() - message.generated_us < 1000000) {
            const int result = esp_mqtt_client_publish(mqtt, TOPIC, message.json, 0, 0, false);
            if (result >= 0) {
                ESP_LOGI(TAG, "Published QoS 0, retain=false");
            } else {
                ESP_LOGW(TAG, "MQTT publish failed");
            }
        }
    }
}

void telemetry_start(void)
{
    if (!ca_cert[0] || !client_cert[0] || !client_key[0] ||
        !CONFIG_POWERLIMIT_WIFI_SSID[0] || !CONFIG_POWERLIMIT_MQTT_HOST[0]) {
        ESP_LOGW(TAG, "Configure Wi-Fi/MQTT host and provide all three certificates to enable mTLS");
        return;
    }
    if (strlen(CONFIG_POWERLIMIT_WIFI_SSID) > sizeof(((wifi_config_t *)0)->sta.ssid) ||
        strlen(CONFIG_POWERLIMIT_WIFI_PASSWORD) > sizeof(((wifi_config_t *)0)->sta.password)) {
        ESP_LOGE(TAG, "Wi-Fi credentials exceed ESP32 field size");
        return;
    }
    connection_events = xEventGroupCreate();
    pending_message = xQueueCreate(1, sizeof(telemetry_message_t));
    ESP_ERROR_CHECK(connection_events && pending_message ? ESP_OK : ESP_ERR_NO_MEM);
    ESP_ERROR_CHECK(xTaskCreate(publisher_task, "mqtt_publisher", 6144, NULL, 5, NULL)
                    == pdPASS ? ESP_OK : ESP_ERR_NO_MEM);
}
