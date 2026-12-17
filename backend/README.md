# PowerLimit — backend

ASP.NET Core Web API (.NET 10), логирование — Serilog, документация API — OpenAPI + Swagger UI.

## Структура

```
src/PowerLimit.Api      — Web API
tests/PowerLimit.Tests  — автотесты (xUnit + WebApplicationFactory)
```

## Запуск

Поднимите PostgreSQL и MQTT-брокер из каталога backend командой `docker compose -f compose.mqtt.yaml up -d`. Для внешней базы задайте `ConnectionStrings__Postgres`. [Схема и проверка хранения](docs/storage.md).


```bash
dotnet run --project src/PowerLimit.Api --launch-profile http
```

| Адрес | Что это |
|---|---|
| http://localhost:5258/health | Общий healthcheck (все проверки, JSON) |
| http://localhost:5258/health/live | Liveness — процесс жив |
| http://localhost:5258/api/info | Имя, версия, окружение, время сервера |
| http://localhost:5258/swagger | Swagger UI (только Development) |

## Тесты

```bash
dotnet test
```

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
