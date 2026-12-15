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

## Непроверенные ограничения и открытые вопросы

> Интеграция **не считается проверенной end-to-end**. Backend не публиковался и не изменялся.

1. **Официальные контракты не приложены:** `shared-catalog.schema.json`, `shared-catalog.example.json`, `openapi.yaml` и `backend-requirements.md` в сообщении отсутствовали. Файлы в `contracts/` — черновик v1.0 по полям промпта; перед стендовой проверкой их необходимо сверить с официальными файлами владельца (включая точный error envelope, формат `If-Match`, endpoint состояния revision и правила подписи сборки).
2. **Стендовые проверки (не выполнялись):**
   - реальный сценарий «ПК экспортирует каталог → сайт показывает проект → задание возвращается на то же устройство» на тестовом сервере;
   - два разных аккаунта (изоляция владельцев устройств, чужой `device_id`, отзыв токена на сайте);
   - отзыв устройства и повторно использованный binding code на реальном backend;
   - целевые версии Revit 2022–2026 на реальных моделях (безопасное открытие закрытой модели через Revit API, `MODEL_NOT_AVAILABLE`, timeout зависшего задания).
3. **Открытые вопросы по P2/A1 и пресетам:**
   - Какой набор токенов `export_preset.name_template` считается обязательным стандартом NBIM (сейчас поддерживаются все параметры `ProjectInfo` + `{Модель}`)?
   - Нужен ли UI редактирования `export_preset` в окне экспорта или пресеты задаются администратором в JSON-шаблоне?
   - Какой сценарий открытия закрытой модели считается безопасным: открытие по локальному пути из каталога в фоне с `DetachAndPreserveWorksets` или только уже открытая модель (`MODEL_NOT_AVAILABLE`)?
   - Как Android (A1) получает `catalog_revision` и согласует `retry_of` при повторе задания?
