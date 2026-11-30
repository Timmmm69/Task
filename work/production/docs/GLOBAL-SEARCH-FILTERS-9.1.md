# Глобальный поиск: серверные фильтры desktop, 9.1.0

База: `origin/main` / `57fa015`, ветка `feature/global-search-filters`.
Исходная рабочая папка оставлена на `fix/desktop-four-usability-improvements` с её незакоммиченными изменениями.
Реализация находится в отдельном checkout внутри `work/global_search_filters_9_1/repo`.

## Проверенный контракт

Нормативный источник: `sources/stage_2_2/Organizer_Stage2_Technical_Specification_2.2/openapi/openapi.yaml`, `/api/v1/search`.
Дополнительно сопоставлен `work/stage_3_5_delta/openapi/openapi.yaml`.
Фактическая реализация: `ProductApiRoutes`, `ProductEndpoints.HandleAsync`,
`PostgresProductApiStore.Search`, `CursorScope`, `Visibility`, migrations 001/003/010.
Нормативные источники, OpenAPI, БД и сервер не изменены.

| Параметр | Проверенные значения, сериализация и ограничения |
| --- | --- |
| `q` | Trim, 2–200 символов; сервер нормализует регистр для cursor. Поиск подстроки. |
| `types` | `task,calendar_event,project,catalog_item,file_location,contact,company,interaction,comment,employee_profile`; сервер допускает до 10 уникальных значений. См. ISSUE ниже. |
| `projectIds` | До 100 непустых Guid: сам проект, прямой project_id или связь с доступным проектом. Для file_location — связь проекта с родительским catalog item. |
| `userIds` | До 100 непустых Guid; семантика по типам приведена ниже. Это не фильтр исполнителей. |
| `departments` | До 100 непустых Guid подразделений employee profile автора объекта; для file_location — владельца расположения. Не подразделение исполнителя/участника или самого результата employee_profile. |
| `contactIds` | До 100 непустых Guid: contact — собственный ID, company — company_contacts, interaction — counterparty или participant; прочие типы — object_links с active contact/company. Для file_location — входящая связь contact/company с catalog item. |
| `hasFiles` | Только `true`/`false`. Учитываются доступные enabled locations, FileCatalog.Read + FileReference.Open, scope, владелец, device/session и чувствительность пути. Не проверяет физическое существование файла. |
| `lifecycle` | `active` и/или `completed`; отсутствие или оба значения не ограничивают терминальность. Только active core objects, без archive/trash. `completed` означает status в `completed,cancelled,inactive`; `active` — всё остальное. Это не конкретный business status задачи. |
| `from`, `to` | DateTimeOffset → UTC RFC3339 с `Z`; необязательные, границы включительные, from ≤ to, равные допустимы. Отсутствующие даты не отправляются. |
| `cursor` | Opaque строка 1–512 по OpenAPI; серверный snapshot ID + offset, не интерпретируется клиентом. |
| `limit` | 1–500; desktop сохраняет прежнее значение 100 по умолчанию (серверный default — 50). Входит в cursor scope. |

Коллекции копируются, дедуплицируются, сортируются, пустые опускаются. Guid отправляются lowercase D.
Desktop использует одно URL-encoded CSV-значение на параметр. OpenAPI описывает `form/explode=true`;
HTTP adapter `StringValues.ToString()` объединяет повторяющиеся значения через запятую, затем сервер разбирает CSV,
поэтому оба способа поступают в один parser. Параметры и текст кодируются независимо.
Неизвестные enum, Guid.Empty, превышение 100 уникальных ID, limit вне диапазона,
обратный диапазон дат и несовместимые hasFiles/types возвращают `ValidationFailure` до HTTP.
DateTimeOffset исключает текстовые некорректные даты; парсинг будущего UI должен быть отдельной валидацией ввода.

### Связанные учётные записи и даты

| Тип | `userIds` | `from`/`to` |
| --- | --- | --- |
| task | core.objects.created_by (не assignees) | start_at_utc, иначе deadline_at, иначе core.objects.updated_at |
| calendar_event | created_by (не attendees) | start_at_utc, иначе event_date cast к timestamptz |
| project | created_by ИЛИ owner_user_id ИЛИ manager_user_id (не members) | core.objects.updated_at, не startDate/plannedEndDate |
| catalog_item, contact, company, interaction, employee_profile | created_by | core.objects.updated_at; interaction.occurred_at не используется |
| file_location | fl.owner_user_id | updated_at родительского catalog item |
| comment | Тип принимается валидатором, но не входит в выборку | Нет результатов в текущей реализации |

Общее SQL выражение даты: COALESCE(start_at_utc, deadline_at, event_date, o.updated_at).
Для all-day event cast даты зависит от timezone PostgreSQL session, не от timezone UI.
Период не означает overlap, createdAt, срок date-only задачи или дату завершения.

### Совместимость и безопасность

`hasFiles` оставляет task/project/catalog_item/contact/company/file_location. При явном списке types,
не содержащем ни одного из этих типов, сервер выдаёт 422 VALIDATION_FAILED; смешанный список допускается,
несовместимые типы пропускаются. hasFiles=false исключает все file_location;
completed-only также исключает file_location. Эти пустые комбинации не считаются ошибкой.
Иных запретов сочетаний предметных фильтров в Search нет. Слишком широкий поиск (>10000 кандидатов) — 422.
Ошибки длин, типов, UUID, boolean, UTC и диапазона на сервере — 422 VALIDATION_FAILED.

GET /api/v1/search требует Search.Use и действующую сессию. Для каждого типа нужен соответствующий Read:
Task.Read, Calendar.Read, Project.Read, Contact.Read, FileCatalog.Read, Employee.Read.
Visibility использует tenant и iam.object_allowed; наличие фильтра не расширяет object scope.
Проектные связи дополнительно проверяют owner/manager/active member/admin.
File locations требуют FileReference.Open; без чувствительного права остаются собственные locations,
локальные пути дополнительно ограничены устройством текущей сессии. При выдаче каждой страницы сервер
перепроверяет текущую видимость и lifecycle, а для locations также version и device.
Desktop не загружает справочники, не добавляет permissions/логи/кэш и не выполняет клиентскую фильтрацию.

Cursor живёт 15 минут, связан с organization/user/route/permissions/нормализованными фильтрами (включая limit)
и authorization scope version. Неверная форма/позиция/фильтры — 400 SEARCH_CURSOR_INVALID;
неизвестный/истёкший snapshot или изменённый scope — 410 SEARCH_CURSOR_EXPIRED.
Оба кода переходят в существующий `Conflict`. После аудита 9.3 hub очищает результаты/cursor и
один раз начинает с первой страницы, как требует нормативный Search Contract §6. Ошибка повторного
запроса первой страницы не создаёт цикл повторов.
Обычный 400/422 — ValidationFailure, 403 — Forbidden с очисткой результатов, 401 проходит existing single-refresh
executor; сеть — ServerUnavailable, отмена — OperationCanceledException. Повтор cursor останавливает догрузку.

## ISSUE — существующие расхождения и ограничения

1. SEARCH-9.1-01: OpenAPI 2.2 содержит девять типов и не содержит employee_profile; delta 3.5 добавляет employee,
   но сервер принимает только employee_profile. Desktop enum отражает реально работающий серверный token.
2. SEARCH-9.1-02: comment описан в OpenAPI и принимается Search, но отсутствует в union. Клиент не подменяет
   это собственным поиском и не обещает комментарии в результатах.
3. SEARCH-9.1-03: нормативные описания периода не определяют per-type поле и timezone all-day date.
   Приведённая выше фактическая семантика должна быть учтена следующим UI; нельзя подписывать период как
   «срок задачи», «дата взаимодействия» или «пересечение периода» без отдельного контрактного решения.

Серверные исправления по этим ISSUE в scope 9.1 не входят. Полное соответствие OpenAPI не заявляется.

## Использование следующим этапом

```csharp
var filters = new DesktopSearchFilters(
    types: [DesktopSearchType.Task, DesktopSearchType.Project],
    projectIds: [projectId], from: fromInstant, to: toInstant, limit: 100);

// Existing hub handles invalidation, generation guards and cursor lifetime.
hub.SearchFilters = filters;
hub.SearchQuery = text;
await hub.SearchCommand.ExecuteAsync();
// Explicit next page, only when HasMoreResults:
await hub.LoadMoreCommand.ExecuteAsync();

// Direct consumers must retain query + the same immutable filters with NextCursor:
var first = await client.SearchAsync(text, filters, null, cancellationToken);
// Pass Succeeded.NextCursor for page two; after any query/filter change start with null.
```

Замена SearchFilters немедленно очищает cursor/результаты, отменяет текущий запрос и увеличивает generation;
поиск запускается явно SearchCommand. Опоздавший ответ не применяется. Объект фильтров неизменяемый,
мутировать исходный список ID после его создания безопасно. Новые WPF controls не добавлены;
существующие palette и presentation-фильтры не переделаны.
Старые SearchAsync overload сохранены. Default implementation нового interface overload делегирует старому
для пустых фильтров; Personal и старые тестовые адаптеры отклоняют непустые серверные фильтры явно.
DTO DesktopSearchResult, NextCursor, authenticated executor и GET endpoint сохранены.

## Проверка

Добавлено 44 случая в DesktopSearchFilterTests.cs: пустые фильтры/старый overload, все type tokens,
комбинации всех параметров, дедупликация/copy, URL encoding, UTC/open/equal/reversed dates,
границы limit, некорректные enum/ID/count, hasFiles incompatibility, NextCursor,
смена фильтра, cancellation/late response, 401/403/400/422/410, network failure, legacy adapter.
Тестовый auth fixture дополнен реалистичным отказом refresh, чтобы проверить 401 через existing executor.
Точные результаты и ограничения приведены в итоговом validation report в outputs.
