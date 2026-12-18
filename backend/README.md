# PowerLimit — backend

ASP.NET Core Web API (.NET 10), логирование — Serilog, документация API — OpenAPI + Swagger UI.

## Структура

```
src/PowerLimit.Api      — Web API
tests/PowerLimit.Tests  — автотесты (xUnit + WebApplicationFactory)
```

## Запуск в Docker · PL-025

Откройте Docker Desktop в режиме Linux-контейнеров. Все команды выполняйте из папки `backend`. Если API уже запущен через `dotnet run`, остановите его через Ctrl+C, чтобы освободить порт 5258.

```powershell
docker compose up -d --build --wait
```

Compose собирает API на .NET 10 и запускает его после успешных проверок PostgreSQL и Mosquitto. Для первого запуска нужен интернет. При повторном запуске без изменений в коде достаточно `docker compose up -d`. После обновления кода повторите команду с `--build`.

| Команда | Действие |
|---|---|
| `docker compose ps` | Проверить статус трёх контейнеров |
| `docker compose logs --tail 30 api` | Найти сообщение об активной подписке MQTT |
| `docker compose down` | Остановить стенд с сохранением тома PostgreSQL |

Порты опубликованы только на этом компьютере. API доступен на 5258, PostgreSQL на 55432, MQTT с взаимной проверкой сертификатов на 8883. Внутри Docker API подключается к `db:5432` и `broker:8883`. Локальный стенд использует Development для Swagger и тестовую учётную запись БД.

При первом запуске контейнер `provision` выпускает ключ оператора и сертификаты в отдельных томах. Состояние `Exited (0)` для этого контейнера штатное. Повторный запуск сохраняет ключи и данные. Обычный `docker compose down` сохраняет тома. Флаг `-v` удаляет и ключи, и историю.

### Доступ оператора

Чтение открыто. Для `PUT /api/settings` нужен заголовок `Authorization: Bearer <ключ>`. Без действующего ключа сервер вернёт 401. Получить ключ из запущенного контейнера можно в PowerShell.

```powershell
$operatorKey = (docker compose exec -T api cat /run/powerlimit/settings-token).Trim()
Invoke-RestMethod -Method Put -Uri http://localhost:5258/api/settings -Headers @{ Authorization = "Bearer $operatorKey" } -ContentType 'application/json' -Body '{"limitA":16}'
```

В Swagger нажмите Authorize и вставьте только значение ключа. Для локального копирования используйте `$operatorKey | Set-Clipboard`. На фронте запрашивайте ключ у оператора и храните его в памяти сеанса. Исключите ключ из исходников, логов и видеозаписи. Вне localhost используйте HTTPS для API. При необходимости переменная `Settings__Token` заменяет ключ из файла, используйте случайное значение длиной не менее 32 символов. Один ключ соответствует общей роли Operator на стенде.

### Запуск из исходников для разработки

Остановите контейнер API командой `docker compose stop api`, если он запущен. Для локальной сборки нужен .NET 10 SDK.

```powershell
docker compose -f compose.mqtt.yaml up -d --build --wait
New-Item -ItemType Directory -Force .powerlimit/api | Out-Null
docker compose -f compose.mqtt.yaml cp provision:/api/. .powerlimit/api/
dotnet run --project src/PowerLimit.Api --launch-profile http
```

Для локального запуска ключ оператора читается из `.powerlimit/api/settings-token`. Каталог `.powerlimit` исключён из Git. После перевыпуска сертификатов скопируйте их снова. Оба режима используют один том PostgreSQL. [Схема и проверка хранения](docs/storage.md).

| Адрес | Что это |
|---|---|
| http://localhost:5258/health | Готовность PostgreSQL, HTTP 503 при недоступности БД |
| http://localhost:5258/health/live | Liveness — процесс жив |
| http://localhost:5258/api/info | Имя, версия, окружение, время сервера |
| http://localhost:5258/swagger | Swagger UI (только Development) |

## Демонстрация без ESP32

Из каталога `backend` при работающем Docker Desktop запустите деморежим. Он переключит локальный API на устройство `powerlimit-demo`. Остановите запущенный через `dotnet run` сервер, если он занимает порт 5258.

```powershell
docker compose -f compose.demo.yaml up -d --build --wait
```

Контейнер simulator публикует по MQTT одно измерение в секунду. Фронт может продолжать запрашивать [текущее состояние](http://localhost:5258/api/state) раз в секунду и отображать пометку «Демо» для deviceId = powerlimit-demo. Для графика берите [последние 40 точек](http://localhost:5258/api/history?limit=40) в обратном порядке выдачи. История и настройки разделены по deviceId. Если вы меняли лимит демо-устройства, верните 16 А через PUT /api/settings.

| Время в цикле | Что показать при лимите 16 А |
|---|---|
| 0–11 с | Рост нагрузки с 3,2 до 12,1 А |
| 12–19 с | При 12,8 А открывается предупреждение |
| 20–24 с | При 17 А загрузка 106,25%, запас −1 А |
| 25–29 с | При снижении до 12 А предупреждение сохраняется |
| 30–39 с | При 11,9 А предупреждение закрывается |

Цикл повторяется до остановки. [История предупреждений](http://localhost:5258/api/history/warnings) содержит по одной записи на цикл. Для показа с начала выполните `docker compose -f compose.demo.yaml restart simulator`. Для показа потери связи остановите генератор командой `docker compose -f compose.demo.yaml stop simulator` и подождите 11 секунд. Возобновить публикацию можно командой `docker compose -f compose.demo.yaml start simulator`.

После показа остановите деморежим и верните API к устройству из appsettings.json.

```powershell
docker compose -f compose.demo.yaml down
docker compose up -d --wait
```

## ESP32 с тестовыми данными на другом ПК

В этом режиме плата и компьютер с Docker находятся в одной доверенной локальной сети. Остальные участники могут наблюдать за проверкой через демонстрацию экрана. На компьютере рядом с платой откройте PowerShell в папке `backend`. Узнайте IPv4 активного адаптера Wi-Fi командой `ipconfig`. Остановите локальный запуск API через `dotnet run`, если он занимает порт 5258.

```powershell
$env:POWERLIMIT_MQTT_IP = Read-Host "IPv4 Wi-Fi этого ПК"
docker compose -f compose.demo.yaml stop simulator
docker compose -f compose.demo.yaml up -d --build --wait api
New-Item -ItemType Directory -Force .powerlimit/esp32-demo | Out-Null
docker compose -f compose.demo.yaml cp provision:/simulator/. .powerlimit/esp32-demo/
```

Команда запускает API, брокер и PostgreSQL. Источником данных будет ESP32. Для каждой сети используйте актуальный адрес ПК вида 192.168.1.25. Docker публикует только порт MQTT на выбранном IP, API и БД остаются на localhost. Разрешите входящий TCP 8883 только от платы в доверенной сети, если подключение блокирует брандмауэр. Гостевой Wi-Fi с изоляцией клиентов для этой проверки не подходит.

1. Поместите ca.crt, cert.pem и key.pem из .powerlimit/esp32-demo в исключённый из Git каталог main/certs прошивки. Закрытый ключ остаётся у владельца платы.
2. Установите режим DEMO, адрес брокера равный введённому IPv4, порт 8883 и device_id powerlimit-demo. Если прошивка ожидает полный URI, формат `mqtts://192.168.1.25:8883`. Убедитесь, что время ESP32 синхронизировано для проверки сертификатов.
3. Проверьте топик `powerlimit/v1/devices/powerlimit-demo/telemetry`. В [состоянии](http://localhost:5258/api/state) ожидаются deviceId powerlimit-demo, connection online и меняющийся receivedAt. Для проверки источника отключите публикацию на ESP32 более чем на 10 секунд и убедитесь, что connection становится offline.

При смене адреса повторите команды с новым IPv4 и обновите адрес в прошивке. Для возврата к локальному режиму в том же окне выполните следующие команды.

```powershell
docker compose -f compose.demo.yaml down
Remove-Item Env:POWERLIMIT_MQTT_IP
docker compose up -d --wait
```

## Тесты · PL-026

Запускайте команды из каталога backend. Обычный `dotnet test` выполняет 21 проверку HTTP, расчётов, ошибок датчика и тайм-аута. Четыре проверки PostgreSQL пропускаются, если переменная POWERLIMIT_TEST_POSTGRES не задана.

Для полного запуска с PostgreSQL из локального Compose используйте PowerShell.

```powershell
docker compose -f compose.mqtt.yaml up -d --wait db
$env:POWERLIMIT_TEST_POSTGRES = "Host=127.0.0.1;Port=55432;Database=powerlimit;Username=powerlimit;Password=powerlimit"
dotnet test
```

В GitHub Actions полный набор запускается с PostgreSQL 17. Интеграционные тесты проверяют валидацию MQTT, пагинацию, открытие предупреждения при 80%, закрытие ниже 75%, отсутствие дублей, восстановление состояния и сохранение лимита. Каждый тест использует собственную временную схему pg_temp. PostgreSQL удаляет её при закрытии сеанса. Для всех проверок хватает .NET SDK и доступной PostgreSQL. Пакеты передаются прямо обработчику телеметрии, время задают тестовые часы.

## Конфигурация (`appsettings.json`)

- `Serilog` — уровни и формат логов (в Development — `Debug`).
- `ConnectionStrings:Postgres` — строка подключения к БД (используется начиная с PL-017).
- `Cors:AllowedOrigins` — адреса фронтенда, которым разрешены запросы.

Любой параметр переопределяется переменной окружения, например `ConnectionStrings__Postgres=...`.

## Сценарий приёмки PL-016

1. `dotnet build` — сборка без ошибок и предупреждений.
2. `dotnet test` — все тесты зелёные.
3. Запустить приложение → в консоли строка `Now listening on: http://localhost:5258`.
4. `GET /health` → `200`, `"status": "Healthy"`.
5. `GET /api/info` → `200`, в консоли появляется запись лога о запросе.
6. Открыть `/swagger` → видна документация API.

## Телеметрия MQTT

[Контракт, примеры сообщений и запуск локального брокера](docs/telemetry-v1.md). Последнее состояние устройства доступно через GET /api/state.

## Настройка лимита тока · PL-024

`GET /api/settings` возвращает настройку текущего устройства, например `{"limitA":16}`. Чтобы сохранить новое значение, отправьте `PUT /api/settings` с заголовком Authorization из раздела «Доступ оператора», Content-Type application/json и телом `{"limitA":10}`. Ответ 200 содержит сохранённое значение. Допускаются положительные конечные числа, включая дробные. Ошибка валидации возвращает HTTP 400.

Первоначально применяется Telemetry:LimitA. Изменённый лимит хранится в PostgreSQL по device_id. Для первой загрузки настроек и записи требуется доступная база. Следующий GET /api/state рассчитывает нагрузку с сохранённым лимитом даже без нового пакета. Для свежего измерения 8 А при лимите 10 А ответ содержит loadPercent = 80 и reserveA = 2.
