# Анализ коллизий (Clash Analysis), этап 2

Статус: реализованы **E2.1–E2.2, E2.3a/b/d, основной контур E2.4, E2.5 Shadow baseline, Severity и calibration, а также технический контур E2.6** в существующем N Plugin Manager: read-only анализ, rule-only классификация, аналитические группы, согласование, публикация исключений, mesh-снимок окрестности и ограниченный виртуальный Move. Добавлены read-only Revit sidecar с Routing Preferences, безопасный контракт предложений NAgent и интерактивная Desktop схема. Схематический RenderPlugin добавлен, но его интерактивный рендер пока не подтверждён.

## 1. ADR и границы решения

### ADR-1: использовать существующий контур координации

Новый модуль размещён в `NPlugin.Core/ClashAnalysis` и `NPlugin.Manager`, без второго хранилища объектов, очереди, шаблонов или истории. Источником остаются `CoordinationTask`, `ClashRunSnapshot`, `RunHistoryStore`, `HeavyWorkQueue` и `NavisworksProcessAdapter`.

Переносимое ядро остаётся `netstandard2.0`; Desktop — WPF `net8.0-windows`; адаптер Manage 2025 — `net48`. Объекты Autodesk за границу адаптера не передаются.

### ADR-2: пять разных сущностей

- `ClashRecord` — неизменяемый исходный результат и нормализованный контекст.
- `ClashAssessment` — независимые `Classification`, `Severity`, `Disposition`, признаки и доказательства.
- `PriorityPolicyResolver` — мобильность и запреты, а не срочность.
- `SolutionCandidate` — виртуальная геометрия с отдельной валидацией и `EligibleForExecutionHandoff`.
- `CoordinatorReview` — решение человека, ревизия, основание и синхронизация.

`Confirmed`, `ActionPlanned`, `Approved` и `VerifiedResolved` имеют разные значения. В этом срезе нет физического исполнения и нет автоматического `VerifiedResolved`.

### ADR-3: правила доступны без ML

`ClashRuleEngine` работает при нулевом датасете. `MlModelVersion` и `CalibratedConfidence` равны `null`; UI показывает «Правила · ML не обучена». ML не назначает координаты и не участвует в публикации.

### ADR-4: безопасная публикация

Локальная авторизация исключения не меняет NWF. Публикация требует нового предпросмотра, актуального последнего полного RunId, рабочего `WorkingNWF`, SHA-256, ожидаемого нативного статуса и фиксированного списка ResultId. Адаптер проверяет всё до записи, создаёт `Previous.nwf`, сохраняет через API, повторно открывает NWF и перечитывает каждый результат.

## 2. Карта файлов

| Область | Файлы |
|---|---|
| DTO, статусы, профиль, кандидаты | `src/NPlugin.Core/ClashAnalysis/ClashAnalysisContracts.cs`, `ClashAnalysisRunContracts.cs` |
| Внешние точки интеграции | `IClashAnalysisServices.cs`, `NAgentSafety.cs`; production-интеграции NAgent/ML не подменяются фиктивными реализациями |
| Проверка RunId/NWF/NWC | `AnalysisInputValidator.cs`, `ClashAnalysisHash.cs` |
| Snapshot, единицы, идентичность | `ClashSnapshotNormalizer.cs`, `ClashIdentityMatcher.cs` |
| Правила и признаки | `ClashRuleEngine.cs`, `PriorityPolicyResolver.cs`, `ClashFeatureExtractor.cs` |
| Граф, повторы, DBSCAN | `AnalyticalGroupBuilder.cs` |
| Геометрия и кэш | `GeometryContracts.cs`, `GeometrySnapshotIndex.cs`, `GeometrySnapshotStore.cs`, `GeometrySnapshotMerger.cs` |
| Move и mesh-проверки | `MoveCandidateGenerator.cs`, `MeshIntersection.cs` (element grid + triangle BVH, SAT и clearance distance) |
| Dogleg и A* | `LocalRerouteCandidateGenerator.cs`, `GridRerouteCandidateGenerator.cs`, `CandidateMeshFactory.cs` |
| Групповая совместимость | `GroupCompatibilityPlanner.cs`, `GroupCompatibilityContracts.cs` |
| Отверстия | `OpeningRequestFactory.cs`; выдача `report/opening-requests.json` |
| Manage geometry/overlay | `AnalysisGeometryExtractor.cs`, `ClashPreviewRenderPlugin.cs`, `AnalysisPreviewProbe.cs` |
| Preview Desktop | `PreviewContracts.cs`, `Services/ClashPreviewService.cs`, `Views/ClashSchematicPreviewWindow.xaml(.cs)` |
| Revit sidecar и engineering checks | `RevitTopologyContracts.cs`, `RevitTopologyMerger.cs`, `RevitTopologySidecarWriter.cs`, `RoutingPreferenceEvaluator.cs`, `CandidateEngineeringValidator.cs` |
| ML, только net8.0 | `src/NPlugin.ClashAnalysis.ML/`: dataset/split, vectorizer, ML.NET training, metrics, registry, shadow inference |
| Согласование и публикация | `ClashReviewService.cs`, `ClashPublicationPlanner.cs` |
| История, отчёты и пейджинг | `ClashAnalysisStore.cs`, `ClashAnalysisReportWriter.cs`, `ClashAnalysisReportReader.cs` |
| XLSX/BCF, только net8.0 | `src/NPlugin.ClashAnalysis.Reporting/ClashAnalysisWorkbookWriter.cs`, `ClashAnalysisBcfWriter.cs` |
| Desktop-запуск и writeback | `src/NPlugin.Manager/Services/ClashAnalysisRunService.cs`, `ClashAnalysisPublicationService.cs` |
| UI | `ViewModels/ClashAnalysisViewModel.cs`, `Views/ClashAnalysisWindow.xaml`, `Views/PriorityPolicyEditorWindow.xaml(.cs)` |
| Существующая очередь | `CoordinationBackgroundWorker.cs`, kind `clash.analysis` |
| Существующий адаптер Manage | `NavisworksAdapterContracts.cs`, `ClashAutomationAddIn.cs` |
| Контракт | `contracts/clash-analysis.schema.json`, `contracts/clash-analysis.example.json` |
| Тесты | `tests/NPlugin.Core.Tests/ClashAnalysis*Tests.cs` |

## 3. Запуск и эксплуатация

1. Выполните существующую задачу «Поиск коллизий через Navisworks» и дождитесь полного RunId.
2. Откройте **Задачи → Анализ коллизий** для этой задачи.
3. Выберите конкретный RunId и профиль. Профиль можно экспортировать/импортировать как JSON. Перед импортом отображаются diff правил, число элементов, совпадения, примеры и неоднозначности; после подтверждения создаются следующие версии профиля/политики с автором и временем.
4. Нажмите **Запустить анализ**. `Begin` валидирует пакет и создаёт AnalysisRunId до дорогого извлечения; `Complete` сохраняет его же после вычислений. Отмена/ошибка геометрической фазы сохраняет Cancelled/Failed. Геометрия загружается при включённом MoveSearch, RerouteSearch или AStarSearch. Повтор создаёт новый AnalysisRunId, не меняя старый архив. Для последнего Cancelled/Failed кнопка **Возобновить** использует тот же AnalysisRunId после проверки manifest/NWF/NWC и policy.snapshot.json; изменённые входы требуют нового запуска. Стадия и процент отображаются в ProgressBar.
5. Для наследуемой цепочки включите **После успешного поиска**. Идемпотентный ключ содержит TaskId, исходный RunId и версию профиля цепочки.
6. Проверьте группы, класс, срочность, способ/блокер, доказательства и пропуски. Действия применяются к фиксированным ResultId и ожидаемым ревизиям.
7. Для исключения выберите `SuspectedFalsePositive` или `IntentionalAllowed`, заполните код причины, инженерный комментарий, доказательство и Scope. Нажмите **Согласовать исключение**.
8. **Опубликовать Approved…** показывает отдельный результат, текущий/целевой статус, путь и SHA-256. Только явное подтверждение вызывает Manage.
9. **Экспорт** формирует JSON, JSONL, HTML, `analysis.xlsx` и `analysis.bcf` (BCF 2.1). Активная выдача, полный master-архив и реестр согласованных исключений разделены. XLSX содержит листы «Сводка», «Активные», «Согласованные», «Кандидаты», «Отверстия», «Группы» и «Предупреждения» и обновляется после публикации.

Feature flag включён по умолчанию. Для отключения задайте `NPLUGIN_CLASH_ANALYSIS=0` (`false`/`off` также отключают). Старые задачи не требуют миграции: `RunAnalysisAfterSuccessfulRun` является необязательным JSON-полем со значением `false`.

Для writeback нужен установленный Manage 2025 и адаптер из дистрибутива. Исходные RVT не открываются и не редактируются этим модулем. Архивный NWF исходного RunId используется для чтения; запись идёт в проверенный рабочий NWF задачи.

## 4. Входы и актуальность

Полный режим проверяет:

- ProjectId, ClashTaskId, RunId и завершение исходного прогона;
- `IsComplete`, покрытие выполненных тестов и уникальность ResultId;
- неизменяемый `configuration.json`;
- существование и SHA-256 архивного NWF;
- точные NWC из снимка конфигурации и их SHA-256;
- принадлежность каждого результата исходному ProjectId/RunId.

Новый успешный RunId или изменение исходного manifest переводит анализ в `Stale`, решения — в `RecheckRequired`, публикация блокируется. Неполный пакет допускается только с `AllowIncompleteAnalysis=true`; такой AnalysisRunId явно неполный и не может авторизовать/публиковать исключения.

Один XML без проверяемого manifest, NWF и исходных NWC полным пакетом не считается. Последний доступный NWC не подставляется вместо использованного.

## 5. Идентичность, координаты и признаки

- Для Revit-пары используются ModelId, `LinkInstancePath` и UniqueId; ElementId остаётся контекстным полем. ModelId определяется первым компонентом проверенного `DocumentModels.CreateIndexPath`, а свойства — логическим `FindFirstObjectAncestor`, исходный primitive path сохраняется отдельно. Пустой ModelId не заменяется хешем пустой строки.
- `SourceQuality["identity"]` различает `VerifiedSnapshot`, `NativeInstanceGuid`, `NativePathOnly`, `Incomplete`. Path-only допускается для просмотра, получает `InsufficientData` и не используется для геометрических предложений или переноса между ревизиями; `Incomplete` получает `NeedsReview`.
- Между запусками сначала проверяются NativeGuid внутри стабильного TestId и точка, затем каноническая пара и точка с допуском в мм. Перенос разрешён только при ModelId и Revit UniqueId либо ненулевом StableItemGuid обеих сторон; path-only и неоднозначные совпадения отклоняются.
- Исходная точка хранится в метрах в `ClashResultRecord`; расчётная копия — в миллиметрах с `WorldCoordinateFrameId=NavisworksDocumentWorld`.
- Семантика `DistanceMeters` не выдумывается: она записана как `ClashDetectiveReportDistance_Unspecified`.
- `FeatureSnapshot` содержит schemaVersion, числовые/категориальные признаки и пропуски. Будущие Review/Resolution/VerifiedResolved не входят в признаки.

При отсутствии импортированного Revit sidecar топология остаётся неизвестной и кандидаты не получают Verified. После сопоставления sidecar коннекторы и endpoints могут быть подтверждены, но совместимость фитингов и профильные инженерные проверки остаются отдельными обязательными проверками.

## 6. Политика мобильности

Абсолютные правила релиза проверяются в коде до пользовательских правил:

- КР/КЖ/КМ и защищённые категории АР — `HardLock`;
- `IsGravityFlow=true` — `HardLock` независимо от размера другой стороны;
- неизвестные, противоречивые, pinned/hosted и неподтверждённые самотёчные признаки — `NoAutoProposal`;
- deny wins; затем учитываются специфичность, ранг и наружный размер.

Границы размеров в профиле являются настройками объекта, а не нормативами. Напорный участок с `IsGravityFlow=false` отделяется от самотёчного. Принадлежность к разделу ВК сама по себе не означает самотёк.

`AllowedOperations` применяется не только в редакторе: `PriorityPolicyResolver.Allows` фильтрует Move, Dogleg и A* до генерации геометрии. Пустой список сохраняет совместимость со старыми профилями; Move-only и Reroute-only проверены отдельными тестами.

`PriorityPolicyPreviewService` применяет настоящий resolver к уникальным StableKey обеих сторон. Preview содержит MatchCount и до пяти примеров на правило, Conditional/HardLock/NoAutoProposal, неоднозначные и неназначенные элементы. До импорта проверяются RuleId, дубликаты, отрицательные Rank/размеры и min>max; Conditional без AllowedOperations получает предупреждение. Diff показывает добавленные/удалённые/изменённые правила. Подтверждение увеличивает Profile.Version и PriorityPolicy.Version относительно обеих версий и записывает Author/ApprovedAtUtc. Старые AnalysisRunId не меняются; абсолютные HardLock проверяются кодом независимо от JSON.

`PriorityPolicyEditorWindow` добавляет графическое редактирование клона профиля: PolicyId, RuleId, название, Mobility, Rank, Enabled, ModelId, раздел, категория, система, дисциплина, min/max и AllowedOperations. Есть добавление/удаление и отмена. `ConfirmProfile` общий для JSON и редактора, поэтому preview обязателен в обоих путях. WPF probe: `NPlugin.Manager.exe --priority-policy-editor-probe <output.png>`; `dist/priority-policy-editor-probe.png` визуально проверен, включая PolicyId и таблицу правил.

Классификатор не объявляет результат ложным из-за AABB, малого размера, категории или отсутствия данных. `Duplicates` как тип теста не смешивается с `DuplicateReport` повторной записи.

## 7. Аналитические группы

Группы этапа 1 сохраняются в `SourceGroupIds` и `ClashResultRecord.GroupId`. Поверх них строятся:

- связи по общему элементу/сегменту;
- повторы одной канонической пары и точки с отдельным `DuplicateOfResultId`;
- DBSCAN с метрикой мм, пространственными ячейками, Eps/MinPts и совместимостью по типу теста, уровню, зоне и паре категорий;
- ограничение размера группы; превышение требует ручного разбиения.

Разные точки одной пары не объединяются только из-за общих элементов. Шум DBSCAN остаётся отдельной проблемой. Пять конфликтов одного воздуховода образуют одну зависимую группу, но совместный геометрический кандидат до проверки совместимости E2.4 не утверждается как общее решение.

## 7.1. E2.3: геометрия и Move

При `MoveSearch.Enabled=true` Desktop открывает архивный NWF в отдельном Automation-процессе и извлекает все leaf/instance, AABB и треугольники через `InwOaFragment3.GenerateSimplePrimitives`. `GetLocalToWorldMatrix()` применяется к каждому fragment; габарит mesh сравнивается с `ModelItem.BoundingBox()` для контроля единиц и трансформаций.

- Вершины дедуплицируются; JSON сериализуется потоково без большой промежуточной строки.
- Действуют лимиты на элемент и всю сборку (по умолчанию 250 000 / 1 000 000 треугольников). `MeshTruncated`, `MeshIncomplete`, `MeshBoundsMismatch` и `BoundingBoxOnly` не дают Verified.
- Кэш `Analysis/geometry-cache/<SnapshotId>.json` включает NWF SHA-256, версию extractor и оба лимита.
- Move поддерживает только явно помеченный прямой сегмент с осью проектной X/Y/Z. Проверяются все соседи из spatial index, не только исходная пара.
- SAT обнаруживает контакт/пересечение треугольников; для положительного clearance вычисляется расстояние между треугольниками.
- При одинаковом ранге оцениваются обе допустимые стороны. Сохраняются 1–3 различных варианта и представители различных причин отклонения.
- Неизвестные connectors, endpoints, источник оси, покрытие, дисциплинарные проверки и групповая совместимость исключают Verified. Отсутствие топологии обычно даёт Approximate; неполная геометрия на проверяемом маршруте — NeedsData.
- `EngineeringRisk` не заменяется нулём, а `Cost` отсутствует при неизвестных инженерных входных. Даже Verified становится eligible for execution handoff только после явного утверждения, полных Passed и совпадения source hash.

`ClashPreviewRenderPlugin` рисует исходный/предлагаемый bbox, centerline, стрелку и текстовый Δ. Это схема без picking и без имитации полупрозрачного тела. Preview содержит SHA-256 всех NWC и скрывается при другой сборке; закрытие окна удаляет слой своего владельца.

### Revit sidecar

В Revit → «Пересечения» кнопка **Sidecar топологии** сохраняет JSON для импортированного RunId. Используется существующий resolver вложенных связей; извлекаются LocationCurve, мировые endpoints, connectors и владельцы соединений, pinned/hosted, система, уклон, путь/размер/время/SHA-256 исходного RVT. Операция не создаёт Transaction.

Для MEPCurve дополнительно читаются `MEPCurveType.RoutingPreferenceManager`, `PreferredJunctionType` и правила групп Segments/Elbows/Junctions/Crosses/Transitions/Unions/MechanicalJoints/Caps. Для каждого правила сохраняются группа, MEPPartId, имя, описание и критерии. `GetCriterion` извлекает `PrimarySizeCriterion`, диапазоны All/None/Explicit и MinimumSize/MaximumSize с переводом из внутренних футов Revit в мм. Номинальный диаметр читается из `RBS_CURVE_DIAMETER_PARAM`; наружный размер с изоляцией для этого критерия не подставляется. `ProfileShape` определяется по коннекторам, Width/Height — из `RBS_CURVE_WIDTH_PARAM`/`RBS_CURVE_HEIGHT_PARAM`. `RoutingPrimarySizeMillimeters` совпадает с номинальным диаметром либо читается из явного проектного length-параметра `NPlugin Routing Primary Size`; его источник сохраняется. Для MEPPartId поддерживается строковый `NPlugin Supported Angles`: углы (0; 90] перечисляются через `;` с десятичной точкой. Список и источник `SupportedAnglesSource` сохраняются отдельно от Routing Preferences. Для воздуховодов дополнительно сохраняются `RBS_DUCT_FLOW_PARAM` (м³/с), проектная `NPlugin Air Temperature Celsius`, шероховатость типа и признак flexible duct, а также `ParameterTypeId.RbsLossCoefficient` при `DuctLossMethodType.Coefficient`. При входе сегмента в `GetCriticalPathSectionNumbers` суммируется `MEPSection.TotalPressureLoss` критических секций и переводится kgf/ft² → Pa; источник и `SystemCriticalPathVerified` сохраняются. У каждого значения есть источник. Неподдержанный тип критерия выставляет `CriteriaVerified=false`.

`RoutingPreferencesVerified=true` означает успешное чтение правил. `RoutingPreferenceEvaluator` проверяет Elbows по номинальному диаметру либо по явно заданному проектному Primary Size: подходящие, отклонённые и неоценимые правила считаются отдельно. Если все явно прочитанные правила отклонены, кандидат получает Invalid до mesh-проверки с объяснением. Пропуск размера и неизвестный критерий дают NeedsData. Для прямоугольных систем ширина/высота сохраняются в карточке проверки, но без `NPlugin Routing Primary Size` и его подтверждённого источника диапазон не угадывается; эквивалентный диаметр автоматически не вычисляется. `FittingAngleEvaluator` сравнивает фактические `RequiredFittingAnglesDegrees` dogleg/A* с проектной декларацией на size-compatible MEPPartId. Подтверждённый угол получает Passed, неподдержанный — Failed, отсутствующий список или источник — NeedsData. При нескольких поворотах одно правило должно поддержать все углы. Прямой маршрут не требует elbow. Имя семейства не используется как доказательство угла; `fitting-geometry`, общая инженерная совместимость fittings и execution handoff остаются отдельными ограничениями.

`AerodynamicLocalLossCalculator` вычисляет только местные потери новых поворотов `ΣK·ρv²/2` по расходу, температуре и фактической площади Round/Rectangular сечения. `RequiredFittingCount` соответствует числу поворотов центральной линии. При разных КМС совместимых правил сохраняются min/max Δp и `local_loss_pa_min/max` в CostComponents. Пропуск расхода, температуры, площади, КМС или их источников даёт NeedsData. `AerodynamicFrictionCalculator` добавляет трение на `AddedLengthMillimeters`: скорость и гидравлический диаметр вычисляются в SI, шероховатость переводится мм → м, вязкость интерполируется по таблице −50…400 °C без экстраполяции. Жёсткий и гибкий воздуховод имеют разные формулы, результат включает Reynolds, Pa/m и Δp. `added_pressure_loss_pa_min/max` суммирует локальные потери и трение только при двух Passed. `AerodynamicCriticalPathEvaluator` при подтверждённом baseline Revit вычисляет сценарий `прежний критический путь + added_pressure_loss_pa_min/max`. Проверка требует неизменных расхода, топологии и прежнего критического маршрута; общий профиль получает Approximate, а `critical_path_pressure_loss_pa_min/max` сохраняется в CostComponents. Без baseline, его источника или добавленной Δp результат NeedsData. Повторный расчёт всей системы и гидравлика труб остаются отдельным NeedsData; численные сценарии не открывают execution handoff.

В Desktop кнопка **Revit sidecar** принимает только совпадающие ProjectId/RunId. Копия сохраняется в AnalysisRunId как `topology-sidecar.json`; hash содержимого записывается в `TopologySnapshotId`. Сопоставление выполняется по ModelId + LinkInstancePath + UniqueId.

`RevisionVerified` требует совпадения `RvtSha256` и `SourceFileSha256`, а также `SourceWriteTimeUtc ≤ ExportedAtUtc`. Старые прогоны без RVT hash получают Unknown и не получают Verified. Mismatch создаёт предупреждение. `EndpointsAllowTranslation` считывается только из явного элемента `NPlugin Endpoints Allow Translation`; отсутствие параметра означает Unknown.

Контракт: `contracts/revit-topology.schema.json`; golden fixture: `contracts/revit-topology.example.json`.

### Desktop schematic fallback

**Desktop схема** открывает изолированное окно с выбором кандидата, проекциями XY/XZ/YZ, pan/zoom, «до/после», числовым Δ и текстом проверок. Оно не является полноценным 3D mesh viewer и не меняет исходные данные.

Проверка изображения без запуска основного Manager:

```powershell
NPlugin.Manager.exe --render-clash-preview-probe <output.png>
```

Команда завершается до mutex, сети, трея и фоновых очередей. На синтетической сцене успешно создан PNG с исходным пунктирным контуром, предлагаемым контуром, centerline и Δ.

## 7.2. E2.4: dogleg, A*, группа и отверстия

- **Dogleg** использует существующий `BypassPlanner`: 6 точек, исходные endpoints сохраняются. Для каждого нового сегмента строится swept mesh с поперечным размером исходной оси; проверяются все соседи и clearance.
- **A*** запускается как fallback при отсутствии простых вариантов. Состояние содержит grid-позицию и направление; шаги ортогональны, развороты запрещены, поворот штрафуется. Есть лимит узлов, области и добавленной длины. Дискретный путь сжимается по коллинеарным сегментам и затем проверяется swept mesh.
- Оба LocalReroute применяют `routing-size-rules` к номинальному диаметру и перечисляют подходящие правила. Угол, конкретная геометрия фитинга и `fittings` остаются NeedsData. Отдельно фиксируются профильные проверки: аэродинамика/потери давления для воздуховодов, гидравлика для труб, заполнение/радиусы для лотков. Неизвестная категория получает общую профильную проверку. Execution handoff автоматически не разрешается.
- **GroupCompatibilityPlanner** использует MRV + backtracking до 10 000 комбинаций. Уже выбранные ActionPlanned-кандидаты фиксируются. Один Target не получает разные изменения; mesh выбранных кандидатов проверяется на взаимные конфликты.
- `GroupCompatibilityPlan` хранится в `group-plans.json`, содержит source hash, выбор, конфликты, число комбинаций и признаки исчерпания/таймаута. **Утвердить группу** действует на точный состав ResultId из Compatible-плана и создаёт ActionPlanned без изменения NativeStatus.
- **OpeningRequest** содержит HostStableKey, точку, размеры, ссылку, ответственную дисциплину и firestop-проверку. Состояние `Requested`, геометрия `NeedsData`; Approved/исполнение отсутствуют. Выгрузка — `opening-requests.json`.
- Координатор может выполнять `SplitGroup` и `MergeGroups` для фиксированных ResultId. Связи результатов обновляются, старые group plans инвалидируются, исходные SourceGroupId сохраняются. В UI доступны выделение из группы и выбор цели объединения.
- **Опубликовать группу** выбирает только авторизованные актуальные исключения с PendingSync, формирует фиксированный список ID и использует общий preview/hash/backup/readback. Неподходящие записи показываются как исключённые из списка.
- **Класс для фильтра** и **Опубликовать фильтр** работают со всем текущим сочетанием фильтра и группы, включая записи вне видимой страницы. До действия фиксируются ID и ревизии; Stale/Conflict исключаются из классификации, а публикация дополнительно требует Confirmed, AuthorizedException, допустимый класс, полные основания и NativeGuid. Предпросмотр показывает итоговое число и исключённые записи.

## 7.3. E2.5: обучение и Shadow mode

ML изолирован в `NPlugin.ClashAnalysis.ML` (`net8.0`) и не ссылается из Revit/Navisworks-проектов. Production-правила не зависят от модели.

- Dataset содержит только явные Confirmed/Edited решения с автором и временем. Повторные экспорты проблемы используют последнюю метку; `ProblemKey = ProjectId + canonical pair + point` не пересекает train/validation/test.
- `FeatureSnapshot` не содержит будущие статусы/решения. `RuleClassification` сохраняется отдельно только для baseline-оценки.
- Vectorizer обучается только на train: numeric, missing indicators, one-hot и unknown-category flags. Схема фиксирует длину ML.NET vector.
- Сравниваются SdcaMaximumEntropy и LightGBM по validation macro-F1 для **раздельных Classification- и Severity-моделей**. На test вычисляются confusion matrix, precision/recall/F1 по классам, macro-F1, accuracy, coverage/abstention и rule baseline.
- Реестр хранит ModelId/version, target, dataset hash, schema, seed, автора, дату, гиперпараметры и метрики. `Approved=false`, `ProductionAllowed=false`.
- При наличии score/slot names на validation выполняется **Temperature Scaling**. Manifest сохраняет температуру, log loss/Brier до/после, классы и data-driven confidence threshold. При отсутствии scores модель остаётся некалиброванной.
- **Обучить Shadow** выполняет пакетное обучение по текущему объекту и явно активирует Shadow. **Отключить Shadow** откатывает ссылку. Оба действия пишут `shadow-history.jsonl`.
- `ShadowPrediction` отображается отдельно и сохраняется в `shadow-predictions.json`. Отсутствие модели означает `null`; confidence выдаётся только после калибровки. Unknown-category OOD и низкий порог выставляют `RequiresReview`, не меняя production.
- `active-learning-queue.json` содержит NeedsReview/неоднозначные и неразмеченные случаи. Отклонение маршрута не становится меткой ложной коллизии.

Модели и данные находятся локально в `%LocalAppData%\NPlugin\clash-analysis-models`. Внешняя передача не выполняется.

## 7.4. Безопасный контракт NAgent

`NAgentActionAuthorizer` принимает только `SuggestClassification`, `SuggestCandidate` и `RequestReview`. Каждое разрешённое действие имеет `RequiresHuman=true`; AgentId, ActionId, объяснение, ProjectId, AnalysisRunId и фиксированные актуальные ResultId обязательны. Предложение кандидата допускается только для существующего проверяемого CandidateId без execution handoff. Текстовые координаты не становятся геометрией решения.

`Publish`, `Approved`, `AuthorizeException`, `ApproveCandidate`, `ApproveGroup` и `ModifyHardLock` отклоняются. `ClashAnalysisStore.AppendAgentSuggestion` пишет только событие `NAgent:<action>` в append-only `events.jsonl`, идемпотентно по ActionId и с отказом при повторном использовании ActionId для другого содержимого. Метод не меняет Review, NativeStatus, Revision и не публикует NWF. Отдельного production NAgent, автономного согласования или автоматической публикации нет.

## 8. Решения и статусы

| Действие | Локальное состояние | Navisworks |
|---|---|---|
| Подтвердить класс/реальную проблему | Confirmed или Edited, Open | Не меняется |
| Утвердить проверенный кандидат | Confirmed, ActionPlanned | Не меняется |
| Запрос отверстия | PlannedOpening, ActionPlanned | Не меняется; отверстие не создаётся |
| Отклонить кандидат | Rejected, Open | Не меняется; это не метка ложной коллизии |
| Согласовать исключение | AuthorizedException, PendingSync | До публикации не меняется |
| Явная публикация | После readback Synchronized | Только отдельный результат → Approved |
| Изменение после публикации | RecheckRequired, PendingSync | Старый Approved не отзывается скрыто |
| Повторный сопоставимый тест | Прошлое исключение — RecheckRequired; прошлый план + однозначное совпадение + текущий Resolved — VerifiedResolved | Approved не наследуется; Resolved принимается только из текущего нативного результата |

Оптимистическая ревизия проверяется для каждого ID под общим lock. Повтор ActionId с тем же содержимым идемпотентен; ActionId с другим содержимым отклоняется. Два координатора не перезаписывают решения с устаревшей ревизией.

`NavisworksResponseUpdatePolicy` применяет идемпотентность ResponseId до сравнения с исходным ExpectedStatus: если точный комментарий ответа уже существует и нативный статус совпадает с запрошенным, повтор получает Synchronized без повторной записи NWF. Совпадение комментария при другом нативном статусе остаётся Conflict. Для нового ResponseId несовпадение ExpectedStatus отклоняется до записи. ExpectedNwfSha256 использует тот же Base64 SHA-256, что `ClashAnalysisHash.File`.

`ClashAnalysisResultCheckpoint` сохраняет в событии `Before` Review, Candidates, AnalyticalGroupId, NativeStatus и Revision затронутых записей. **Отменить действие** восстанавливает последнее поддерживаемое действие с новой ревизией и событием `Undo`; **Повторить действие** сразу после Undo создаёт новый ActionId и повторно вызывает полный `ClashReviewService.Apply`, включая проверки и checkpoint. RedoOfActionId связывает повтор с исходным действием. Split/Merge, StatusSynchronization и старые события без checkpoint не откатываются через Undo. Если NativeStatus изменился после исходного действия, восстановление получает Pending/RecheckRequired/PendingSync, а физический статус не откатывается. Текущий контур — одношаговый Undo/Redo с проверкой ExpectedRevisions.

При новом AnalysisRunId `ExceptionReconciliationService` ищет до 10 предыдущих запусков того же ClashTaskId и использует последний с синхронизированными исключениями. Сопоставление выполняется по стабильному TestId + NativeGuid либо канонической паре и точке с допуском 1 мм. `reconciliation.json` хранит Previous/Current RunId и ResultId, метод, прошлые основания/автора/политику, нативные статусы и изменение теста/допуска. Совпадение получает RecheckRequired при Pending; существующее решение не перезаписывается. NotFound/Ambiguous видны в audit. `AutomaticApprovalInherited=false`, классификация и текущий NativeStatus не меняются сервисом. Resume повторно не выполняет reconciliation.

`ResolutionReconciliationService` отдельно обрабатывает прошлые Confirmed/Edited с ActionPlanned/ActionIssued. VerifiedResolved допускается только при однозначном совпадении, неизменном тесте/допуске и совпадении `Record.Source.Status` и `NativeStatusAfter` с текущим Resolved. Локальный комментарий связывает прежнего координатора, AnalysisRunId и CandidateId; физическое исполнение не выполняется. Active/NotFound/Ambiguous не становятся решёнными, изменённый допуск даёт RecheckRequired, существующий Review сохраняется. Аудит — `resolution-reconciliation.json` и событие `ResolutionReconciliation`.

`IsActive=false` для VerifiedResolved, но `IsAuthorizedException` остаётся отдельным предикатом. Решённые выводятся в `resolved-results.json`, отдельную секцию HTML, лист XLSX «Решённые», UI-фильтр и `pilot.json:VerifiedResolvedResults`; в BCF активной темы для них нет.

## 9. Хранение и обмен

```text
_History/<ProjectId>/<RunId>/Analysis/<AnalysisRunId>/
  manifest.json
  snapshot.json                 # индекс состояния; Results ссылается на records.jsonl
  records.jsonl                 # полные результаты, потоковая атомарная запись
  result-index.jsonl            # компактные поля фильтров, статусов и ревизий для Desktop
  policy.snapshot.json
  source-map.json
  source-configuration.json
  records.json                   # schema 1.2, ссылка на records.jsonl
  features.json
  classifications.json           # schema 1.2, ссылка на records.jsonl
  analytical-groups.json
  candidates.json
  group-plans.json
  topology-sidecar.json          # при импортированном Revit sidecar
  decisions.json
  status-sync.json
  reconciliation.json           # сопоставление прошлых исключений с новой ревизией
  resolution-reconciliation.json # VerifiedResolved по текущему нативному Resolved
  warnings.json
  events.jsonl                 # append-only
  learning-data-index.json
  report/
    analysis.json                 # индекс snapshot + ссылка на ../records.jsonl
    active.json                   # schema 1.2, фиксированный ResultId selection
    analysis.xlsx                 # сводка и отдельные реестры решений/кандидатов
    analysis.bcf                  # BCF 2.1, только активная выдача
    bcf-export.json              # состав, SHA-256 и ограничения viewpoint
    authorized-exceptions.json
    resolved-results.json
    report.html                   # сводка и навигация
    pages/                       # active/authorized/resolved/groups по 1000 записей

_History/<ProjectId>/<RunId>/Analysis/geometry-cache/<SnapshotId>.json
```

`learning-data-index.json` фиксирует, что метками являются только явные решения координатора. Тяжёлая геометрия не дублируется. Вложенные manifest анализа исключены из индекса RunId этапа 1.

Главный машинный контракт: `contracts/clash-analysis.schema.json`. Полный пример с приблизительным кандидатом: `contracts/clash-analysis.example.json`; у него `EligibleForExecutionHandoff=false`. `snapshot.json` и `report/analysis.json` используют `contentMode=JsonlReference` и ссылаются на канонический `records.jsonl` в AnalysisRunId (из report — `../records.jsonl`). `active.json` 1.2 использует `contentMode=JsonlSelection`, фиксированный список ResultId и тот же canonical-файл; отдельные полные копии active/master JSONL больше не создаются. `ClashAnalysisStore.LoadIndex` читает только метаданные, `Load` восстанавливает полные результаты, а `ReadResultPage` читает страницы 1–1000 из истории. `ClashAnalysisReportReader.Load`, `ReadMasterPage` и `ReadActivePage` поддерживают тот же linked report. Старый inline snapshot и Active 1.1 с `active-results.jsonl` остаются поддерживаемыми. Пустой набор проверок не даёт `VerifiedWithinSnapshot`.

Desktop DataGrid показывает страницы по 100/200/500/1000 записей с навигацией и числом результатов фильтра. VM хранит linked shell и `result-index.jsonl`; полные записи загружаются через `ReadResults` только для ID текущей страницы. В `ObservableCollection` попадает только текущая страница; скрытый SelectedResult сбрасывается. Фильтры и массовые списки используют весь компактный индекс, а ExpectedRevisions берутся из него. Групповая геометрия, утверждение плана и публикация загружают полный snapshot on demand и не удерживают его в VM. RunService.Export распознаёт linked shell и сам восстанавливает полные записи для отчётов.

BCF 2.1 формируется по [официальной структуре buildingSMART](https://raw.githubusercontent.com/buildingSMART/BCF-XML/release_2_1/Documentation/README.md): `bcf.version`, каталог GUID для каждой темы, `markup.bcf`, `viewpoint.bcfv` и directory entries с `/`. GUID темы/комментария/viewpoint устойчивы по AnalysisRunId и ResultId. В выдачу попадают только активные результаты; согласованные исключения исключаются, а неподтверждённые SuspectedFalsePositive сохраняются.

Координаты BCF переводятся из мм в метры. IFC GUID записывается только при корректном 22-символьном значении; иначе сохраняется AuthoringToolId с ModelId, LinkInstancePath и фактическим Revit/native идентификатором. Компонент без identity пропускается, а `bcf-export.json` содержит `ComponentsWithoutIdentity`; пустой `e3b0c44298fc1c14::` не формируется. Камера синтетическая от точки конфликта, а не сохранённый вид Manage. Линии показывают только явно выбранный кандидат. `bcf-export.json` фиксирует Scope, число тем, пропуски точек, число component references и SHA-256. `ClashAnalysisBcfValidator` дополнительно проверяет ZIP/XML по внешним `version.xsd`, `markup.xsd`, `visinfo.xsd`: обязательный bcf.version, VersionId=2.1, каждая markup и парный viewpoint, повторяющиеся ZIP entries. Схемы не включаются в дистрибутив и могут использоваться офлайн. Probe: `NPlugin.Manager.exe --clash-analysis-bcf-probe <outputDirectory> <schemaDirectory>`. На официальных XSD release_2_1 synthetic BCF получил `valid=true`, `topicCount=1`, без ошибок. Тесты также покрывают неверный VersionId и отсутствующий viewpoint. Импорт в стороннем BCF-viewer не проверялся.

## 10. Проверка и фактические результаты

### Модульные, contract и golden tests

Итоговый регресс: **538/538 тестов** прошли; `NPlugin.sln` собран в Debug и Release. Ошибок сборки нет; остаются ранее существовавшие предупреждения Revit/UI вне этого модуля.

Новые тесты покрывают:

- отсутствие/неполноту пакета и запрет публикации;
- КР–ОВ, КР–КР, самотёк–ОВ, напорный участок, неизвестные системы;
- PlannedOpening без автоматического Approved;
- Hard Conservative без фактической геометрии;
- повторы, разные точки одной пары, перестановку сторон и неоднозначное сопоставление;
- пять конфликтов одного сегмента и совместимость DBSCAN;
- новый AnalysisRunId без загрязнения истории этапа 1;
- идемпотентность, два координатора, устаревшие ревизии и отклонение кандидата;
- активный/master/authorized отчёты и изменение после Approved;
- golden JSON round-trip и запрет handoff для Approximate;
- перенос Routing Preferences и PrimarySizeCriterion, границы диапазона, All/None, пропуски/unknown критерии, Invalid при полном несовпадении размера и сохранение fittings/профильных проверок NeedsData;
- запрет NAgent на публикацию/утверждение/HardLock, идемпотентный audit и отказ для Invalid/Stale;
- восстановление linked report, страницы master/active и чтение legacy active 1.1;
- linked snapshot: LoadIndex/Load/ReadResultPage, старый inline формат, ResultCount/уникальность и запрет выхода ссылки за AnalysisRunId;
- result-index: обновление ревизий/Resolved, выборка полных записей по ID в заданном порядке и linked Desktop VM;
- classifications reference и HTML: 1001 запись даёт две страницы, строки не дублируются, работают сводка/предыдущая/следующая и каталоги pages;
- XLSX: разделение активных/согласованных, кандидаты, opening request, сводные счётчики, пустой snapshot и атомарная повторная запись;
- BCF 2.1: ZIP directory entries, порядок XML, устойчивые GUID, активный scope, мм→м, IFC/AuthoringToolId, выбранный вектор и отсутствие выдуманной камеры при неизвестной точке;
- BCF validator: внешние официальные XSD, VersionId, парный viewpoint и ошибки повреждённого ZIP/XML;
- массовый фиксированный список: Stale/Conflict не меняются, публикация содержит только полные подтверждённые исключения;
- Resume: тот же AnalysisRunId без дублей, audit `Resume`, запрет готового запуска, изменённого NWC и другого профиля;
- reconciliation: NativeGuid/пара+точка, RecheckRequired без наследования Approved, NotFound/Ambiguous, изменение допуска, сохранение существующего Review и audit-файл/событие;
- VerifiedResolved: прошлый план + однозначное совпадение + текущий Resolved, отказ при Active/изменённом допуске/Ambiguous, разделение active/authorized/resolved и pilot counter;
- PriorityPolicy preview: фактические совпадения/примеры, diff, HardLock, конфликт Specificity, дубликаты и неверные размерные диапазоны;
- графический PriorityPolicy editor проверен отдельным WPF render probe с проверкой PolicyId;
- AllowedOperations: Move-only разрешает только Move, Reroute-only блокирует Move и допускает Dogleg; A* использует тот же фильтр;
- GeometrySnapshotMerger: сопоставление/покрытие, неверный NWF hash, пропуски и дедупликация предупреждений; NAgent отклоняет неоднозначный CandidateId без исключения;
- Undo/Redo: checkpoint восстанавливает Review и Candidate, каждая операция получает новый ActionId, конфликт ExpectedRevisions и действие после Undo блокируют Redo;
- NavisworksResponseUpdatePolicy: новый ResponseId проверяет ExpectedStatus, уже применённый ResponseId получает Synchronized до сравнения с прежним ExpectedStatus, комментарий при другом нативном статусе остаётся Conflict;
- прямоугольный sidecar: ProfileShape/Width/Height и project-defined Primary Size переносятся в geometry; подтверждённый диапазон проходит, выход отклоняется, отсутствующий mapping или источник даёт NeedsData; golden example десериализуется без execution handoff;
- fitting angles: проектная декларация пропускает 45/90, неподдержанный угол отклоняется, источник обязателен, одно правило покрывает все повороты, прямой маршрут не требует elbow; dogleg/A* передают фактические углы;
- локальная аэродинамика: Round/Rectangular Δp по K·ρv²/2, диапазон разных КМС, пропуски/источники, нулевое число fittings и сохранение полного расчёта NeedsData;
- добавленное трение: SI-перевод roughness, жёсткий/гибкий воздуховод, Reynolds, таблица вязкости без экстраполяции, нулевая длина и сумма local+friction в added_pressure_loss_pa_min/max;
- критический путь: baseline Revit + добавленная Δp, отсутствие верификации/источника/Δp, отрицательный baseline и общий профиль Approximate без execution handoff;
- identity/BCF: path-only не получает reroute и не переносится между ревизиями, NativeGuid требует совпадение точки, вложенный LinkInstancePath входит в canonical key, компонент без identity пропускается и учитывается в ComponentsWithoutIdentity;
- lifecycle: manifest существует до геометрии, AnalysisRunId сохраняется при Complete, Move-only не создаёт dogleg, Reroute-only и AStar-only работают независимо, Cancelled/Failed сохраняются с запретом публикации.

### Нагрузка на текущем тестовом агенте

Синтетические независимые точки, Debug, .NET 8, группировка без записи отчётов:

| Результатов | Время | Прирост управляемой памяти | Групп |
|---:|---:|---:|---:|
| 1 000 | 17 мс | 6 865 888 байт | 1 000 |
| 10 000 | 176 мс | 18 026 128 байт | 10 000 |
| 50 000 | 1 010 мс | 86 784 592 байта | 50 000 |

Это измерения одного запуска, а не p50/p95 и не SLA. UI, реальная mesh-геометрия, чтение NWF и большие смешанные группы в benchmark не входят.

### Реальный Autodesk Manage 2025

На копиях штатных `Samples/Getting Started/MEP.nwc` и `Structure.nwc` выполнен существующий `tools/navisworks-integration.ps1`:

- 1 Hard-тест, 1298 результатов;
- NWF сохранён и повторно открыт; обновление ссылки NWC и NWD успешно;
- ответ адаптера `succeeded=true`, `reopenVerified=true`, `updateVerified=true`;
- `tools/navisworks-identity-audit.ps1` подтвердил 2596/2596 сторон с ModelId и primitive path, модели MEP/STRUCTURE, `fakeEmptyStringHash=0`. В исходных NWC Revit UniqueId отсутствует у всех 2596 сторон, поэтому они маркируются NativePathOnly без фиктивной Revit identity. Отчёт — `dist/navisworks-identity-fix/identity-audit.json`.

На полученном рабочем NWF отдельно проверен путь `ApplyResponses` с `RequireAllUpdates`, `ExpectedStatus` и `ExpectedNwfSha256`. Воспроизводимый `tools/clash-analysis-publication-integration.ps1` подтвердил:

- два результата `Reviewed/New → Approved` с основанием, автором и scope в комментарии;
- создан `Previous.nwf`; readback после повторного открытия — оба `Synchronized`;
- идемпотентный повтор тех же ResponseId вернул «Ответ уже применён», SHA-256 NWF не изменился;
- смешанный пакет Conflict + Validated отклонён целиком с exit code 2, SHA-256 NWF остался прежним;
- исходные `Working.nwf`, `MEP.nwc` и `Structure.nwc` не изменились; запись выполнялась только в `Publication.nwf`;
- отдельный запрос со старым SHA-256 также отклонён до записи.

Первый запуск нового сценария передал hex SHA-256 вместо Base64 и был отклонён hash guard до открытия/записи NWF; после исправления probe результат `dist/clash-analysis-acceptance/manage/publication/publication-result.json` содержит `succeeded=true`, `readbackVerified=true`, `repeatIdempotent=true`, `conflictRejectedAtomically=true`, `sourceNwfUnchanged=true` и `sourceNwcUnchanged=true`.

Это подтверждает адаптер Manage 2025, а не интерактивный UI-сеанс координатора. Исходные примеры Autodesk и RVT не изменялись.

После изменений перед приёмкой probe повторён в `dist/navisworks-integration-acceptance`: `succeeded=true`, `reopenVerified=true`, `updateVerified=true`, 1298 результатов, Reviewed и один комментарий сохранены. NWC analysis также `succeeded=true`. Первый запуск с относительным OutputDirectory остановлен с exit code 2; повтор с абсолютными путями прошёл. Для локального probe используются абсолютные пути в JSON.

### Реальная геометрия и preview probe

`ExtractAnalysisGeometry` на той же сборке подтвердил полное сканирование 6865 leaf/instance (MEP 1235, Structure 5630) и не изменил SHA-256 NWF. При общем лимите 1 000 000 треугольников получены 28 `SolidMesh`, 205 `Mesh`, 399 `MeshBoundsMismatch`, 2646 `MeshTruncated` и 3587 `BoundingBoxOnly`. Все записи имеют `InstancePath`; нулевой InstanceGuid штатных примеров не используется как устойчивый идентификатор. Эти числа являются результатом конкретного лимита и не означают полную mesh-пригодность всей сборки.

Первый запуск выявил OutOfMemoryException при строковой сериализации; после дедупликации вершин, потоковой записи и общего budget извлечение завершилось. Габаритный контроль выявил локальные координаты callback и ancestor/instance смешивание; добавлены local-to-world transform и per-leaf извлечение. Оставшиеся mismatch не скрываются и не используются для Verified.

`PreviewRenderProbe` загрузил RenderPlugin по ID и создал baseline/overlay PNG, но Automation вернул одинаковые пустые изображения. Поэтому визуальный overlay **не считается интеграционно подтверждённым**. NWF при probe не изменился.

## 10.1. E2.6: нагрузка, отказы и подготовка пилота

### Полный pipeline benchmark

Проверяется не только DBSCAN, но и файловый цикл `Normalize → Group → Classify → Save → Report` без geometry/ML:

| Результатов | Время | Managed memory | Артефакты после ссылочного формата |
|---:|---:|---:|---:|
| 1 000 | 6,787 с | 21,04 МБ | 12,83 МБ |
| 10 000 | 9,518 с | 108,28 МБ | 128,26 МБ |
| 50 000 | 29,728 с | 453,96 МБ | 642,35 МБ |

Это одиночные замеры, а не p50/p95 и не SLA. До ссылочного classifications и постраничного HTML было 16,43 МБ / 164,24 МБ / 822,28 МБ; исходный замер до дедупликации — 39,09 МБ / 391,20 МБ / 1,958 ГБ. Итоговый формат уменьшил 50k на **21,9%** относительно предыдущей итерации и на **67,2%** относительно исходного замера. Managed memory в последнем 50k — около 454 МБ. Время сильно зависит от фоновой нагрузки и не трактуется как устойчивое ускорение.

### Повторяемый p50/p95 benchmark

`tools/clash-analysis-benchmark.ps1 -Iterations 3` выполняет независимые процессы полного pipeline и WPF, вычисляет percentiles по nearest-rank и проверяет инварианты страниц. Отчёт — `dist/clash-analysis-benchmark/benchmark.json`, `succeeded=true`; общее время прогона — 715,775 с.

| Результатов | Pipeline p50, с | Pipeline p95, с | Managed p50, МБ | Artifacts p50, МБ |
|---:|---:|---:|---:|---:|
| 1 000 | 6,994 | 7,288 | 21,07 | 12,83 |
| 10 000 | 8,941 | 9,916 | 101,37 | 128,26 |
| 50 000 | 61,031 | 61,199 | 448,63 | 642,35 |

| Записей | VM load p50/p95, мс | Следующая страница p50/p95, мс | Render p50/p95, мс | Managed после render p50/p95, МБ |
|---:|---:|---:|---:|---:|
| 1 000 | 292 / 2 608 | 26 / 68 | 275 / 282 | 11,11 / 11,15 |
| 50 000 | 13 144 / 13 321 | 107 / 128 | 292 / 370 | 148,67 / 148,69 |

Три итерации — не статистическое SLA: p95 здесь совпадает с максимумом выборки. Во всех WPF-запусках `Snapshot.Results.Count=0`, по 100 записей на первой и следующей страницах; PNG проверены. Длительность включает фоновую нагрузку и не переносится на пилотную рабочую станцию.

Более ранний повтор 50k под другой фоновой нагрузкой занимал 331,5 с. До потоковой записи первый вариант использовал 6,72 ГБ managed memory; исправления снизили память примерно до 0,55 ГБ. Прогресс обновляет manifest без повторной записи полного snapshot; полный checkpoint сохраняется после извлечения, при завершении и отмене/ошибке.

Отмена во время классификации проверена отдельным тестом: AnalysisRunId получает `Cancelled`, `PublicationAllowed=false`. Отмена выполняется на границах normalize/DBSCAN/классификации/поиска, без прерывания файловой атомарной записи. `Resume` повторяет текущую стадию безопасно: сохранённые Results/Groups используются повторно, классификация и детерминированные кандидаты пересчитываются без изменения Review/Revision. Событие добавляется в append-only events.jsonl. Desktop загружает сохранённые профиль, sidecar и geometry cache; production ML и исполнение не активируются.

`classifications.json` является ссылкой schema 1.2 на records и не дублирует оценки. Полный Record сохраняется один раз в `records.jsonl`; `snapshot.json` и `analysis.json` являются индексами, `records.json` — ссылкой schema 1.2, а `active.json` 1.2 — фиксированным `JsonlSelection` поверх canonical records. `report.html` содержит сводку и ссылки; `pages/active|authorized|resolved|groups-NNN.html` сохраняют все строки по 1000 с навигацией. Отдельные реестры авторизованных/решённых не сокращаются. Потоковые readers проверяют ResultCount, отсутствие выбранных ID и повторы. Ссылки ограничены локальными файлами; единственный внешний относительный путь — проверяемый `../records.jsonl` из report в его AnalysisRunId.

### Linked Desktop WPF probe

Команда `NPlugin.Manager.exe --clash-analysis-ui-probe <count> <output.png>` создаёт изолированную synthetic историю, загружает настоящий `ClashAnalysisViewModel`, переключает страницу и рендерит настоящее WPF-окно до mutex, сети и фоновых очередей. Проверяются `Snapshot.Results.Count=0`, 100 строк на странице, смена ResultId и непустой PNG. Времена одиночных запусков, без Autodesk и без SLA:

| Записей | Setup | VM load | Следующая страница | WPF render | Managed после render |
|---:|---:|---:|---:|---:|---:|
| 1 000 | 360 мс | 240 мс | 19 мс | 212 мс | 11,48 МБ |
| 10 000 | 1 185 мс | 1 217 мс | 19 мс | 211 мс | 37,20 МБ |
| 50 000 | 2 580 мс | 3 202 мс | 22 мс | 404 мс | 149,78 МБ |

PNG: `dist/clash-ui-probe-1000.png`, `dist/clash-ui-probe-10000.png`, `dist/clash-ui-probe-50000.png`. Визуально проверены страницы 2/10, 2/100 и 2/500. Probe выявил ComboBox с именем типа вместо RunId/группы; `ToString()` у SourceRunRow/AnalysisGroupRow исправлен и повторный PNG подтверждает RunId и имя группы. После исправления AllowedOperations probes 1k/50k и редактора повторены успешно; Snapshot.Results остаётся пустым, страница меняется, PNG непустой.

### Модель между объектами

`EvaluateTransfer(sourceProjectId → targetProjectId)` загружает выбранную модель без переобучения и вычисляет метрики на target dataset. Сохраняются target dataset hash, target, source/model version и дата. Synthetic test выполняет фактическую оценку P1 → P2; это не доказывает перенос на реальном объекте.

### Дополнительные реальные отказы Manage

- Ожидаемый статус Reviewed при фактическом Approved: `Conflict` до записи; NWF hash не изменился.
- NWF открыт другим процессом с `FileShare.None`: операция отклонена с IOException; hash не изменился.

### Pilot report

Каждый экспорт содержит `report/pilot.json`: исходные/активные/confirmed/authorized/VerifiedResolved/PendingSync/Stale, качество кандидатов, NoFeasible, ApprovedCandidates, first-choice acceptance, Shadow coverage, median review minutes. Поля являются фактическими счётчиками выбранного AnalysisRunId, без обещания точности.

### Воспроизводимый acceptance runner

`tools/clash-analysis-acceptance.ps1` выполняет единый сценарий: полный test, Debug/Release, linked WPF 1k/50k, редактор правил, Manage 2025 с проверкой `succeeded/reopenVerified/updateVerified` и `git diff --check`. GUI-пробы запускаются через `Start-Process -Wait -PassThru` с проверкой exit code, JSON-инвариантов и непустых файлов; результаты дополнительно сохраняются как `<image>.json` и `bcf/probe.json`, поэтому проверка не зависит от stdout GUI-приложения. Отдельный negative step подтверждает проброс кода 7. Manage integration дополнительно вызывает `tools/navisworks-identity-audit.ps1`. Опция `-IncludePublication` добавляет `tools/clash-analysis-publication-integration.ps1`: два Approved на копии `Publication.nwf`, readback, идемпотентный повтор без перезаписи и атомарный отказ смешанного пакета с Conflict. Контролируются SHA-256 исходных `Working.nwf`/NWC и наличие `Previous.nwf`; результат дополнительно отражается в `publicationVerified`. Использование:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File tools/clash-analysis-acceptance.ps1
# При наличии внешних XSD:
# ... -BcfSchemaDirectory <absolute-schema-directory>
# Дополнительный реальный Approved/readback/repeat/conflict probe на копии NWF:
# ... -IncludePublication
```

Фактический полный запуск с `-BcfSchemaDirectory -IncludePublication` завершён с `succeeded=true`, `manageVerified=true`, `publicationVerified=true`, `bcfVerified=true`; все 11 шагов, включая identity audit и ожидаемый nonzero exit code, отмечены успешными. Результат — `dist/clash-analysis-acceptance/acceptance.json` с длительностью и статусом каждого шага. `-SkipManage` явно записывает `manageSkipped=true` и не считает пропуск проверкой; сочетание `-SkipManage -IncludePublication` отклоняется. В `interactiveNotRun` отдельно перечислены Revit sidecar, интерактивный RenderPlugin, координаторский пилот/массовая запись через Desktop UI и сторонний BCF viewer. Повторный 50k VM load во время фоновой сборки занял 49,892 с при успешном результате; это ещё одно подтверждение отсутствия SLA под нагрузкой.

### Покрытие критических проверок

Встроенный coverlet запущен через `dotnet test --collect "XPlat Code Coverage"`; отчёт — `dist/clash-analysis-coverage/d319629f-57b4-4a20-8cfb-4ebb72cf44ef/coverage.cobertura.xml`. Первый анализ выявил GeometrySnapshotMerger с 0% строк. Добавлены тесты сопоставления, hash mismatch, пропусков и повторных предупреждений; после исправления дедупликации warning покрытие — 100% строк / 69,23% ветвей. NAgentActionAuthorizer получил отказ для неоднозначного CandidateId без `SingleOrDefault`-исключения и дополнительные scope-тесты; покрытие — 88,57% строк / 76,66% ветвей. Это измерения тестового набора, а не требование 100% ветвей.

## 11. Ограничения текущего среза

- Поддержан только адаптер Manage 2025. Другие версии требуют отдельной сборки и проверки.
- Move/dogleg/A* требуют полный SolidMesh и явную исходную геометрию. CP-SAT не используется; backtracking ограничен 10 000 комбинаций. Размерная применимость проверяется для PrimarySizeCriterion по номинальному диаметру либо явному `NPlugin Routing Primary Size`; прямоугольные Width/Height без проектного mapping остаются NeedsData. Угол fitting проверяется только по явной проектной декларации `NPlugin Supported Angles`; фактическая геометрия и радиус фитинга не подтверждены. Вычисляются локальная аэродинамическая Δp поворотов, трение добавленной длины и сценарий прежнего критического пути baseline+Δp; повторный расчёт системы и численная гидравлика не реализованы. Создание геометрии отверстия отсутствует.
- Схематический RenderPlugin реализован, но интерактивный рендер/picking не подтверждён; Automation probe дал пустые PNG. Интерактивная Desktop схема проверена отдельным WPF render probe.
- Sidecar и извлечение Routing Preferences собраны для Revit 2022/2025/2026, но интерактивный экспорт в Revit не запускался. Исполнение RVT отсутствует.
- Shadow ML и Temperature Scaling проверены на synthetic dataset. Перенос между объектами, статистическая стабильность калибровки на редких классах и независимый пилот ещё не подтверждены. Production inference/автоматический Approved запрещены.
- XLSX/BCF проверены на synthetic snapshot; нагрузочный замер большого workbook/BCF и импорт BCF в стороннем viewer не выполнялись. Существующий XML этапа 1 не фильтруется и не перезаписывается отчётами анализа.
- Массовые команды доступны для выбранной группы и текущего фильтра. Проверка большой группы по-прежнему ограничена 10 000 комбинаций; интерактивный mass-publish UI не запускался.
- PriorityPolicy редактируется через JSON и графический редактор с общим обязательным preview; сохранение большого профиля и применение на реальном проекте пока не пилотировались.
- Полный pipeline 50k после ссылочного classifications и постраничного HTML создаёт 642,35 МБ артефактов; основные оставшиеся данные — records, features, result-index и страницы HTML. Desktop загружает полные записи только для текущей страницы и on-demand операций; исходный анализ и экспорт по-прежнему материализуют полный pipeline. Требуются дальнейшая дедупликация и замеры реального UI на пилотной рабочей станции. Время сильно зависит от нагрузки.
- Не выполнялись реальные отказ лицензии, сетевой отказ, межревизионный переход Resolved в Manage, пилот с координатором и проверка полного UI publish end-to-end. Для этих случаев есть PendingSync и журнал, но это не заменяет испытания.
- Повторная проверка исходной тройки NWC «Донская» и стороннего BCF-viewer в текущей среде не выполнялась: исходные файлы отсутствуют. ModelId/identity подтверждены только на Autodesk MEP/Structure; Revit UniqueId в них отсутствует, поэтому path-only не используется для переноса решений между ревизиями.

## 12. Зависимости и лицензии

Используются существующие .NET, WPF и `System.Text.Json 8.0.5`; Autodesk SDK ссылается на установленный Manage 2025. Для отдельной ML-сборки зафиксированы `Microsoft.ML 3.0.1` и `Microsoft.ML.LightGbm 3.0.1`; оба проекта распространяются под MIT: [ML.NET LICENSE](https://raw.githubusercontent.com/dotnet/machinelearning/main/LICENSE), [LightGBM LICENSE](https://raw.githubusercontent.com/LightGBM-org/LightGBM/master/LICENSE). Для отдельной Desktop reporting-сборки используется уже применявшийся в решении `ClosedXML 0.104.2` под [MIT LICENSE](https://raw.githubusercontent.com/ClosedXML/ClosedXML/develop/LICENSE). ONNX, OR-Tools, IfcOpenShell и чужой код маршрутизации не подключались. Лицензия исходного проекта — MIT; условия Autodesk и сторонних компонентов остаются отдельными.

## 13. Следующие PR

1. **E2.3c:** интерактивная проверка RenderPlugin в Manage, очистка и синхронизация выбора; при неподдержке — отдельный схематический Desktop viewer.
2. **E2.3d:** интерактивный pilot экспорта sidecar и Routing Preferences в Revit, повторная проверка Verified на реальных MEP-сегментах.
3. **E2.4:** интерактивная проверка прямоугольного mapping, проектных углов и добавленной Δp на реальной модели, геометрия/радиусы реальных fittings, повторный расчёт критического пути, гидравлика и оптимизация группы.
4. **E2.5:** перенос между объектами, редкие классы и независимый пилот calibration/abstention; production по-прежнему запрещён.
5. **E2.6:** потоковый первичный pipeline, дедупликация оставшихся JSON, linked UI на реальной пилотной сборке, интерактивный sidecar/RenderPlugin и пилот с координатором. Исполнение Revit остаётся отдельным этапом.
