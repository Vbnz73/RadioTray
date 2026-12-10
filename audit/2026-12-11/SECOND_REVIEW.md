# Второй независимый технический аудит RadioTray

**Дата проверки:** 11 декабря 2026 г.
**Исходный проект:** `work/prototype-libvlc`, базовый коммит `517dd8f27605cd59d5bbd1074db4e8ce21a346d9`
**Предыдущий аудит:** коммит `0f92e62f5a0bc4da1396fe91b148b9ec1c579224`; доступная локальная рабочая ветка сессии — `arena/019cca20-radiotray`.
**Проверенная ревизия кода:** содержимое коммита `0f92e62f5a0bc4da1396fe91b148b9ec1c579224`.
**Граница изменений:** добавлен только этот отчёт. Исходники, тесты, миграции и пользовательская база RadioTray не изменялись.

## Резюме

1. **RT-AUD-001 — Cleanup и воспроизведение:** гонка подтверждается структурой кода: `Cleanup()` синхронно останавливает и освобождает объекты LibVLC на UI-потоке, не входя в `_playbackGate`, которым сериализованы только Play/Stop. Параллельная операция может обратиться к экземпляру во время Dispose. Практический crash/use-after-dispose, UI deadlock и зависание не воспроизводились; последние два нельзя считать доказанными. Наименее рискованный путь — единый асинхронный shutdown, который закрывает вход новым командам, инвалидирует запросы, ждёт тот же gate в фоне, выполняет Stop/Dispose и затем закрывает окно через Dispatcher. Нужно включить в сериализацию также Pause/Volume и обработать потенциально бесконечно зависший нативный вызов.
2. **RT-AUD-002 — ASX:** стандартная цепочка с расширением `.asx` поддерживается по коду: `.asx` отображается в `StreamFormat.WPL`, WPL рекурсивно раскрывается. Подтверждено ограничение для вложенной ссылки без распознаваемого расширения: `PlaylistParser` не передаёт MIME, а движок решает, загружать ли вложенный URL, по формату, полученному только из URL. Вложенный документ не запрашивается. Дополнительно `video/x-ms-asf` не распознаётся как ASX MIME текущими проверками. Тестов полного ASX-обхода нет.
3. **RT-AUD-003 — DNS rebinding / SSRF:** имеется явный TOCTOU-риск между проверенным DNS-ответом и последующим подключением `HttpClientHandler`, который повторно разрешает hostname. Ручные редиректы заново валидируют следующий URL, а IPv4-mapped IPv6 нормализуется; это полезные меры, но не устраняет TOCTOU. Эксплойт не воспроизводился и подтверждённая уязвимость не заявляется. IPv6-фильтр допускает несколько специальных диапазонов; одновременно некоторые блокировки чрезмерно широки. `SocketsHttpHandler.ConnectCallback` нельзя считать прямой опцией для приложения, работающего на .NET Framework 4.8.
4. **RT-AUD-004 — SQLite v1→v2:** миграция сохраняет старые таблицы и связи, переносит station genres на каждый поток, создаёт stream favorites из предпочтительного либо первого по `rowid` потока и строит сайты из `station_sources`. In-memory эксперимент с SQL миграций прошёл на синтетической базе и подтвердил отсутствие нарушений FK; искусственная ошибка внутри транзакции откатила DDL/версию. Это эксперимент SQLite 3.40.1 через Python, не прогон приложения или `Microsoft.Data.Sqlite`. Обнаружены семантические неоднозначности: fallback `rowid` может выбрать не тот поток, который выбирает `SetFavorite`; избранная станция без потока не получает stream favorite; имя нового сайта миграция заполняет URL-ом; несколько source pages одной пары site/station сворачиваются до одной связи.
5. **Дополнительные проверки:** `[TestMethod]` статически подсчитано 104; автоматический прогон невозможен — в среде нет `dotnet`. Debug/Release binaries и `RadioTray2.zip` не найдены. `docs/PROTOTYPE_STATUS.md` содержит mojibake, не исправлялся. Предыдущий отчёт указывает `arena/independent-review-2026-12-11`, а опубликованные refs `arena/dbfe727d-radiotray` и `audit/second-review-2026-12-11` указывают на commit `0f92e62`; причина несоответствия не устанавливается по имеющимся данным.

## Методика и уровень доказательности

Проведён статический анализ исходников, миграций и тестов, сопоставление веточных refs и файлов в рабочей копии. Отдельно исполнены SQL-файлы v1 и v2 в **четырёх синтетических in-memory базах** средствами Python `sqlite3` (SQLite 3.40.1): успешный перенос и проверка внешних ключей, отдельная проверка rollback на искусственной ошибке, rollback именно после исполнения v2 SQL, и fixture для сопоставления fallback выбора потока. Никакой файл пользовательской базы не открывался.

Классификация утверждений в отчёте:

- **Подтверждено анализом кода** — следует из конкретной ветки исполнения или SQL.
- **Проверено экспериментально** — фактически исполнен ограниченный локальный сценарий; среда и границы приведены отдельно.
- **Проверено автоматическими тестами** — только при наличии реально выполненного тестового прогона. В этой проверке такого прогона нет.
- **Не проверено** — runtime-поведение, требующее Windows, .NET/LibVLC, сетевого окружения или отсутствующего артефакта.

Статический анализ и SQL-проба не являются полноценным runtime-тестированием приложения.

## RT-AUD-001 — гонка `Cleanup()` и воспроизведения

### Жизненный цикл и взаимодействие

В `MainWindow.xaml.cs` поля `_libVlc`, `_mediaPlayer` и `_currentMedia` создаются после фоновой инициализации LibVLC. `PlayCurrent()` запускает работу через `Task.Run`, ждёт `_playbackGate`, проверяет request ID, вызывает `StopCurrentMedia()`, создаёт `Media`, присваивает `_currentMedia` и вызывает `_mediaPlayer.Play(media)`; gate освобождается в `finally` (ориентировочно строки 297–365). `StopPlayback()` также ждёт этот gate (около 376–412). Это сериализует две фоновые операции друг с другом.

При выходе `ExitApplication()` выставляет `_allowExit = true` и немедленно вызывает `Close()`. В `Window_Closing`, когда `_allowExit` установлен, синхронно вызывается `Cleanup()` (около 426–450). `Cleanup()` вызывает `MediaPlayer.Stop()`, затем Dispose `Media`, `MediaPlayer` и `LibVLC` (около 465–519), **не ожидая `_playbackGate`**. Значит, gate не защищает от Dispose.

Возможен реальный сценарий гонки по структуре кода: фоновый Play уже прошёл начальную проверку и получил gate; UI продолжает обработчик закрытия и начинает Stop/Dispose. Между этими шагами Play может вызвать Stop, создать Media или вызвать Play на объекте, который одновременно останавливается/освобождается. Освобождение/обнуление полей не отменяет уже выполняющийся код. Равным образом ожидающий Stop не синхронизирован с Cleanup. Это **подтверждено анализом кода**, но не воспроизводилось как сбой native LibVLC.

Кроме того, `_allowExit` не проверяется в начале `PlayCurrent()` и `StopPlayback()`, `_initialized` не сбрасывается в Cleanup, а `TogglePause()` и обработчик изменения Volume синхронно обращаются к `MediaPlayer` вне `_playbackGate`. Эти операции нужно включить в shutdown-guard/сериализацию либо гарантированно отключить до освобождения. Завершение фоновой инициализации частично защищено проверкой `_allowExit`; сетевой discovery client и сервисы создаются после неё. Реальную гонку запуска на Windows не запускали.

### Закрытие окна, UI и повторный запрос

Обычный `Closing` без `_allowExit` отменяется и окно скрывается в трей; это не shutdown. При Exit очистка выполняется прямо в обработчике закрытия на UI-потоке. Здесь нет явного синхронного ожидания `_playbackGate`, поэтому **конкретный deadlock UI из-за gate не доказан**. Однако синхронные native `Stop()`/`Dispose()` и закрытие визуализатора могут задержать UI; `LogPipeline.Flush(TimeSpan.FromSeconds(2))` также способен блокировать завершение до двух секунд. Длительность и наличие зависания зависят от native/runtime поведения и не проверялись.

`Cleanup()` не представлен как общая Task завершения; повторные запросы закрытия не присоединяются к одной задаче. WPF обычно сериализует действия одного UI-потока, но кодом не обеспечен явный протокол reentrancy/idempotency на период asynchronous shutdown. Ранее запущенные операции могут продолжить работу после первого запроса закрытия. Повторное закрытие и callback после shutdown не тестировались.

В `Cleanup()` блок Stop/Dispose обёрнут одним `try`: если Stop или ранний Dispose бросит исключение, последующие Dispose могут быть пропущены. Минимальное исправление должно освобождать каждый ресурс через независимые `try/finally` или последовательные независимые попытки, чтобы единичный сбой не оставлял остальные нативные ресурсы неосвобождёнными.

### Оценка предлагаемого shutdown-подхода

Предложенный подход в целом минимизирует риск гонки:

1. Первый `Closing` отменяется, сразу устанавливаются shutdown-флаг и недействительный request ID; новые Play/Stop/Pause/Volume команды не принимаются.
2. Единственная shutdown Task ставится/назначается до первого `await`. Все повторные запросы присоединяются к ней.
3. Cleanup ожидает `_playbackGate` асинхронно вне UI-потока, останавливает активное воспроизведение, освобождает MediaPlayer/Media/LibVLC под тем же gate, затем освобождает gate.
4. После результата shutdown задача возвращается на UI Dispatcher, помечает окончательное закрытие и вызывает `Close()` один раз. Второй `Closing` не запускает Cleanup повторно.

**Что это исправляет:** взаимное выполнение Play/Stop и Dispose; старт новой команды после начала shutdown; повторное освобождение одним UI событием; блокирование UI при ожидании gate; позднее закрытие до окончания очистки. Инвалидация request ID работает лишь вместе с проверками ID и shutdown-флага **внутри gate и перед каждым новым использованием объектов**.

**Что может ухудшить/сломать:**

- Если `Wait()`/`WaitAsync()` синхронно вызывается на UI, UI может зависнуть; использовать async ожидание и не делать `.Wait()`/`.Result`.
- Если Play или Stop завис в native вызове, shutdown безопасно ждёт gate, но приложение может остаться открытым бесконечно. Нельзя «лечить» таймаутом параллельный Dispose: это возвращает исходную гонку. Нужна осознанная политика долгого ожидания/диагностики.
- Если shutdown выставлен, но какой-либо обработчик не проверяет флаг (Pause, Volume, Tray, callback), он всё ещё может обратиться к объектам. Все LibVLC-вызовы должны пройти через единый gate или быть недоступны.
- Освобождение до дренирования ранее поставленных работ либо освобождение вне gate сохраняет UAF-риск. Очередь Shutdown должна быть последней командой или pending-запросы должны стать безвредными.
- События LibVLC могут доставить UI callback после начала закрытия; нужны guard/отписка и обработка ошибки постановки в закрытый Dispatcher.
- Ошибка Stop не должна прервать Dispose остальных ресурсов; завершение задачи должно иметь определённый результат и всё равно возвращаться на Dispatcher.
- Повторные Closing должны ссылаться на одно поле Task, а не создавать независимые cleanup-задачи.

### Сценарии стресс-тестирования на Windows

Предлагаемые проверки, **не выполнялись**:

- Повторить сотни циклов быстрое Play → Stop → Play → Exit; включать закрытие на каждом из промежуточных этапов.
- Запустить сетевой поток с медленным/недоступным соединением, нажать Exit во время подключения, во время `_mediaPlayer.Play`, а также сразу после `MediaPlayer.Play`.
- Одновременное переключение Play и Pause/Volume, затем Exit; проверить, что после shutdown-флага новых native вызовов нет.
- Запустить из tray-команды Play/Stop/Exit и повторно запросить Exit до завершения общей shutdown Task.
- Запустить закрытие при незавершённой инициализации LibVLC и при инициализации библиотеки/discovery; проверить отсутствие утечек и создания ресурсов после завершения.
- В тестовой сборке ввести управляемые барьеры/задержки до/после взятия gate и перед Stop/Dispose; проверить инвариант «ни один вызов после Dispose» и что UI Dispatcher продолжает обрабатывать heartbeat.
- На Windows собирать необработанные исключения, dump при аварии и время от первого Closing до фактического закрытия. Проверить длительное зависание отдельно от deadlock; этот набор требует отдельного разрешения на тестовые изменения, которых в рамках аудита не делалось.

## RT-AUD-002 — вложенные ASX плейлисты

### Обычная `.asx → .asx → аудиопоток`

**Опровержение исходного утверждения о сломанной стандартной цепочке подтверждено анализом кода.** `HtmlDiscoveryParser.DetectFormat()` классифицирует путь `.asx` как `StreamFormat.WPL` (около строк 318–328). `RadioDiscoveryEngine.IsExpandablePlaylist()` включает WPL (около 332–336). `PlaylistParser` извлекает ASX `<entry><ref href=...>` и `<entryref href=...>` (примерно строки 91–133). Поэтому root `.asx` с `entryref` на nested `.asx` проходит рекурсивное обнаружение при `MaxPlaylistDepth` и `MaxRequests` в допустимых пределах.

Точная последовательность: корневой ASX загружается; `entryref` становится кандидатом stream с WPL по суффиксу URL; движок классифицирует его как вложенный плейлист и загружает его; nested ASX `<ref href="...live.mp3">` даёт конечный DirectAudio stream candidate. **Engine не обязан и обычно не будет загружать сам аудиопоток**: прямой URL добавляется в результат как endpoint. Поэтому тест полной цепочки должен ожидать HTTP-запросы к root и nested playlist и один кандидат с audio URL, а не обязательный запрос к mp3.

### MIME без расширения и передача Content-Type

`SafeHttpDiscoveryClient` сохраняет media type ответа в `DiscoveryHttpDocument.ContentType`; документ также хранит `FinalUri`. В `DiscoverUriAsync()` Content-Type используется для определения типа уже загруженного документа (`IsPlaylistContent`, `IsAudioContent`, `IsHtmlContent`). При root URL без расширения MIME может определить документ плейлистом, если он совпадает с условиями проверки.

Но при разборе ссылки **внутри плейлиста** `PlaylistParser.AddXmlEntry()` вызывает `DetectFormat(streamUri, string.Empty)`, то есть не передаёт MIME nested response (которого ещё нет). URL без `.asx` получает `StreamFormat.DirectAudio`; `ProcessCandidatesAsync()` не считает DirectAudio расширяемым и просто добавляет его в результат. Следовательно, движок не запрашивает вложенный URL и не получает его MIME. Это подтверждённый пробел для вложенной ссылки без расширения, а не дефект обычной `.asx`→`.asx` цепочки.

Есть дополнительная несовместимость MIME-алиасов: `IsPlaylistContent()` ищет `mpegurl`, `scpls`, `xspf`, `asx`, `smil`; `video/x-ms-asf` не совпадает. `DetectFormat()` для безсуффиксного URI понимает mpegurl/scpls, но не MIME с `asx`/`asf`. Поэтому root URL без расширения и `Content-Type: video/x-ms-asf` тоже может не распознаться; `application/x-asx` содержит `asx` и попадает в playlist-ветку, если URL уже загружен напрямую. MIME-проверки не унифицированы с форматом ASX/WPL.

### Parser и engine ограничения

- `HtmlDiscoveryParser` работает со статическим HTML, не исполняет JavaScript; отдельный JS parser только анализирует текст/известные шаблоны. Обход iframe ограничен глубиной `MaxIframeDepth`; число и глубина JS-модулей ограничены options.
- `PlaylistParser` поддерживает M3U, PLS и XML-пути XSPF (`playlist`), WPL/SMIL (`smil`) и ASX (`asx`). XML DTD запрещён, resolver отключён, `MaxCharactersInDocument = 512 KiB`; некорректный XML возвращает пустой результат. Поддержка не является универсальной реализацией всех диалектов ASX/WPL.
- `RadioDiscoveryEngine` ограничивает глубину плейлистов (по умолчанию 3), запросы за сеанс (60), размер плейлиста (1 MiB), использует `visited` по `AbsoluteUri`, а HLS не раскрывает как обычный каталог. URL редиректа рассматривается через финальный URI документа.
- Не распознанный/пустой плейлист даёт warning о том, что нет распознанных HTTP потоков; неизвестный тип документа даёт warning unknown content. Статические parser-тесты на ASX существуют, engine-fixture на полную цепочку и MIME nested URL отсутствуют.

### Предлагаемые автоматические fixtures

Не добавлялись и не выполнялись.

1. **Стандартная цепочка:** `https://radio.example.test/root.asx` (`video/x-ms-asf`) содержит `<entryref href="nested.asx"/>`; `nested.asx` содержит `<entry><title>Test Radio</title><ref href="https://audio.example.test/live.mp3"/></entry>`. Fake transport должен видеть два запроса (root, nested), результат — конечный `live.mp3`, nested playlist не выдаётся как аудио.
2. **Nested URL без расширения, MIME ASX:** root ASX содержит `<entryref href="/nested?id=7"/>`; fake ответ на этот URL имеет MIME `application/x-asx` и корректный ASX с audio ref. Ожидаемое желаемое поведение — второй playlist запрос и аудио-кандидат. Текущий код выдаст URL `/nested?id=7` как DirectAudio endpoint и не сделает второй запрос — тест должен зафиксировать пробел до исправления.
3. **MIME `video/x-ms-asf`:** direct root URL без `.asx` и nested URL без расширения с этим MIME; явно решить и закрепить, что этот зарегистрированный для ASX MIME поддерживается. Сейчас root detection его не распознаёт.
4. **Повреждённый XML:** nested `.asx` возвращает оборванный XML; движок не падает, даёт warning, не формирует ложный аудиокандидат.
5. **Неподдерживаемый XML:** вложенный `.asx` отдаёт well-formed `<unknown>` либо документ с неподходящим MIME/суффиксом; assert ожидаемый warning/no candidate и корректное поведение при глубине/цикле.
6. Дополнительно проверить относительные ссылки, query string и fragment, cycle `root→nested→root`, лимит глубины, лимит байт, Content-Type с параметрами, редирект на nested playlist.

## RT-AUD-003 — DNS rebinding, SSRF, IPv4/IPv6 и .NET Framework 4.8

### Текущий порядок и редиректы

`SafeHttpDiscoveryClient.GetAsync()` для каждого URL сначала вызывает `ValidatePublicHttpUriAsync(current)`, затем передаёт **исходный URI с hostname** в `HttpRequestMessage` и `HttpClient.SendAsync()`. `HttpClientHandler` настроен с `AllowAutoRedirect = false`, `UseProxy = false`; 301/302/303/307/308 обрабатываются вручную, `Location` разрешается относительно текущего URI, после чего цикл снова валидирует следующий адрес. Лимит редиректов применяется. Userinfo и не-HTTP(S) схемы запрещаются.

Для DNS hostname вызывается `Dns.GetHostAddressesAsync`; код проверяет, что получен хотя бы один адрес и каждый адрес проходит `IsPublicAddress`. Затем HTTP стек самостоятельно устанавливает соединение по hostname. Комментарий к классу прямо предупреждает, что .NET Framework повторно разрешает DNS при подключении. Между проверкой и connect остаётся TOCTOU; при смене DNS-ответа может быть использован адрес, не проверенный этой проверкой. Это **архитектурный риск, подтверждённый кодом**, не демонстрация работающего эксплойта.

Каждый ручной redirect валидируется отдельно, что препятствует простому редиректу на literal private IP/localhost, но не закрепляет разрешённый IP конкретного запроса. Любой из A/AAAA ответов непубличный — всё hostname запрещается; это безопасный fail-closed выбор ценой совместимости с mixed public/private DNS.

### Адресные семейства и края существующей фильтрации

**Проверено анализом кода:**

- Loopback, unspecified, IPv4 `0/8`, `10/8`, `127/8`, `169.254/16`, `172.16/12`, `192.168/16`, `100.64/10`, multicast/reserved `224/4` и выше блокируются; перечислены также отдельные документационные, benchmark и transition IPv4 ranges.
- IPv4-mapped IPv6 распознаётся и рекурсивно проверяется как IPv4; так mapped loopback/private не проходит.
- IPv6 loopback/unspecified, link-local, site-local, multicast, ULA `fc00::/7`, `2001:db8::/32`, часть `2001:0000::/23`, `2002::/16` и диапазон, начинающийся с `64:ff9b`, блокируются.
- В IPv6-ветке для всех прочих адресов функция возвращает `true`, а не проверяет принадлежность к глобально маршрутизируемому диапазону. Как минимум `100::/64` (discard-only), `2001:2::/48` (benchmarking), `2001:20::/28` (ORCHIDv2) и документационный `3fff::/20` не закрыты перечисленными условиями и могут пройти классификатор. Это показывает неполноту фильтра special-use, но само по себе не доказывает, что сеть маршрутизирует их к внутреннему ресурсу.
- IPv4 `192.0.0.0/24` блокируется целиком. Это консервативно, но шире некоторых globally reachable исключений из данного специального блока — возможны false positive.
- Условие для `64:ff9b` проверяет только первые 32 бита, то есть блокирует заметно более широкий `64:ff9b::/32`, чем конкретные NAT64 диапазоны; это также потенциальные false positive.
- Блокировка hostname с `.local`/`.internal` и отказ при любом private DNS ответе — дополнительные консервативные false positive. IPv4-mapped loopback/private проверяется корректно.

Это статическая сверка имеющихся predicates, не проверка по актуальному сетевому реестру и не измерение маршрутизации среды. Перед исправлением таблицу диапазонов нужно сверить с актуальными IANA IPv4/IPv6 Special-Purpose Address Registries и принять документированную политику: разрешать только global-unicast либо более узкий allowlist.

### TLS, Host, SNI и целевой .NET

URI в HTTP-запросе остаётся с исходным DNS hostname, поэтому обычный `HttpClient` сохраняет host для HTTP Host и штатной hostname-проверки TLS сертификата/SNI (для HTTPS). В этой среде TLS handshake не выполнялся; сертификатная проверка не отключалась. Подмена hostname на IP literal в URL не является безопасным исправлением: может изменить Host, SNI и имя, для которого проверяется сертификат.

Прототип `RadioTray.Prototype` нацелен на `net48`; Discovery library — `netstandard2.0`, исполняется в net48 host. `SocketsHttpHandler.ConnectCallback` — API современного .NET, недоступный как прямой вариант в .NET Framework 4.8. Просто добавить такой callback в текущий `HttpClientHandler` нельзя.

### Наименее рискованные варианты

1. **Предпочтительно:** перенести discovery транспорт на поддерживаемый современный .NET runtime, где `SocketsHttpHandler.ConnectCallback` доступен. Callback для каждого нового соединения разрешает DNS, применяет одну fail-closed политику, соединяет socket с уже проверенным IP и отдаёт подключённый socket обработчику. URI запроса при этом остаётся исходным hostname: HTTP Host, TLS target/SNI и сертификатная hostname validation остаются включёнными. Отключить proxy либо валидировать его как отдельную границу; сохранить ручную redirect-валидацию. Connection pooling допустим только при ясном сроке жизни закреплённого соединения и закрытии при DNS/security policy changes.
2. **Для сохранения net48:** предпочтительнее отдельный управляемый egress relay/proxy, который сам валидирует hostname и выполняет connect к проверенному IP; его политика должна проверять каждый redirect/запрос и TLS не должен быть отключён. Текущая проверка клиента — дополнительная защита, но не замена enforcement на proxy. Простой CONNECT proxy без собственного DNS/egress контроля проблему не решает.
3. **Собственный транспорт net48:** технически возможен как `TcpClient` к проверенному IP + HTTP/1.1 и `SslStream.AuthenticateAsClient(originalHost)` с обычной проверкой сертификата и Host header исходного hostname. Но корректная реализация должна покрыть SNI/chain/name validation, redirects, chunked/content-length/close-delimited ответы, gzip/deflate, timeout/cancellation, заголовки, лимиты байт, TLS версии/ALPN и ошибки/переподключение. Это значительный новый security-sensitive transport; нельзя считать его низкорисковым «маленьким патчем». Не отключать certificate validation и не считать `ServicePoint`/кеш DNS способом pinning без доказательства фактической привязки сокета.

### Предлагаемые тесты

Не добавлялись и не выполнялись: resolver/connector interfaces с детерминированными fake resolver и fake connector; ответы DNS, меняющиеся между validation/connect; private/mixed A/AAAA; mapped IPv4; редиректы на internal literals и на hostname, меняющий ответ; IPv4/IPv6 loopback/private/link-local/multicast/unspecified и перечисленные special-use; разрешённый публичный адрес; DNS timeout/cancellation; HTTPS hostname с корректным и неправильным сертификатом, подтверждение, что Host и SNI соответствуют исходному домену. Runtime TLS-тест проводить на целевом Windows/.NET Framework либо на выбранном новом runtime, а не выводить результат из mock-only теста.

## RT-AUD-004 — SQLite миграция v1→v2

### Исходная и конечная схема

`001_InitialSchema.sql` (v1) определяет 12 прикладных таблиц: `listener_profiles`, `broadcasters`, `genres`, `stations`, `station_alternate_names`, `streams`, `station_genres`, `station_sources`, `profile_station_preferences`, `profile_genre_preferences`, `profile_tags`, `profile_station_tags`; таблицы имеют PK/FK и ограничения целостности. В `streams` есть уникальные id и пара `(id, station_id)`, URL уникален в пределах станции. Предпочтительный stream у station preference связан составным FK со своей станцией.

`002_Sites_And_StreamFavorites.sql` добавляет `sites`, `site_stations`, колонки `streams.display_name`, `source_name`, `content_type`, таблицы `stream_genres` и `profile_stream_favorites` (всего 16 прикладных таблиц). Старые исходные таблицы не удаляются и их ID не пересоздаются.

`DatabaseMigrator.ApplyPendingMigrations()` запускает каждую миграцию в своей транзакции, выставляет `PRAGMA user_version` внутри транзакции и делает commit; при исключении вызывает rollback и повторно бросает исключение. Переход существующей v1 к v2 выполняется одной транзакцией для v2. Пустая база проходит v1 в отдельной транзакции, затем v2 в следующей: при ошибке второй останется корректная версия 1, которую повторная инициализация может продолжить. Версия выше `CurrentSchemaVersion` отклоняется.

### Перенос данных и неоднозначности

- **Идентификаторы и старые связи:** профили, broadcasters, genres, stations, streams, station sources, alternate names, предпочтения, tags и старые связи остаются на исходных таблицах; v2 не выполняет `DELETE`/recreate этих сущностей. Новые site ID генерируются случайно; stream ID и station ID используются напрямую в новых FK.
- **Избранное:** каждый `profile_station_preferences.is_favorite=1` с хотя бы одним stream даёт stream favorite: `preferred_stream_id`, иначе первый `streams.rowid`. Избранное station без потоков пропускается новым `profile_stream_favorites`; старая строка `is_favorite=1` сохраняется и `GetFavoriteStations()` её учитывает, но текущее окно Favorites показывает `GetFavoriteStreams()` и такой station favorite там не имеет stream-строки. Это неизбежная неоднозначность при отсутствии endpoint и может выглядеть как потеря избранного в UI.
- **Различие выбора потока:** миграция использует `ORDER BY st.rowid`, тогда как compatibility `RadioLibraryRepository.SetFavorite()` выбирает при отсутствии preferred stream по `ORDER BY role, rowid`. Синтетический эксперимент с первым вставленным Alternate и вторым Primary подтвердил, что миграция выбрала Alternate, а код SetFavorite выбрал бы Primary. Это подтверждённое расхождение, способное перенести station favorite на неожиданный endpoint. Рекомендуется единая детерминированная политика (вероятно role, затем стабильный tie-break), сохраняющая точный preferred stream, если он валиден.
- **Genres:** каждая старая связь station↔genre копируется на каждый stream станции. Идентификаторы genre сохраняются, но station-level семантика разворачивается одинаково на все потоки; если варианты потока фактически имеют разные жанры, исходная v1 схема этого различия не содержит.
- **Sites и sources:** создаётся сайт только из `station_sources`; canonical URL — непустой `stations.website_url`, иначе `station_sources.page_url`. `site_stations` ссылается на старые station IDs. Старые `station_sources` сохраняются. Станции без source не получают site. Поскольку PK новой связи `(site_id, station_id)`, два или более source page одной пары сворачиваются `INSERT OR IGNORE` в одну новую строку; исходные страницы остаются в `station_sources`, но `source_page_url` в site link не может представлять каждую из них.
- **Имя сайта:** миграция вставляет один и тот же URL как `sites.name` и `canonical_url`. В UI `SitesWindow` отображает `site.Name` как название. Значит, восстановленное из v1 имя в интерфейсе будет URL, а не человекочитаемым названием. В v1 site name не существовал, поэтому восстановить пользовательское имя невозможно; текущий URL fallback подтверждён SQL-ом и требует решения/документированной политики (например host label или предложение пользователю переименовать).
- **Порядок и время избранного:** все мигрированные favorites получают `sort_order=0` и timestamp миграции, поскольку старое station favorite не хранит stream-level added time/order. Порядок между одинаковыми timestamp не закреплён. Это не потеря данных v1, но новая упорядоченность не восстанавливается из исходной схемы.

### Эксперимент с синтетической базой

В Python `sqlite3`/SQLite 3.40.1 в памяти создана отдельная v1-база из `001_InitialSchema.sql` с двумя профилями, несколькими станциями, двумя потоками станции, разными предпочтениями/избранным, жанрами, source rows, alias и tag. После выполнения SQL v2 и выставления `user_version=2` наблюдались: правильная версия 2; favorite с preferred stream сопоставлен конкретному ID; favorite без preferred stream сопоставлен stream; станция без stream осталась только в legacy favorite; genres скопированы на все связанные streams; site rows/links созданы; три старых source, tag и alias сохранились; `PRAGMA foreign_key_check` вернул пустой список. Вывод эксперимента также показал URL в поле site name.

Отдельно на in-memory базе миграция v2 была исполнена внутри транзакции, после чего намеренно добавлена повторная canonical URL, вызвавшая `UNIQUE` ошибку. После rollback `user_version` остался 1 и таблица `sites` отсутствовала: атомарность DDL/data миграции подтверждена для SQLite 3.40.1.

Это эксперимент с теми же SQL-файлами и поведением SQLite, но **не** исполнение `DatabaseMigrator`, `Microsoft.Data.Sqlite` или тестов проекта. Точная транзакционная совместимость используемой версии provider/native SQLite остаётся непроверенной.

### Автоматическое покрытие и рекомендуемая fixture

Текущие `DatabaseMigrationTests` проверяют пустую инициализацию сразу до v2, повторный Initialize уже v2 и ряд FK/ограничений. Отдельной базы версии 1 с данными, вызова реального v1→v2 мигратора и проверки переноса нет. Число 104 `[TestMethod]` не заполняет этот пробел.

Предлагаемая fixture отдельной тестовой базы v1 (не пользовательской):

- два профиля; broadcaster; несколько станций с website/source, а также station без source;
- одна станция с двумя streams, где rowid-порядок намеренно отличается от role-порядка, и preferred stream на одном варианте;
- избранные у разных профилей: с preferred stream, без preferred, favorite station без stream; дополнить hidden/rating/notes и не-избранным;
- несколько genres, station_genres у разных станций; проверка копирования на все streams и сохранения ID;
- station_sources: несколько разных страниц одного canonical site и разные sites; alternate name, profile genre preference, tag и связь с station;
- source data с пустым website URL и источником-фоллбек.

Assertions после `RadioTrayDatabase.Initialize()` на синтетическом пути: `user_version=2`; count и точные IDs исходных таблиц/связей не изменились; предпочтения/ratings/hidden/notes/tags/aliases и source rows сохранены; preferred favorite точно привязан к указанному stream ID; fallback выбран по утверждённой политике; поведение station без streams определено и документировано; каждый старый station genre даёт ожидаемые stream_genres без дублей; canonical sites и site_stations соответствуют политике по именам и множественным source pages; новые FK удовлетворяют `foreign_key_check`; повторная инициализация не добавляет/не дублирует строки; при инъекции SQL-ошибки версия и схема остаются v1 и повторный запуск может завершить миграцию. Все тесты должны использовать только отдельные temporary databases.

## Дополнительные проверки

### Несоответствие названия ветки предыдущего отчёта

В шапке `ARENA_REVIEW.md` написано, что review-ветка — `arena/independent-review-2026-12-11`. Проверка refs origin командой `git ls-remote --heads` показала `arena/dbfe727d-radiotray` и `audit/second-review-2026-12-11` на commit `0f92e62f5a0bc4da1396fe91b148b9ec1c579224`, а `work/prototype-libvlc` на `517dd8f27605cd59d5bbd1074db4e8ce21a346d9`; ref с именем `arena/independent-review-2026-12-11` в выдаче отсутствует. Следовательно, имя ветки в тексте отчёта не совпадает с видимым опубликованным именем. Почему это произошло (переименование, временная сессионная ветка или ошибка документа) по доступным данным установить нельзя.

### Debug/Release бинарники и архив

В checkout отсутствуют `RadioTray2.zip`, `.exe`, `.dll`, `.pdb` и каталоги собранных Debug/Release output; поиск `RadioTray2.zip` под `/home/user` также ничего не вернул. Поэтому состав и зависимости бинарников Debug против Release, а также содержимое ZIP **не проверены**. Выводов о содержимом недоступного архива не делается. Исходный `.csproj` сообщает `net48`, x64, LibVLCSharp.WPF 3.10.2, VideoLAN.LibVLC.Windows 3.0.24, NAudio 2.2.1, но это декларация проекта, не доказательство фактического состава двух сборок.

### Количество тестов и mojibake

Статический grep tracked C# тестовых исходников насчитал **104 атрибута `[TestMethod]`**: Core 6, Application 42, Discovery 47, Persistence 9. Это подсчёт разметки тестовых методов, **не** количество успешно пройденных тестов.

В `docs/PROTOTYPE_STATUS.md` видны повреждённые строки вида `RadioTray вЂ” СЃС‚Р°С‚СѓСЃ...` (mojibake). Файл не исправлялся. Похожая проблема есть в `docs/DATABASE_SCHEMA.md`, который также прочитан; вне области задания отчёта не исправлялось.

### Фактически запускались ли тесты

Команда `dotnet test RadioTray.sln` завершилась ошибкой shell `/bin/bash: dotnet: command not found` (exit 127). Поэтому ни один .NET тест, build, WPF/LibVLC запуск или Windows stress test этой проверкой не выполнялся. Никакого результата `Passed`/`Failed` для набора тестов не заявляется.

## Подтверждённые дефекты, риски и гипотезы

### Подтверждено анализом кода

- **Высокий риск жизненного цикла:** `Cleanup()` освобождает LibVLC без `_playbackGate`, в то время как Play/Stop используют этот gate. Вероятна гонка со Stop/Dispose; native crash не воспроизводился.
- **RT-AUD-002 ограничение:** MIME вложенного playlist URL без распознаваемого расширения не передаётся при первичной классификации ссылки; вложенный документ не загружается. Обычная `.asx`→`.asx` цепочка поддержана.
- **RT-AUD-003 архитектурный риск:** проверенный DNS ответ не закреплён за фактическим соединением; повторный resolve выполняет HTTP стек. Неисчерпывающая IPv6-фильтрация и отдельные overly broad rules.
- **RT-AUD-004 семантические расхождения:** миграционный fallback по `rowid` отличается от `SetFavorite()` по `role,rowid`; station favorite без streams не становится stream favorite; сайты получают URL в `name`, а множественные source pages пары site/station схлопываются в одной новой связи.
- В миграции инициализация новых таблиц и перенос выполняются транзакционно на уровне SQL; автоматический тест v1 fixture отсутствует.

### Проверено экспериментально, но только в ограниченной среде

- Синтетическое выполнение SQL миграции v1→v2 в in-memory Python SQLite создаёт ожидаемые таблицы и перенесённые связи, сохраняет старые строки и удовлетворяет `foreign_key_check`.
- В эксперименте зафиксированы URL-имя site и различие выбора Alternate/Primary для миграционного rowid fallback и repository role ordering.
- Ошибка ограничения, вызванная после выполнения SQL v2 внутри транзакции, откатила DDL и оставила версию 1 на SQLite 3.40.1.

### Не подтверждено экспериментом / гипотезы

- Фактический use-after-dispose/crash или зависание native LibVLC на Windows.
- UI deadlock при закрытии. Синхронная задержка UI возможна, но deadlock-цикл не был установлен.
- Успешная эксплуатация DNS rebinding/SSRF через сеть. Наличие TOCTOU по структуре подтверждено, успешное перенаправление на private host не воспроизводилось.
- Фактическое поведение TLS/SNI при pinning, обновлённого transport или неправильном сертификате.
- Совместимость миграционного rollback с фактической версией `Microsoft.Data.Sqlite` в проекте.
- Полное фактическое поведение discovery в runtime для любого ASX MIME/серверной комбинации.

## Перечень изученных файлов

- `ARENA_REVIEW.md`, `README.md`, `RadioTray.sln`.
- `src/RadioTray.Prototype/MainWindow.xaml.cs`, `src/RadioTray.Prototype/RadioTray.Prototype.csproj`, `src/RadioTray.Prototype/FavoritesWindow.xaml.cs`, `src/RadioTray.Prototype/SitesWindow.xaml.cs`.
- `src/RadioTray.Discovery/SafeHttpDiscoveryClient.cs`, `DiscoveryHttpDocument.cs`, `IDiscoveryHttpClient.cs`, `DiscoveryOptions.cs`, `RadioDiscoveryEngine.cs`, `HtmlDiscoveryParser.cs`, `PlaylistParser.cs`, `RadioTray.Discovery.csproj`.
- `src/RadioTray.Core/Entities/RadioTrayEnums.cs`, `StreamEndpoint.cs`, `Site.cs`.
- `src/RadioTray.Persistence/DatabaseMigrator.cs`, `RadioTrayDatabase.cs`, `RadioLibraryRepository.cs`, `Migrations/001_InitialSchema.sql`, `Migrations/002_Sites_And_StreamFavorites.sql`, `RadioTray.Persistence.csproj`.
- `tests/RadioTray.Discovery.Tests/DiscoveryEngineTests.cs`, `HtmlAndPlaylistParserTests.cs`, `SafeHttpDiscoveryClientTests.cs`, `tests/RadioTray.Persistence.Tests/DatabaseMigrationTests.cs`; все четыре тестовых `.csproj` использованы для счёта/проверки target framework.
- `docs/PROTOTYPE_STATUS.md`, `docs/DATABASE_SCHEMA.md`.

## Точный список фактически выполненных действий

1. Проверены `git status`, активная ветка и HEAD; прочитан `AGENT_WORK_RULES.md` — файл отсутствует.
2. Проверены рабочие файлы, символы кода и нужные участки исходников/тестов; прочитаны перечисленные выше SQL и project files.
3. Запущен `git ls-remote --heads origin` для веток `arena/independent-review-2026-12-11`, `arena/dbfe727d-radiotray`, `audit/second-review-2026-12-11`, `work/prototype-libvlc`, а также проверен ref текущей сессии; локальные файлы и remote refs не переключались.
4. Статически подсчитаны 104 `[TestMethod]` с разбивкой по четырём тестовым проектам.
5. Найдены файлы `.exe`, `.dll`, `.pdb` и `RadioTray2.zip` в checkout; отдельный поиск архива в `/home/user` не нашёл его.
6. Попытка `dotnet test RadioTray.sln` завершилась до запуска тестов, так как `dotnet` отсутствует.
7. Исполнены два самостоятельных набора SQL-экспериментов только на in-memory синтетических SQLite базах Python sqlite3: успешный перенос/проверка FK и rollback после намеренной уникальной ошибки; пользовательская БД не открывалась.
8. Создан только `audit/2026-12-11/SECOND_REVIEW.md`. Не изменялись исходники, тесты, миграции, пользовательская база; stash не менялся; merge не выполнялся.
