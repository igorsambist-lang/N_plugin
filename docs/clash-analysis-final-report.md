# N Plugin Clash Analysis — итоговый отчёт

Дата: 24.12.2026. Основа рабочего дерева: `5ac98c9` (`v0.18.12`). Подробная архитектура, карта файлов, инструкции и журнал проверок: [clash-analysis.md](clash-analysis.md).

## 1. Реализованный объём

- Отдельная задача «Анализ коллизий» поверх успешного RunId этапа 1 с сохранением исходной матрицы, исключений, групп и XML.
- Нормализация результатов, правила Classification/Severity/Disposition, PriorityPolicy, HardLock для КР/защищённых категорий и подтверждённых самотёчных систем.
- Аналитический граф, DBSCAN, повторные записи, стабильные identity и раздельные режимы `VerifiedSnapshot`, `NativeInstanceGuid`, `NativePathOnly`, `Incomplete`.
- Координаторское согласование, revisions, optimistic concurrency, append-only audit, одношаговые Undo/Redo, публикация отдельных Approved исключений через Manage.
- Read-only Revit sidecar: коннекторы, сечения, Routing Preferences, проектные Primary Size/углы, КМС, расход, температура, шероховатость и baseline критического пути.
- Виртуальные Move, dogleg и A*, групповая совместимость, OpeningRequest без создания отверстия и без изменения RVT.
- Локальная аэродинамическая Δp поворотов, трение добавленной длины и приблизительный сценарий `baseline Revit + Δp`; полный системный расчёт остаётся отдельной проверкой.
- JSON/JSONL, HTML, XLSX и BCF 2.1; linked records/result-index, постраничный Desktop, Shadow ML и ограниченный NAgent contract.
- Воспроизводимые acceptance, publication, identity audit и p50/p95 benchmark scripts.

## 2. Подтверждённые проверки

- **538/538 автоматических тестов**, 0 отказов.
- Debug и Release собраны для всего решения.
- **11/11 шагов acceptance**: `succeeded=true`, `manageVerified=true`, `publicationVerified=true`, `bcfVerified=true`.
- Manage 2025 на Autodesk MEP/Structure: 1298 коллизий, NWF reopen/update успешны.
- Identity audit: 2596/2596 сторон имеют ModelId и primitive path, модели MEP/STRUCTURE, `fakeEmptyStringHash=0`. В этих NWC Revit UniqueId отсутствует, поэтому стороны остаются `NativePathOnly`.
- Approved на копии NWF: два результата синхронизированы после повторного открытия, повтор идемпотентен, конфликтный пакет отклонён атомарно, исходные NWF/NWC не изменились.
- WPF 1k/50k и редактор PriorityPolicy завершены с проверкой exit code, JSON-инвариантов и PNG.
- Synthetic BCF проверен официальными XSD. BCF-компонент без identity пропускается, число пропусков записывается в `ComponentsWithoutIdentity`.
- Повторяемый benchmark, 3 итерации: pipeline 50k p50/p95 — 61,031/61,199 с; WPF 50k load p50/p95 — 13,144/13,321 с. Это synthetic-замеры без SLA.

Артефакты локального запуска:

- `dist/clash-analysis-acceptance/acceptance.json`
- `dist/clash-analysis-acceptance/manage/identity-audit.json`
- `dist/clash-analysis-acceptance/manage/publication/publication-result.json`
- `dist/clash-analysis-benchmark/benchmark.json`

## 3. Независимая проверка и выявленные ограничения

Независимая проверка 23.12.2026 подтвердила работу Core/Reporting/ML, отчётов, WPF и Manage. На реальных NWC «Донская» получены 511 результатов и отчёты, но инженерная корректность классификации не подтверждалась.

До пилота остаются:

- **P0 mesh:** на «Донской» извлечение дало 0 SolidMesh, 511/511 несопоставленных коллизий и 0 кандидатов. Требуются релевантная окрестность, проверка трансформаций, разумные лимиты и отдельный показатель пригодного покрытия.
- Повторная проверка identity/BCF на исходной тройке «Донская», изменённой геометрии, перестановке ссылок и стороннем BCF-viewer.
- Оптимизация повторных обходов Manage, прогресс/отмена внутри нативных циклов и кэш SHA-256/разрешения связей в Revit sidecar.
- Интерактивные RenderPlugin/picking/камера, реальный Revit sidecar и пилот координатора с массовой публикацией через Desktop UI.
- UI-локализация технических состояний, prerequisites кнопок и проверка 125/150% DPI.
- Перенос изменений на актуальную ветку релиза 0.18.17 с разрешением конфликта `ClashService.cs` и общей регрессией.

Текущий результат допустим как экспериментальный read-only/diagnostic контур. Автоматическое исполнение RVT, автоматический Approved и production ML не активируются.

## 4. Запуск и воспроизведение

```powershell
# Полный регресс с реальным Manage, публикацией и BCF XSD
powershell.exe -NoProfile -ExecutionPolicy Bypass -File tools/clash-analysis-acceptance.ps1 -BcfSchemaDirectory <absolute-schema-directory> -IncludePublication

# Повторяемый benchmark
powershell.exe -NoProfile -ExecutionPolicy Bypass -File tools/clash-analysis-benchmark.ps1 -Iterations 3
```

Для геометрических проверок нужен Manage 2025 и доступный исходный RunId. Revit sidecar экспортируется read-only из «Пересечений». Feature flag по умолчанию включён; `NPLUGIN_CLASH_ANALYSIS=0` отключает модуль.

## 5. Зависимости

Используются существующие .NET/WPF, Autodesk Manage 2025 SDK и Revit 2022–2026 SDK. Дополнительно зафиксированы Microsoft.ML 3.0.1, Microsoft.ML.LightGbm 3.0.1 и существующий ClosedXML 0.104.2. Подробности и лицензии: [clash-analysis.md](clash-analysis.md).
