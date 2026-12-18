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

Порты опубликованы только на этом компьютере. API доступен на 5258, PostgreSQL на 55432, MQTT на 1883. Внутри Docker API подключается к `db:5432` и `broker:1883`. Локальный стенд использует Development для Swagger и тестовые учётные данные. Для подключения ESP32 по Wi-Fi нужен доступный плате брокер.

### Запуск из исходников для разработки

Остановите контейнер API командой `docker compose stop api`, если он запущен. Для локальной сборки нужен .NET 10 SDK.

```powershell
docker compose -f compose.mqtt.yaml up -d --wait
dotnet run --project src/PowerLimit.Api --launch-profile http
```

Оба режима используют один том PostgreSQL. [Схема и проверка хранения](docs/storage.md).

| Адрес | Что это |
|---|---|
| http://localhost:5258/health | Общий healthcheck (все проверки, JSON) |
| http://localhost:5258/health/live | Liveness — процесс жив |
| http://localhost:5258/api/info | Имя, версия, окружение, время сервера |
| http://localhost:5258/swagger | Swagger UI (только Development) |

## Тесты · PL-026

Запускайте команды из каталога backend. Обычный `dotnet test` выполняет 12 проверок HTTP, расчётов, ошибок датчика и тайм-аута. Две проверки PostgreSQL пропускаются, если переменная POWERLIMIT_TEST_POSTGRES не задана.

Для полного запуска с PostgreSQL из локального Compose используйте PowerShell.

```powershell
docker compose -f compose.mqtt.yaml up -d --wait db
$env:POWERLIMIT_TEST_POSTGRES = "Host=127.0.0.1;Port=55432;Database=powerlimit;Username=powerlimit;Password=powerlimit"
dotnet test
```

Два интеграционных теста проверяют открытие предупреждения при 80%, закрытие ниже 75%, отсутствие дублей, восстановление состояния и сохранение лимита. Каждый тест использует собственную временную схему pg_temp. PostgreSQL удаляет её при закрытии сеанса. Для всех проверок хватает .NET SDK и доступной PostgreSQL. Пакеты передаются прямо обработчику телеметрии, время задают тестовые часы.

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

`GET /api/settings` возвращает настройку текущего устройства, например `{"limitA":16}`. Чтобы сохранить новое значение, отправьте `PUT /api/settings` с Content-Type application/json и телом `{"limitA":10}`. Ответ 200 содержит сохранённое значение. Допускаются положительные конечные числа, включая дробные. Ошибка валидации возвращает HTTP 400.

Первоначально применяется Telemetry:LimitA. Изменённый лимит хранится в PostgreSQL по device_id. Для первой загрузки настроек и записи требуется доступная база. Следующий GET /api/state рассчитывает нагрузку с сохранённым лимитом даже без нового пакета. Для свежего измерения 8 А при лимите 10 А ответ содержит loadPercent = 80 и reserveA = 2.
