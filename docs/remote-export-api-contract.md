# Контракт API удалённого экспорта NBIM (W1 ↔ P2 ↔ A1)

Версия контракта: **1.1**. Сервер по умолчанию: **`https://nbim.pro`**, базовый префикс: `/api/v1`.
Формат: `application/json; charset=utf-8`, поля в `camelCase`.

## Вход в личный кабинет и верификация

1. Вход в приложении выполняется только через системный браузер на **`https://nbim.pro`** (PKCE S256).
2. Для возврата в приложение используется локальный callback `http://127.0.0.1:<port>/nbim-auth/` (RFC 8252). Приложение проверяет `state`, обменивает `code` + `code_verifier` на токены (`grantType = "authorization_code"`) и загружает профиль **`GET /api/v1/me`**:
   ```json
   {
     "id": "u-123",
     "firstName": "Игорь",
     "lastName": "Самбист",
     "email": "igor@nbim.pro",
     "isVerified": true,
     "avatarUrl": "https://nbim.pro/avatars/u-123.png"
   }
   ```
3. Профиль в приложении всегда соответствует профилю в браузере. Токены и профиль хранятся локально в зашифрованном виде (DPAPI).
4. **Привязка устройства для удалённого доступа разрешена только после верификации аккаунта** (`isVerified == true`). Сервер обязан повторно проверять верификацию при выдаче токена устройства и создании задания.

## Принципы безопасности

1. **Обмен инициирует ПК.** Windows-клиент (NPlugin Manager) сам выполняет исходящие HTTPS-запросы (`heartbeat`, `poll`, `ack`, `progress`, `complete`). Входящих подключений к ПК нет.
2. **Закрытый список действий.** Единственная поддерживаемая удалённая команда — `model.export` по опубликованному шаблону. Произвольные команды, аргументы и пути не принимаются.
3. **Локальные пути остаются на ПК.** В каталоге и результатах, передаваемых на сервер/Android, поля `path` и `outputDir` всегда пустые. Пути разрешаются только из локального `catalog.json` на ПК.
4. **Авторизация на сервере.** Каждый запрос проверяет право пользователя на устройство (`deviceId`) и задание (`jobId`). Токен устройства можно отозвать (`revoke`).
5. **Версия шаблона обязательна.** Задание с `templateVersion`, отличной от опубликованной на ПК, отклоняется с кодом `TemplateVersionMismatch`.
6. **Идемпотентность.** Создание задания требует заголовок `Idempotency-Key`. Повторная доставка с тем же ключом или `jobId` возвращает существующее задание и не запускает экспорт повторно.

## Аутентификация нативных клиентов (PKCE + привязка ПК)

1. ПК генерирует `code_verifier`, `code_challenge` (SHA-256, Base64URL) и открывает системный браузер:
   `GET {apiBaseUrl}/auth/native?client_id=nbim-windows&response_type=code&code_challenge=…&code_challenge_method=S256&state=…&redirect_uri=nbim://auth`
2. ПК генерирует одноразовый код привязки `XXXX-XXXX` (TTL 5 минут) и показывает его пользователю / QR `nbim://pair?code=…&device=…&machine=…`.
3. Пользователь входит на сайте (Google или email-код из W1) и вводит код привязки в кабинете.
4. ПК обменивает код и `code_verifier` на токены устройства:

### `POST /api/v1/auth/device/token`
```json
{
  "grantType": "pairing_code",
  "code": "7K4P-9Q2M",
  "deviceId": "9f1c2a…",
  "codeVerifier": "dBjftJeZ4CVP-mB92K27bP56…",
  "machineName": "BIM-PC-01",
  "revitVersions": ["2022", "2024", "2025"]
}
```
**200 OK**
```json
{
  "deviceId": "9f1c2a…",
  "accessToken": "eyJhbGciOi…",
  "refreshToken": "d8f7…",
  "expiresAtUtc": "2026-12-16T12:00:00Z"
}
```

### `DELETE /api/v1/devices/{deviceId}` (или `POST /api/v1/devices/{deviceId}/revoke`)
Отзыв доступа устройства. После отзыва `heartbeat` и `poll` возвращают `401 device_revoked`, ПК удаляет локальные токены.

## Каталог разрешённых шаблонов

### `PUT /api/v1/devices/{deviceId}/catalog`
```json
{
  "deviceId": "9f1c2a…",
  "publishedAtUtc": "2026-12-15T12:00:00Z",
  "templates": [
    {
      "templateId": "a1b2c3",
      "templateVersion": 1,
      "name": "ЖК Лисино — комплект",
      "revitVersion": "2024",
      "allowedFormats": ["RvtDetached", "RvtAudit", "NWC", "IFC"],
      "allowedModelIds": ["e3b0c44298fc1c14"],
      "outputDir": ""
    }
  ],
  "models": [
    { "modelId": "e3b0c44298fc1c14", "displayName": "Корпус1_АР.rvt", "path": "" }
  ]
}
```

### `GET /api/v1/devices`
**200 OK**
```json
[
  {
    "deviceId": "9f1c2a…",
    "machineName": "BIM-PC-01",
    "status": "Online",
    "pluginVersion": "0.16.0",
    "revitVersions": ["2022", "2024"],
    "lastSeenUtc": "2026-12-15T12:01:00Z"
  }
]
```

## Задания на экспорт

### `POST /api/v1/jobs`
Заголовок: `Idempotency-Key: 5f8d239c-d00a-491b-b0a4-e0476400b228`

```json
{
  "jobId": "b27f1c9e…",
  "idempotencyKey": "5f8d239c-d00a-491b-b0a4-e0476400b228",
  "deviceId": "9f1c2a…",
  "templateId": "a1b2c3",
  "templateVersion": 1,
  "modelIds": ["e3b0c44298fc1c14"],
  "formats": ["NWC", "IFC"],
  "createdAtUtc": "2026-12-15T12:02:00Z",
  "expiresAtUtc": "2026-12-15T12:17:00Z"
}
```
**202 Accepted** (или **200 OK** с `"isDuplicate": true` при повторе)
```json
{
  "jobId": "b27f1c9e…",
  "state": "Queued",
  "expiresAtUtc": "2026-12-15T12:17:00Z",
  "isDuplicate": false
}
```

### `GET /api/v1/devices/{deviceId}/jobs/next`
Опрос ПК. **204 No Content**, если очередь пуста, иначе **200 OK** с телом задания.

### `POST /api/v1/jobs/{jobId}/ack`
ПК подтверждает принятие задания в работу.

### `POST /api/v1/jobs/{jobId}/progress`
```json
{
  "state": "Running",
  "item": {
    "modelId": "e3b0c44298fc1c14",
    "format": "NWC",
    "outcome": "Succeeded",
    "errorCode": "None",
    "errorMessage": "Экспортировано видов: 1",
    "outputFiles": ["Корпус1_АР.nwc"],
    "durationMs": 4210
  }
}
```

### `POST /api/v1/jobs/{jobId}/complete`
```json
{
  "jobId": "b27f1c9e…",
  "templateId": "a1b2c3",
  "templateVersion": 1,
  "status": "PartiallySucceeded",
  "totalCount": 2,
  "succeededCount": 1,
  "failedCount": 1,
  "items": [
    {
      "modelId": "e3b0c44298fc1c14",
      "format": "NWC",
      "outcome": "Succeeded",
      "errorCode": "None",
      "outputFiles": ["Корпус1_АР.nwc"]
    },
    {
      "modelId": "e3b0c44298fc1c14",
      "format": "IFC",
      "outcome": "Failed",
      "errorCode": "ViewNotFound",
      "errorMessage": "3D-вид не найден"
    }
  ]
}
```

### `GET /api/v1/jobs/{jobId}` и `GET /api/v1/devices/{deviceId}/jobs?limit=50`
Статус задания и история запусков для веб-кабинета и Android.

## Машина состояний задания

`Queued` → `Acknowledged` → `StartingRevit` → `Running` → терминальное состояние:
- `Succeeded` — все позиции успешны;
- `PartiallySucceeded` — часть позиций успешна, часть завершилась ошибкой/пропуском;
- `Failed` — ни одна позиция не выполнена;
- `Canceled` — отменено пользователем;
- `Expired` — `expiresAtUtc` наступил до начала выполнения (ПК не запускает просроченное задание);
- `Interrupted` — Windows-клиент или Revit перезапустился во время выполнения. Автоматически не перезапускается, чтобы не перезаписать результат неожиданно; уже записанные файлы (атомарная замена через `.nplugin-export-*`) сохраняются. Для повтора создаётся новое задание с новым `jobId`.

## Коды ошибок (`errorCode`)

| Код | Когда возникает |
|---|---|
| `FileNotFound` | Исходный `.rvt` недоступен или удалён |
| `OutputPathUnavailable` | Нет прав на запись или папка вывода недоступна/заблокирована |
| `InvalidFormat` | Неизвестный или неразрешённый формат |
| `ViewNotFound` | Указанный 3D-вид отсутствует в модели |
| `RevitBusy` | Revit запущен, но занят модальным диалогом или мост не отвечает |
| `RevitUnavailable` | Нет интерактивной сессии для запуска закрытого Revit или Revit не установлен |
| `StartupTimeout` | Revit не поднял мост за 120 с (стартовый диалог / зависание запуска) |
| `TemplateVersionMismatch` | Версия шаблона на ПК новее/старше запрошенной |
| `UnauthorizedModel` | Модель или шаблон не опубликованы в каталоге ПК |
| `JobExpired` | Истёк срок ожидания задания |
| `Canceled` | Отмена выполнения |
| `ExportFailed` | Прочая ошибка экспортера |

## Примеры ошибок API

```json
{ "error": "template_version_mismatch", "message": "Published templateVersion is 2, requested 1." }
```
```json
{ "error": "device_revoked", "message": "Device token has been revoked." }
```
```json
{ "error": "job_expired", "message": "expiresAtUtc is in the past." }
```
