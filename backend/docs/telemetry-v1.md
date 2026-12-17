# PowerLimit · телеметрия v1

ESP32 публикует JSON в UTF-8 по Wi-Fi через MQTT раз в секунду. Топик устройства — `powerlimit/v1/devices/{device_id}/telemetry`. Backend подписывается на `powerlimit/v1/devices/+/telemetry` и обрабатывает устройство из настройки `Telemetry:DeviceId`. Обмен односторонний. Для локального стенда используются QoS 0 и retain=false. После восстановления связи устройство отправляет свежие измерения.

| Событие | Пример сообщения |
|---|---|
| Ток после калибровки | `{"device_id":"powerlimit-001","status":"ok","current_rms_a":8.4}` |
| Датчик ожидает калибровки | `{"device_id":"powerlimit-001","status":"error","error_code":"current_uncalibrated"}` |
| Ошибка АЦП | `{"device_id":"powerlimit-001","status":"error","error_code":"adc_read_failed"}` |

ESP32 рассчитывает RMS за секунду. Единица измерения — ампер. Для ok требуется конечное число ≥ 0. Для error требуется непустой код ошибки, поле тока опускают. ID в сообщении совпадает с ID в топике. Старый USB-вывод adc_raw и напряжение входа АЦП сами по себе не дают значения тока.

Backend ставит received_at по своим часам в UTC при приёме валидного сообщения. Ошибка датчика тоже подтверждает связь. Повреждённые пакеты и сохранённые брокером сообщения при подписке не обновляют состояние.

## Состояние для фронтенда

`GET /api/state` возвращает последнее состояние одного устройства. Поле connection принимает значения unknown до первого сообщения, online после получения и offline спустя более 10 секунд тишины. receivedAt — время последнего принятого сообщения в формате ISO 8601. При ошибке датчика, до первого пакета или офлайн поля currentRmsA, loadPercent и reserveA равны null. Интерфейс показывает «нет данных». Числовой ноль означает измеренные 0 А.

Загрузка в процентах равна currentRmsA / limitA × 100. Запас в амперах равен limitA − currentRmsA. Отрицательный запас показывает величину превышения. Пример для локального лимита 16 А и измерения 8,4 А — 52,5 % и 7,6 А запаса.

## Проверка с компьютера

В каталоге backend запустите локальный брокер, PostgreSQL и API.

```powershell
docker compose -f compose.mqtt.yaml up -d
dotnet run --project src/PowerLimit.Api --launch-profile http
```

Дождитесь в логе сообщения об активной подписке. Во втором PowerShell из той же папки отправьте один пакет через стандартный ввод.

```powershell
'{"device_id":"powerlimit-001","status":"ok","current_rms_a":8.4}' | docker compose -f compose.mqtt.yaml exec -T broker mosquitto_pub -t powerlimit/v1/devices/powerlimit-001/telemetry -s
Invoke-RestMethod http://localhost:5258/api/state
```

Повторите с сообщением current_uncalibrated из таблицы. Ожидается online с кодом ошибки и пустыми числовыми показаниями. Спустя более 10 секунд без сообщений ожидается offline. Остановить брокер можно командой `docker compose -f compose.mqtt.yaml down`.

Локальный брокер доступен только на этом ПК. Для ESP32 в Wi-Fi укажите доступный плате брокер и его учётные данные. Backend читает Mqtt__Host, Mqtt__Port, Mqtt__Username и Mqtt__Password. Текущий стенд использует MQTT поверх TCP. До подключения прошивки к брокеру источником сообщений служит тестовый издатель.

Backend сохраняет каждое принятое измерение и ошибку датчика в PostgreSQL. При запуске он восстанавливает последнее сообщение с исходным временем получения. Начальный лимит задаёт Telemetry__LimitA. После PUT /api/settings используется сохранённый в PostgreSQL лимит этого устройства. [Схема и проверка хранения](storage.md).
