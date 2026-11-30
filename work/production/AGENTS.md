# Task production: карта кода и проверки

Все пути ниже относительно `work/production/`, если явно не указан корень репозитория. Сохранять правила корневого AGENTS.md; этот файл уточняет работу с production-кодом.

## Куда идти

| Задача | Начальный путь |
|---|---|
| Доменные правила | `src/Task.Domain/`, затем `tests/Task.Tests/` |
| Прикладные сценарии, календарь, файлы, аудит, безопасность | `src/Task.Application/` |
| Хранение данных, identity, PostgreSQL | `src/Task.Infrastructure/` |
| HTTP API, авторизация, задачи, пользователи | `src/Task.Api/Program.cs`, затем соответствующий каталог в `src/Task.Api/` |
| Запуск WPF и общая оболочка | `src/Task.Desktop/App.xaml`, `src/Task.Desktop/MainWindow.xaml` и связанные `.cs` |
| Экран или взаимодействие WPF | `src/Task.Desktop/Views/`, `ViewModels/` либо тематический каталог: `Personal/`, `Projects/`, `Tasks/`, `Calendar/`, `Administration/`, `Work/` |
| Общие стили и конвертеры | `src/Task.Desktop/Resources/`, `Converters/` |
| Фоновые процессы и служебные приложения | `src/Task.Worker/`, `src/Task.DatabaseMigrator/`, `src/Task.BackupAgent/` |
| Проверки UI и процессов | `tests/Task.Desktop.Tests/`, `tests/Task.ServiceHosts.Tests/` |
| Сценарные проверки и эксплуатация | Нужный `verification/Test-*.ps1`, документ из `docs/` или конкретный путь в `deployment/` |

Искать сначала в выбранном модуле; после нахождения символа переходить к его определению и ссылкам. Документы из `docs/` выбирать по теме. Не читать весь `design-qa.md`, `evidence/` или историю пакетов ради обычной правки.

## Команды и выбор проверки

Рабочая директория для команд: `work/production`. Нужен .NET SDK 10; WPF-сборка и desktop-тесты требуют Windows. Команды взяты из проектов и `.github/workflows/ci.yml` в корне репозитория.

- Узкая проверка доменного изменения, пример существующего класса: `dotnet test tests/Task.Tests/Task.Tests.csproj --configuration Release --filter "FullyQualifiedName~TaskAggregateTests"`. Для другой правки выбирать её тестовый класс/сценарий; не выполнять этот пример автоматически.
- Для UI выбирать аналогичный фильтр в `tests/Task.Desktop.Tests/Task.Desktop.Tests.csproj`; для запуска служб — в `tests/Task.ServiceHosts.Tests/Task.ServiceHosts.Tests.csproj`.
- Проверка архитектурных границ при изменении зависимостей проектов: `./verification/Test-ProjectBoundaries.ps1`.
- Общие проверки CI при сквозных изменениях или перед релизом: `./verification/Test-DependencyAudit.ps1`, затем `dotnet format whitespace Task.sln --verify-no-changes --no-restore`, `./verification/Test-ProjectBoundaries.ps1`, `dotnet build Task.sln --configuration Release --no-restore`, `dotnet test Task.sln --configuration Release --no-build --no-restore`.

`--no-restore` применять только после успешного restore/audit актуальных зависимостей. `--no-build` использовать только после успешной сборки текущего кода в той же конфигурации; иначе можно проверить старые бинарные файлы.

PostgreSQL-интеграции, контейнеры, security, TLS и визуальную/UIA-проверку запускать по затронутому сценарию и требованиям CI. Они требуют своего окружения; успешный unit-тест не заменяет их. Не запускать релизные скрипты упаковки для обычной правки инструкций. Для одного документа достаточно проверки путей, команд по исходным конфигурациям и diff.

Корневой dashboard проверяется отдельными `npm run dashboard:*` из корня. Прототип — командами из `work/stage_5_prototype/package.json`; не применять их вместо проверки production.

## Перед завершением

Проверить diff только своей задачи, сохранить чужие незавершённые изменения, указать выполненные проверки и ограничения. Если команды, пути или границы модулей изменились, обновить затронутую часть этого файла. Не добавлять сюда журнал задач, логи и общие руководства по .NET/WPF.
