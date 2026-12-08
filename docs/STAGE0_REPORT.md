# RadioTray — отчёт по Этапу 0 «Остановка зависаний», ревизия 2

**Дата:** 8 декабря 2026
**Ветка:** `arena/6c8cbc2e-radiotray` (базовый коммит `a6e24c0`, ветка не переключалась)
**Основание:** `docs/AUDIT_2026-12-08.md`, пункты D-01, D-02, D-03, D-15, D-17
**Опубликованная ревизия 1:** коммит `c42f647` («Stop interface freezes caused by logging (stage 0)»)
**Ревизия 2 (этот документ):** правки после ревью — в рабочем дереве, коммит и push не выполнялись

Документ описывает **то, что код делает сейчас**. Ревизия 1 описывала предполагаемое поведение
(блокирующая очередь `BlockingCollection`, безусловное `e.Handled = true`, `CloseWriter()` после
неудачного `Join`); эти утверждения удалены, а не переформулированы.

---

## 0. Главное, что нужно знать перед проверкой

> **Сборка и тесты в среде работы не запускались.** Здесь нет .NET SDK, Mono, MSBuild и csc;
> проект — `net48` + WPF + нативные LibVLC x64 (только Windows). Всё, что заявлено ниже, проверено
> **статически**: чтение кода, сверка имён и сигнатур по всем местам вызова, контроль баланса
> скобок и объявлений. Утверждения о поведении, которые нельзя подтвердить чтением кода
> (реальная пропускная способность диска, поведение WPF при завершении), помечены как ожидаемые.

Проверка на вашей машине:

```powershell
# тесты прикладного слоя: 32 теста журналирования
dotnet test tests\RadioTray.Application.Tests\RadioTray.Application.Tests.csproj

# вся сборка (предупреждения как ошибки)
msbuild RadioTray.sln /p:Configuration=Debug /p:Platform=x64 /warnaserror

# запуск прототипа
src\RadioTray.Prototype\bin\x64\Debug\net48\RadioTray.Prototype.exe
```

---

## 1. Пять замечаний ревью и что именно исправлено

| № | Замечание | Фактическое исправление | Где | Чем подтверждается |
|---|---|---|---|---|
| 1 | `BlockingCollection.TryAdd()` отбрасывал **новое** сообщение, приоритетов не было | Ограниченная **неблокирующая** очередь `PrioritizedLogQueue` с двумя FIFO: важные (`>= Warning`) и диагностические. При переполнении вытесняется старейшая диагностическая запись; важные записи диагностикой не вытесняются никогда. Счётчики потерь делятся на важные и диагностические | `Logging/PrioritizedLogQueue.cs` (новый), `RotatingLogFileWriter.TryEnqueue` | `Queue_ImportantEntriesAreNotEvictedByDiagnosticFlood`, `Queue_DropsOldestDiagnosticInsteadOfNewest`, `Queue_DequeuesImportantBeforeDiagnostic`, `Queue_CountsEveryLoss` |
| 2 | `e.Handled = true` ставился безусловно — приложение продолжало работу после любого исключения | Приложение **не продолжает** работу: исключение пишется напрямую в файл, однократно уведомляется пользователь, запрашивается управляемое завершение с кодом 1. `e.Handled` присваивается **только** из `FatalExceptionPolicy.ShouldSuppressFrameworkDialog` и только чтобы WPF не показал свой диалог поверх управляемого завершения. Резервный путь (политики нет) тоже запрашивает завершение | `Diagnostics/FatalExceptionPolicy.cs` (новый), `App.xaml.cs` | `FatalPolicy_WritesErrorAndRequestsShutdownOnce`, `FatalPolicy_RegistersRepeatedErrorsWithoutSecondShutdown`, `FatalPolicy_SuppressesFrameworkDialogOnlyToShutDown` |
| 3 | `AppDomain.UnhandledException` вызывал обычные `Write()`/`Flush()` | Только аварийный путь: `FatalExceptionPolicy.LogEmergency` → `LogPipeline.WriteEmergency` → `RotatingLogFileWriter.WriteEmergency` (`File.AppendAllText` под `lock`, без очереди, без `Flush`). Повторные исключения регистрируются, новых запросов завершения не порождают | `FatalExceptionPolicy.LogEmergency`, `App.xaml.cs` | `FatalPolicy_LogEmergencyDoesNotRequestShutdown`, `Pipeline_EmergencyWriteReachesFile` |
| 4 | После `Join(5 с)` вызывался `CloseWriter()`, даже если поток ещё работал | Писатель и примитивы синхронизации освобождаются **только** после фактической остановки потока. При тайм-ауте объект помечается `WorkerAbandoned`, ничего не закрывается и не освобождается, поток дорабатывает очередь и закрывает файл сам в своём `finally`. Ожидание ограничено `ShutdownTimeout` | `RotatingLogFileWriter.Dispose` / `WorkerLoop` | `Writer_DisposeCompletesWhenWorkerFinishes`, `Writer_DisposeAbandonsWorkerAfterTimeoutWithoutRaces`, `Writer_EnqueueDoesNotBlockCaller` |
| 5 | Тесты и отчёт описывали не то поведение | Добавлено 13 тестов на приоритет, неблокирующую запись, безопасное завершение и тайм-аут писателя; добавлен тест разбора `shutdowntimeoutseconds`; все старые тесты приведены к новому API. Отчёт переписан | `LogPriorityAndFailureTests.cs` (новый), `LoggingTests.cs`, этот документ | список в §6 |

---

## 2. Как устроен журнал после ревизии 2

Два независимых ограниченных звена; единственная точка входа для приложения — `LogPipeline`.

```
поток LibVLC / UI / фоновые задачи
        │  Write(level, source, message)      — не блокирует, не бросает
        ▼
LogPipeline ──► BoundedLogBuffer (окно)         ёмкость 1024 записи, FIFO, вытесняется старейшая
        └────► PrioritizedLogQueue (файл)       ёмкость 4096, важные раньше диагностических
                        │  AutoResetEvent + опрос 50 мс
                        ▼
              поток "RadioTray.LogWriter"  ──► StreamWriter → prototype.log (+ ротация по 4 МБ, 3 файла)
```

**Инварианты очереди файла** (`PrioritizedLogQueue`):

- `TryEnqueue` никогда не ждёт места и возвращает `false` только если отброшена **сама** добавляемая запись (все места заняты важными сообщениями и новая запись диагностическая);
- при переполнении сначала вытесняется старейшая **диагностическая** запись — и для важных, и для диагностических новых записей;
- если важных записей больше ёмкости, вытесняется старейшая важная — это единственный случай потери важных записей;
- `TryDequeue` отдаёт сначала все важные записи в порядке добавления, затем диагностические: ошибка, возникшая во время шторма отладочных сообщений, попадёт в файл раньше их остатка;
- `Count + DroppedCount == число попыток добавления` — каждая запись либо в очереди, либо посчитана потерянной.

**Счётчики потерь** (отражают фактические потери, а не попытки):

| Счётчик | Что означает |
|---|---|
| `LogPipeline.DroppedCount` | потери буфера окна + потери очереди файла + записи, пришедшие после отключения файла |
| `LogPipeline.DroppedImportantCount` | важные записи, не попавшие в файл (вытеснение + отключение записи) |
| `LogPipeline.DroppedDiagnosticCount` | диагностические записи, не попавшие в файл |
| `LogPipeline.IsShutdownCompleted` | поток писателя штатно завершился и файл закрыт |
| `LogPipeline.WorkerAbandoned` | поток не успел остановиться за `ShutdownTimeout` и был оставлен |

Запись сообщения проходит через `try/catch`: сбой журналирования не влияет на воспроизведение.

---

## 3. Необработанные исключения: фактическое поведение

| Событие | Что делает приложение | Кто пишет в файл |
|---|---|---|
| `DispatcherUnhandledException` (поток UI) | `FatalExceptionPolicy.Handle`: аварийная запись → однократный `MessageBox` с путём журнала → `Dispatcher.BeginInvoke(Shutdown(1))`. Приложение **закрывается**, работа не продолжается | `LogPipeline.WriteEmergency` (в обход очереди) |
| `AppDomain.UnhandledException` (процесс уже завершается) | Ничего не запрашивает и не сбрасывает: только запись | `LogPipeline.WriteEmergency` |
| `TaskScheduler.UnobservedTaskException` | Не считается фатальным: запись через обычный `Write` и `SetObserved()` | обычная очередь |
| Политика ещё не создана (сбой на старте) | Резервный путь: `Trace` + `LogFailure` и `RequestSafeShutdown()` — завершение запрашивается и здесь | `LogPipeline.Write` / `Trace` |

Детали, важные для проверки:

- `e.Handled = _fatalPolicy.ShouldSuppressFrameworkDialog` — единственное место, где исключение «помечается обработанным», и только потому, что завершение уже запрошено; рядом стоит комментарий с обоснованием. Если политика недоступна, `e.Handled = true` ставится вместе с `RequestSafeShutdown()`, то есть тоже не означает «продолжаем работу».
- Завершение идёт через `Application.Shutdown(1)`, а не через `Environment.Exit`: WPF закрывает окна, трей-иконка освобождается в `MainWindow.Close`, журнал закрывается в `OnExit`.
- Повторные исключения во время завершения: `Handle` увеличивает `HandledCount`, пишет запись, но **не** запрашивает завершение второй раз и не показывает второе окно.
- Сбой `MessageBox` или самого `RequestSafeShutdown` перехватывается: политика возвращает `true` (завершение запрошено) независимо от сбоя уведомления.
- `WriteEmergency` не бросает исключений: путь, каталог, `IOException`, `ObjectDisposedException` — всё внутри `try/catch`; строка обрезается до 64 КБ, текст исключения — до 8 КБ.
- Ожидаемое (проверяется вручную, см. §7): после исключения в обработчике кнопки приложение закрывается с кодом 1, в журнале остаётся строка `[ERR]` со стеком, и **до** закрытия файла она уже на диске.

---

## 4. Остановка писателя: что именно происходит

```
Dispose()
 ├─ _disposed = true; _shutdownRequested = true; Signal()
 ├─ worker.Join(ShutdownTimeout)                    // по умолчанию 2 с, границы 100 мс … 10 с
 │
 ├─ Join успешен (обычный случай)
 │   ├─ _shutdownCompleted = true
 │   ├─ CloseWriter()                               // поток уже вышел, гонки нет
 │   └─ освобождение AutoResetEvent / ManualResetEventSlim
 │
 └─ Join не успешен (диск или очередь не отвечают)
     ├─ _workerAbandoned = true; Trace-предупреждение
     ├─ писатель НЕ закрывается, примитивы НЕ освобождаются
     └─ поток сам дорабатывает очередь, сбрасывает файл и закрывает его в finally
```

- Поток писателя всегда завершает работу блоком `finally`: `CloseWriter()` → `_shutdownCompleted = true` → `_flushCompleted.Set()` (в `try/catch` на случай, если примитив уже освобождён). Поэтому «оставленный» поток не оставляет открытый файл после своего выхода.
- `TryEnqueue` после `Dispose` возвращает `false` и учитывает запись как потерянную, а не пишет в закрытый файл.
- `Flush(timeout)` возвращает `false`, если запись отключена, писатель остановлен или не ответил за `timeout`; он не бросает исключений и не ждёт бесконечно.
- Бюджет времени при выходе (значения по умолчанию): `MainWindow.Close` → `Flush(2 с)`; затем `App.OnExit` → `LogPipeline.Dispose` → `Flush(ShutdownTimeout)` + `Join(ShutdownTimeout)`. Верхняя граница ≈ 6 с **только** если диск уже не отвечает; при нормальной работе очередь пуста и закрытие занимает единицы миллисекунд.
- Раньше сброс выполнялся дважды (`Flush` в `OnExit` + `Flush` внутри `Dispose`) — лишнее ожидание убрано, теперь бюджет задаётся одним параметром `shutdowntimeoutseconds`.

---

## 5. Настройки и диагностический режим

Файл: `%LOCALAPPDATA%\RadioTray\diagnostics.txt`; переменная среды `RADIOTRAY_DIAGNOSTICS` имеет приоритет.

| Ключ | По умолчанию | Пределы (`Normalize`) | Назначение |
|---|---|---|---|
| `diagnostics` | выкл. | `on/off/1/0/debug/trace` | подробный режим: уровень `Debug`, LibVLC — `Trace` |
| `level` | `info` | `trace…error` | порог файла и окна |
| `maxvisuallines` | 300 | 50…5000 | сколько строк остаётся в окне |
| `visualbatchsize` | 200 | 25…1000 | записей за один тик окна (250 мс) |
| `maxfilemb` | 4 | 0,0625…1024 | размер файла до ротации |
| `maxrotatedfiles` | 3 | 0…20 | сколько ротированных файлов хранится |
| `flushseconds` | 1 | 0,1…30 | период сброса на диск |
| `shutdowntimeoutseconds` | **2** | **0,1…10** | **сколько ждать остановки писателя при закрытии** |

Порог LibVLC: в обычном режиме — `Warning` (только предупреждения и ошибки), в диагностическом — `Trace`.
Порог применяется в колбэке LibVLC **до** постановки в очередь, поэтому отфильтрованные строки не занимают ни память, ни диск.

---

## 6. Тесты (32; в среде без SDK не запускались)

`tests/RadioTray.Application.Tests/LoggingTests.cs` — 19 тестов (18 прежних + разбор тайм-аута):

- буфер окна: ёмкость, порядок, пакетная выдача, конкурентная запись;
- настройки: тихий режим по умолчанию, разбор файла, переменная среды, безопасный откат при мусоре, `Settings_ShutdownTimeoutIsParsedAndBounded` (2 с по умолчанию, 5 с из файла, нижняя граница 100 мс, верхняя 10 с);
- формат записи;
- писатель: запись в файл, ротация и предел числа файлов, `Flush` ждёт очередь, `Dispose` дописывает остаток, недоступный путь отключает запись без исключений;
- конвейер: фильтрация по уровню, ограничение пачки, отсутствие исключений после `Dispose`, аварийная запись доходит до файла, счётчик потерь буфера.

`tests/RadioTray.Application.Tests/LogPriorityAndFailureTests.cs` — 13 новых тестов:

| Тест | Что доказывает |
|---|---|
| `Queue_ImportantEntriesAreNotEvictedByDiagnosticFlood` | 5 ошибок выживают при 5000 диагностических записей в очереди на 8 мест; `DroppedImportantCount == 0` |
| `Queue_DropsOldestDiagnosticInsteadOfNewest` | при переполнении теряется старейшая строка, а не новая |
| `Queue_DequeuesImportantBeforeDiagnostic` | порядок выдачи: важные раньше диагностических |
| `Queue_CountsEveryLoss` | `Count + DroppedCount == 500`, сумма важных и диагностических потерь равна общей |
| `Writer_EnqueueDoesNotBlockCaller` | 50 000 добавлений в очередь на 64 места укладываются в 2 с, очередь не растёт выше ёмкости, после `Flush` выполняется `WrittenCount + DroppedCount == 50 000` |
| `Writer_DisposeCompletesWhenWorkerFinishes` | штатное закрытие: `IsShutdownCompleted`, `WorkerAbandoned == false`, все 200 строк на диске |
| `Writer_DisposeAbandonsWorkerAfterTimeoutWithoutRaces` | `shutdownTimeout = 1 мс` и 20 МБ в очереди: `Dispose` возвращается быстрее 5 с, `WorkerAbandoned == true`, `IsShutdownCompleted == false`, повторные `TryEnqueue`/`Flush` безопасно возвращают `false`, затем «оставленный» поток сам дорабатывает очередь и выставляет `IsShutdownCompleted` |
| `FatalPolicy_WritesErrorAndRequestsShutdownOnce` | исключение записано в файл (`[ERR]` + текст), завершение запрошено один раз, пользователь уведомлён один раз |
| `FatalPolicy_RegistersRepeatedErrorsWithoutSecondShutdown` | второе исключение регистрируется, но завершение не запрашивается повторно |
| `FatalPolicy_SurvivesNotificationAndShutdownFailures` | исключения в уведомлении и в запросе завершения не отменяют политику |
| `FatalPolicy_LogEmergencyDoesNotRequestShutdown` | путь `AppDomain` пишет только журнал и не управляет завершением процесса |
| `FatalPolicy_WorksAfterPipelineDisposed` | журнал уже закрыт — завершение всё равно запрашивается |
| `FatalPolicy_SuppressesFrameworkDialogOnlyToShutDown` | подавление диалога WPF возможно только вместе с запрошенным завершением, а не вместо него |

Помощник `TestLogDirectory` (временный каталог, 10 попыток удаления) вынесен в отдельный файл; дублирующий `TemporaryLogDirectory` из `LoggingTests.cs` удалён.

---

## 7. Статическая проверка: что и как проверялось

| Проверка | Метод | Результат |
|---|---|---|
| Баланс `{}`, `()`, `[]` во всех изменённых и новых файлах (9 файлов), с исключением строк, комментариев и литералов | скрипт | 0 расхождений |
| Отсутствие остатков прежнего решения | поиск `BlockingCollection`, `TryAdd(` по всем `.cs` | не найдено |
| Все места вызова `Flush` вне слоя журналирования | поиск по `src` и `tests` | 2 места (`MainWindow` — закрытие окна; политика отсутствует), оба используют возвращаемый `bool` как оператор |
| Сверка сигнатур, использованных тестами, с реализацией | построчный просмотр публичных членов `PrioritizedLogQueue`, `RotatingLogFileWriter`, `LogPipeline`, `FatalExceptionPolicy`, `TestLogDirectory` | члены и типы совпадают, включая `out LogEntry?`, `long`-счётчики, `Action<Exception?>?` |
| Настройки проекта под новые аннотации | `csproj`: `RadioTray.Application` — `netstandard2.0`, `LangVersion latest`, `Nullable enable`; тесты — `net10.0`, `Nullable enable`; прототип — `net48`, `Nullable disable` | новые файлы с `?` находятся только в `Application` и тестах; в `App.xaml.cs` аннотаций нет |
| Волатильность флагов, читаемых из другого потока (`_disposed`, `_shutdownCompleted`, `_workerAbandoned`, `_shutdownRequested`, `_enabled`) | просмотр объявлений | все `volatile`; счётчики — `Interlocked`/под `lock` |
| Отсутствие блокирующих вызовов в пути записи сообщения | просмотр `LogPipeline.Write`, `RotatingLogFileWriter.TryEnqueue`, `PrioritizedLogQueue.TryEnqueue` | нет `Wait`, `Join`, `Thread.Sleep`, ввода-вывода под общей блокировкой |
| Отсутствие `Dispatcher` в слое журналирования | поиск по `Application/Logging`, `Application/Diagnostics` | не найдено |

**Чего статическая проверка не доказывает:** компилируемость, реальную пропускную способность диска, поведение WPF-диалогов при завершении, фактические цифры потерь на конкретной машине. Эти пункты закрывает прогон `dotnet test` и ручной сценарий ниже.

---

## 8. Ручная проверка (10 минут)

1. **Нагрузка и отзывчивость.** Включить длинный поток или MP3 на 30+ минут. Ожидается: громкость и пауза реагируют мгновенно, окно не «залипает», в окне не более ~400 строк (300 + гистерезис 100), `prototype.log` остаётся в пределах 4 МБ × 4 файла.
2. **Тихий режим.** Без `RADIOTRAY_DIAGNOSTICS` в журнале почти нет строк LibVLC: проходят только `[WRN]` и `[ERR]`.
3. **Диагностический режим.** `set RADIOTRAY_DIAGNOSTICS=1` → подробный журнал; после `maxfilemb` появляется `prototype.1.log`, число файлов не растёт выше `maxrotatedfiles + 1`.
4. **Выход.** «Выход» из трея: окно закрывается, последняя строка журнала — о сбросе, процесс завершается. При нормальном диске — без заметной задержки.
5. **Необработанное исключение (изменённое ожидание).** Временно добавить `throw new InvalidOperationException("тест")` в обработчик кнопки, собрать, нажать кнопку. Ожидается: сообщение о критической ошибке с путём журнала → приложение **закрывается** (код выхода 1) → в `prototype.log` строка `[ERR]` со стеком, записанная до закрытия файла. Прежнее ожидание «приложение остаётся живым» **недействительно**.
6. **Повторное исключение во время завершения.** Ожидается одна запись в журнале на каждое исключение, одно окно сообщения, одно завершение.
7. **Недоступный журнал.** Сделать `%LOCALAPPDATA%\RadioTray\prototype.log` недоступным (каталог только для чтения): приложение работает, запись в файл отключается, в окне остаётся визуальный журнал, воспроизведение не страдает.

---

## 9. Соответствие критериям приёмки

| Критерий | Как обеспечено | Статус |
|---|---|---|
| Обычное воспроизведение не создаёт чрезмерной нагрузки журналированием | `LibVLC(diagnosticsEnabled, …)`, порог `Warning` для LibVLC до постановки в очередь, одна запись на сообщение | по коду; цифры — при прогоне |
| Визуальный журнал не растёт бесконечно | буфер на 1024 записи + обрезка по индексу строки до 300 (+100 гистерезис) | по коду и тестам буфера |
| Запись файла не блокирует интерфейс | выделенный поток, `TryEnqueue` без ожидания, общий `_writerSync` и тот же `StreamWriter`; после закрытия — отдельный `FileStream` append | по коду; тест `Writer_EnqueueDoesNotBlockCaller` |
| Длительное воспроизведение не ухудшает отзывчивость | ёмкости ограничены, ротация по размеру, обрезка O(1) по строкам | по коду |
| Ошибки приложения диагностируются | три обработчика исключений, аварийная запись в обход очереди, счётчики потерь, `Failure`/`WorkerAbandoned` | по коду и тестам политики |

---

## 10. Изменённые файлы ревизии 2

Новые:

- `src/RadioTray.Application/Logging/PrioritizedLogQueue.cs` — ограниченная очередь с приоритетом и раздельными счётчиками потерь;
- `src/RadioTray.Application/Diagnostics/FatalExceptionPolicy.cs` — политика обработки необработанных исключений;
- `tests/RadioTray.Application.Tests/LogPriorityAndFailureTests.cs` — 13 тестов ревизии;
- `tests/RadioTray.Application.Tests/TestLogDirectory.cs` — общий помощник временного каталога.

Изменённые:

- `src/RadioTray.Application/Logging/RotatingLogFileWriter.cs` — без `BlockingCollection`; приоритетная очередь, `shutdownTimeout`, `WorkerAbandoned`, `IsShutdownCompleted`, безопасный `Dispose`, аварийная запись;
- `src/RadioTray.Application/Logging/LogPipeline.cs` — новые счётчики и состояние, передача `ShutdownTimeout`, ограниченный сброс при `Dispose`;
- `src/RadioTray.Application/Logging/LogSettings.cs` — `ShutdownTimeout` (`shutdowntimeoutseconds`, 100 мс…10 с);
- `src/RadioTray.Prototype/App.xaml.cs` — политика завершения, `AppDomain` только через аварийную запись, однократное уведомление, `Shutdown(1)`, единый `Dispose` в `OnExit`;
- `tests/RadioTray.Application.Tests/LoggingTests.cs` — переход на новый API, общий помощник каталога, тест `shutdowntimeoutseconds`.

Не изменялись: `MainWindow.xaml` и другие XAML, схема и содержимое БД, архитектура воспроизведения (`LibVLC`/`MediaPlayer`/`Stop()`), `LibVlcLogBridge.cs`, `BoundedLogBuffer.cs`, `LogLevel.cs`, `LogEntry.cs`, `MainWindow.xaml.cs`.

---

## 11. Что осталось за рамками

- `Stop()` под `_playbackGate` без тайм-аута (D-04) и обращение к `MediaPlayer` с UI без шлюза (D-05) — этап 1 (`IPlaybackService`).
- N+1 в библиотеке (D-06), освобождение `Media` (D-07), слияние станций по первому URL (D-08), сравнение URL (D-09), `Cache=Shared` + WAL (D-16) — следующие этапы по аудиту.
- Запись в журнал из самой политики при отказе диска: строка может потеряться, остаётся `Trace`. Это осознанное ограничение: аварийный путь не должен зависеть от исправности того, что отказало.

---

## 12. Ревизия 3: исправление аварийной записи и результаты проверки

Ревизия 3 устраняет пять ошибок, обнаруженных при первом локальном прогоне тестов на Windows.

### Что было исправлено

1. **Аварийная запись при открытом журнале.** Раньше `WriteEmergency` вызывал `File.AppendAllText`, пока фоновый `StreamWriter` уже держал тот же файл открытым. На Windows это приводило к конфликту совместного доступа; исключение проглатывалось, а аварийная строка терялась. Теперь обычная и аварийная запись используют общий `_writerSync`: при активном писателе аварийная строка записывается через тот же `StreamWriter` с немедленным `Flush`.
2. **Синхронизация ротации.** Обычная запись, сброс буфера, аварийная запись и операции открытия/закрытия защищены одним шлюзом. Ротация целиком выполняется внутри этой блокировки, поэтому аварийная строка не может попасть в промежуток между закрытием старого файла и открытием нового.
3. **Аварийная запись после закрытия.** Если `StreamWriter` уже закрыт, `WriteEmergency` выполняет отдельный append через `FileStream` с `FileShare.ReadWrite`. Этот путь используется после `Dispose` и после штатного завершения фонового потока.
4. **Чтение журнала в тестах.** Четыре теста открывали файл через `File.ReadAllText`/`File.ReadAllLines`, пока писатель продолжал держать его открытым. Это было ограничением тестового читателя, а не причиной для закрытия рабочего журнала. В `TestLogDirectory` добавлены `ReadAllTextShared` и `ReadAllLinesShared`, открывающие файл с `FileShare.ReadWrite`.
5. **Новые регрессионные проверки.** Добавлены тесты аварийной записи при активном писателе, после `Dispose` и при конкурентной обычной/аварийной записи.

### Фактические результаты на Windows

| Проверка | Результат |
|---|---|
| `dotnet test tests\\RadioTray.Application.Tests\\RadioTray.Application.Tests.csproj --configuration Debug --no-restore` | **41/41 пройдено**, 0 ошибок |
| `dotnet test RadioTray.sln --configuration Debug --no-restore` | **98/98 пройдено**, 0 ошибок: Core — 6, Application — 41, Persistence — 8, Discovery — 43 |
| `dotnet msbuild RadioTray.sln /p:Configuration=Debug /p:Platform=x64 /warnaserror` | **Успешно**, 0 ошибок; предупреждения также считались ошибками |

Результаты относятся к локальной Windows-сборке ревизии 3. Они заменяют прежнюю пометку о том, что тесты не запускались в среде без SDK. Сборка приложения была проверена; ранее запущенный экземпляр приложения не закрывался.

### Затронутые файлы ревизии 3

- `src/RadioTray.Application/Logging/RotatingLogFileWriter.cs` — общий шлюз записи/сброса/ротации и безопасный аварийный append.
- `tests/RadioTray.Application.Tests/TestLogDirectory.cs` — совместное чтение открытого журнала.
- `tests/RadioTray.Application.Tests/LoggingTests.cs` — проверки аварийной записи до и после закрытия.
- `tests/RadioTray.Application.Tests/LogPriorityAndFailureTests.cs` — конкурентная проверка обычной и аварийной записи.

Ревизия не меняет воспроизведение, обнаружение станций, базу данных, интерфейс или пользовательские файлы.
