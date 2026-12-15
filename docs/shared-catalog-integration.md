# Интеграция общего каталога ПК ↔ сайт (desktop-plugin-prompt)

## Что реализовано в клиенте (N Plugin 0.17.0)

1. **Единый расчёт `display_name` (`NPlugin.Core/Catalog/ExportPreset.cs`)**
   - `ProjectDisplayNameService.Resolve(preset, snapshot)` использует существующий движок `FileNameTemplate.Render` и параметры `ProjectInfo` модели (`{Организация}`, `{Проект}`, `{Номер}`, `{Стадия}`, `{Модель}` и др.).
   - Вызывается из локального экспорта (`ModelExportService`), `ModelJsonExporter` и построителя каталога (`RemoteExportViewModel.SaveCatalogAsync`). Алгоритм именования не дублируется.
2. **Манифест `SharedCatalogManifest` (`schema_version: "1.0"`)**
   - Поля: `schema_version`, `device_id`, `revision` (монотонный `long`), `exported_at`, `plugin_version`, `plugin_build_hash`, `projects[]` (`id`, `display_name`, `model_guid`, `revit_version`, `export_preset{id,version,name_template}`), `job_templates[]` (`id`, `version`, `name`, `description`, `arguments_schema`, `timeout_seconds`, `enabled`).
   - `SharedCatalogBuilder.Validate` отклоняет чужой `device_id`, неподдерживаемую версию схемы, дубли ID проектов, пути и секреты.
   - Манифест **не содержит** геометрии, содержимого файлов, абсолютных путей, логинов и токенов.
3. **Единые типы заданий и закрытый allowlist (`JobTemplateRegistry`)**
   - `model.export` v1 и `model.export.json` v1 с JSON Schema аргументов (`additionalProperties: false`).
   - Сопоставление `template_id → executor` задано только в коде (`ModelExportExecutor`, `ModelExportJsonExecutor`); манифест не добавляет исполняемый код.
   - `model.export.json` использует `ModelJsonExporter` и тот же `ProjectDisplayNameService`, что и обычный экспорт.
4. **Валидация заданий (`JobRequestValidator`) и error envelope**
   - Разрешены только поля: `job_id`, `idempotency_key`, `device_id`, `catalog_revision`, `project_id`, `model_guid`, `template_id`, `template_version`, `arguments`, `retry_of`, `expires_at`.
   - Поля `command`, `path`, `executable`, `shell` и любые неизвестные поля отклоняются (`VALIDATION_FAILED`).
   - Проверяются `device_id` (`DEVICE_MISMATCH`), `catalog_revision` (`CATALOG_REVISION_MISMATCH`, `retryable: true`), `project_id`/`model_guid`, версия шаблона, типы/обязательность/`enum`/границы аргументов, запрет путей и `.exe`/`.bat`/`.ps1`/`.rvt` в строковых аргументах.
   - Формат ошибки: `{"error":{"code":"...","message":"...","retryable":false}}`.
5. **Выгрузка каталога (`CatalogSyncService`)**
   - `PUT /api/device/catalog` с `Authorization: Bearer <deviceToken>` и `If-Match: "<revision>"`.
   - При `409 CATALOG_CONFLICT` читает `GET /api/device/catalog/state`, пересобирает манифест с `revision = max(local, server) + 1` и повторяет отправку (не затирая более новую revision).
   - При сетевом сбое / 429 / 5xx — экспоненциальная задержка с jitter (до 5 попыток), затем сохранение **только последнего** невыгруженного снимка в DPAPI (`pending-catalog.dat`).
   - При `401/403` удалённые операции останавливаются (`RequiresRepairing = true`), polling не возобновляется до повторной привязки. Токены и коды в журнал не пишутся.

## Команды сборки и тестов

```powershell
dotnet build NPlugin.sln -c Release
dotnet test tests/NPlugin.Core.Tests/NPlugin.Core.Tests.csproj -c Release
powershell -NoProfile -ExecutionPolicy Bypass -File build\pack.ps1 -Version 0.17.0 -ReleaseNotes "Shared catalog v1.0"
powershell -NoProfile -ExecutionPolicy Bypass -File install\install.ps1 -SkipLaunch
```

## Выпуск подписанной сборки, обновление каталога и откат

1. **Сборка и хеш:** `build\pack.ps1` собирает Release, формирует ZIP-пакеты Revit 2022–2026 и `dist\server\manifest.json` с SHA-256 каждого пакета и файла. Хеш сборки для `plugin_build_hash` вычисляется из SHA-256 установленной `NPlugin.dll`.
2. **Подпись:** приватный ключ в клиент не встраивается. Подпись Authenticode (`signtool sign /fd SHA256 /tr http://timestamp.digicert.com`) и публикация релиза выполняются в CI или на доверенной машине владельца после ревью.
3. **Обновление каталога:** после привязки устройства ПК выгружает манифест через `PUT /api/device/catalog` с `If-Match`. При `409` клиент перечитывает серверную revision и отправляет новую revision, не смешивая проекты и шаблоны разных revision.
4. **Откат клиента:** предыдущий релиз доступен в GitHub Releases; NPlugin Manager хранит резервные копии каталогов плагина (`plugin\<версия>.bak-*`) и восстанавливает их при сбое обновления. Откат backend выполняется владельцем сайта отдельно.

## Open-source клиент и адрес сервера (реализовано в 0.17.1, 15.12.2026)

1. **Публичный адрес `https://nbim.pro` в open-source коде допустим и не является уязвимостью.** Скрытие домена не защищает сервер (он виден в браузере и сетевых запросах). В репозитории нет секретов (`client_secret`, приватных ключей, паролей); публичный OAuth `client_id = "nbim-windows"` для PKCE секретом не является.
2. **Официальный сервер по умолчанию + настраиваемый endpoint (реализовано):**
   - `AccountSession.DefaultApiBaseUrl = "https://nbim.pro"` — значение по умолчанию.
   - Поле «Адрес сервера NBIM» добавлено в раздел «Личный кабинет» NPlugin Manager и сохраняется в `%LocalAppData%\NPlugin\manager-settings.json` (`ManagerSettings.ApiBaseUrl`). Можно указать тестовый стенд или собственный сервер без пересборки кода.
3. **Защита на клиенте (реализовано):**
   - `NPlugin.Core/Remote/ApiEndpointValidator.cs` нормализует URL и требует HTTPS для всех внешних адресов (HTTP разрешён только для `localhost`, `127.0.0.1`, `[::1]`); отклоняет `user:pass@host`, query и fragment в базовом URL.
   - `NlibLoginWindow` использует настроенный `ApiBaseUrl` и проверяет всплывающие окна строго по `Uri.Host` (`ApiEndpointValidator.IsTrustedAuthPopup`), исключая обход через `nbim.pro.evil.com`. Сырой ответ сервера больше не пишется в журнал.
   - `AccountSessionService.ApplyAuthHeader` прикрепляет Bearer-токен или сессионную cookie только к запросам на тот же сервер и только по HTTPS (кроме loopback).
   - Токены и отложенный снимок каталога хранятся только в DPAPI; при `401/403` удалённые операции останавливаются.
4. **Основная защита — на сервере `nbim.pro`:** промпт для серверного исполнителя (Kimi на сервере) подготовлен в [docs/server-security-prompt.md](server-security-prompt.md) (копия `W8-server-security-hardening.md` в папке `prompts` проекта NBIM): проверка владельца `device_id`, верификация аккаунта, allowlist шаблонов, атомарный `If-Match`, хеширование и одноразовость кодов привязки, rate limit, отзыв токенов и аудит без секретов.
5. **Лицензия (реализовано):** код распространяется под лицензией [MIT](../LICENSE); права на название/логотип NBIM, ключи подписи и официальный сервер `nbim.pro` закреплены отдельно в `README.md`.

## Непроверенные ограничения и открытые вопросы

> Интеграция **не считается проверенной end-to-end**. Backend не публиковался и не изменялся.

1. **Официальные контракты не приложены:** `shared-catalog.schema.json`, `shared-catalog.example.json`, `openapi.yaml` и `backend-requirements.md` в сообщении отсутствовали. Файлы в `contracts/` — черновик v1.0 по полям промпта; перед стендовой проверкой их необходимо сверить с официальными файлами владельца (включая точный error envelope, формат `If-Match`, endpoint состояния revision и правила подписи сборки).
2. **Стендовые проверки (не выполнялись):**
   - реальный сценарий «ПК экспортирует каталог → сайт показывает проект → задание возвращается на то же устройство» на тестовом сервере;
   - два разных аккаунта (изоляция владельцев устройств, чужой `device_id`, отзыв токена на сайте);
   - отзыв устройства и повторно использованный binding code на реальном backend;
   - целевые версии Revit 2022–2026 на реальных моделях (безопасное открытие закрытой модели через Revit API, `MODEL_NOT_AVAILABLE`, timeout зависшего задания).
3. **Открытые вопросы по P2/A1 и пресетам — ОТЛОЖЕНО владельцем (15.12.2026):**
   > Решение владельца: «Пока не знаю, предложи свои варианты. Как будет приложение формироваться — доуточним этот вопрос». Ниже зафиксированы предложенные варианты, чтобы вернуться к ним при проектировании Android (A1) и стендовой интеграции.

   - **P2/A1 — как Android получает `catalog_revision` и согласует `retry_of`:**
     - *Вариант 1 (рекомендуемый) — сервер является источником истины:* Android вызывает `GET /api/device/catalog` при открытии экрана устройства и получает последний принятый сервером манифест вместе с `revision`. При создании задания Android передаёт именно эту прочитанную `catalog_revision` (вместе со своим `Idempotency-Key`). Если ПК за это время успел опубликовать более новую revision, задание отклоняется с `CATALOG_REVISION_MISMATCH` (`retryable: true`), после чего сервер/приложение перечитывает каталог и повторяет запрос с новой revision.
     - *Вариант 2 — сервер подставляет revision сам:* Android вызывает `POST /api/jobs` без `catalog_revision`; сервер подставляет текущую `device.current_revision`. Меньше гонок и проще клиент, но при устаревшем кэше списка проектов на телефоне ПК вернёт `PROJECT_NOT_FOUND` / `TEMPLATE_NOT_FOUND`, и UI должен будет предложить обновить каталог.
     - *Повтор задания (`retry_of`) в обоих вариантах:* Android вызывает `POST /api/jobs/{jobId}/retry` с новым `Idempotency-Key`. Сервер создаёт **новый** `job_id`, копирует `device_id`, `project_id`, `template_id`, `arguments` из старого задания, проставляет `retry_of = <старый job_id>`, подставляет **актуальную** `catalog_revision` и новый `expires_at`. Старый результат не перезаписывается; повторная доставка того же `job_id` на ПК отсекается существующим кэшем идемпотентности.
   - **Пресеты именования (`export_preset`):**
     - **ПОДТВЕРЖДЕНО владельцем (15.12.2026):** нужен **UI редактирования/выбора `export_preset` в окне экспорта** (не только JSON администратора). Как и в Future BIM, тяжёлая работа (расчёт имён, применение пресета, сам экспорт) должна выполняться **в фоне**, не блокируя интерфейс Revit/менеджера.
     - **ПОДТВЕРЖДЕНО владельцем (15.12.2026):** использовать **полный пресет, который учитывается в пути к модели в плагине экспорта** (единый пресет для локального экспорта, удалённых заданий и каталога сайта, без отдельного сокращённого стандарта для сайта).
     - Что входит в полный пресет сейчас: базовая папка выгрузки `ModelExportProjectSettings.OutputDir` + шаблон имени `ExportPreset.NameTemplate` (`{Организация}_{Проект}_{Стадия}_{Модель}` по умолчанию). Токены — `{Модель}` (имя `.rvt` без расширения) и любые параметры `ProjectInfo` модели (`Организация`, `Имя проекта`, `Номер проекта`, `Наименование здания`, `Наименование заказчика`, `Адрес проекта`, `Стадия` и др.).
     - Что нужно доработать для полноценного пресета пути:
       1. Перенести `OutputDir` (или шаблон относительных подпапок) в `ExportPreset`, чтобы пресет описывал весь путь выгрузки, а не только имя файла.
       2. Разделить санитизацию сегментов пути и имени файла: сейчас `FileNameTemplate.Sanitize` заменяет `\` и `/` на `_`, поэтому подпапки из шаблона (`{Организация}\{Проект}\{Модель}`) не создаются. Нужна санитизация каждого сегмента отдельно с запретом `..` и выхода за `OutputDir`.
       3. Сопоставлять встроенные параметры `ProjectInfo` независимо от языка Revit (`BuiltInParameter.PROJECT_NAME`, `PROJECT_NUMBER`, `CLIENT_NAME`, `PROJECT_ADDRESS`, `BUILDING_NAME`), чтобы пресет работал и в русском, и в английском Revit.
       4. Пути `RSN://<revit-server>/...` остаются только на ПК (в манифест сайта не попадают); в каталог передаётся только рассчитанное `display_name` и относительный/очищенный путь без имени сервера и пользовательских папок.
     - Техническая заметка: Revit API однопоточен, поэтому «фон» внутри открытого Revit делается через пошаговую очередь `ExternalEvent` с отзывчивым окном прогресса, а полностью независимый фон — через отдельный процесс Revit (как в `RevitBridgeClient.EnsureRevitReadyAsync`).
   - **Целевые Revit и правила открытия закрытой модели (уточнение для владельца):**
     - **Что уже есть в коде:** `RevitBridgeClient.EnsureRevitReadyAsync` (`src/NPlugin.Core/Remote/RevitBridgeProtocol.cs:169`) сам запускает `Revit.exe` нужной версии в интерактивной сессии (таймаут 120 с → `StartupTimeout`; из сессии 0 без входа пользователя → `RevitUnavailable`). `ModelExportService.OpenDocument` (`src/NPlugin.Revit.Shared/Services/ModelExportService.cs:616`) открывает закрытую модель с `DetachFromCentralOption.DetachAndPreserveWorksets`, `AllowOpeningLocalByWrongUser = true`, экспортирует и закрывает **без сохранения** (`Close(false)`), не меняя исходный `.rvt` и не оставляя блокировок на Revit Server.
     - **Что нужно решить владельцу:** разрешить ли удалённому заданию с сайта/Android **автоматически** открывать закрытую модель в фоне (без диалогов на ПК), или по умолчанию требовать подтверждение на ПК / уже открытую модель (`MODEL_NOT_AVAILABLE`). Рекомендуемый компромисс: глобальный переключатель в NPlugin Manager «Разрешить фоновое открытие закрытых моделей» + флаг согласия на уровне проекта в каталоге.
   - **Форматы выгрузки (включая копию для заказчика):**
     - **ПОДТВЕРЖДЕНО владельцем (15.12.2026):** обязательна возможность как запускать выгрузку **отдельных форматов** (NWC, IFC, JSON, RVT), так и **выгрузку модели для заказчика в отсоединённом формате**.
     - В коде уже поддерживается (`ModelExportFormats` / `ModelExportService.SaveRvt`): `RvtDetached` — отсоединённая копия `.rvt` (`SaveAsCentral = false`, `ClearTransmitted = true`, `Compact = true` + отключение Revit-связей `UnloadRevitLinks`, чтобы заказчик не получил ссылки на ваш сервер); `RvtAudit` — отсоединённая копия + отчёт проверки `_проверка.xlsx`; `RvtCleanup` — удаление неиспользуемых видов/семейств перед сохранением; `RvtPackage` — модель вместе со связями; `NWC`, `IFC`, `model.export.json`. Несколько форматов можно запускать одним заданием (`formats: [...]`).
