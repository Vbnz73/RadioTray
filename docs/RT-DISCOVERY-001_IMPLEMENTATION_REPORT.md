# RT-DISCOVERY-001: универсальное обнаружение радиостанций на сайтах-каталогах

Дата: 2026-12-10. Репозиторий: `Vbnz73/RadioTray`.
Базовый commit: `156482e6cc7ae88fe3edb17ba62bedf5e591e356` (HEAD удалённой `work/prototype-libvlc` на момент старта).
Ветка реализации: `rt-discovery-001-catalog-discovery`.
Коммит реализации (код и тесты): `e54703c7050b3decc82fc0bb603ce995687dc7a8`.

Обозначения видов проверок: **[анализ кода]** — чтение/статический анализ; **[синтаксис]** — tree-sitter;
**[тесты]** — прогон автотестов; **[сборка]** — dotnet build; **[ручной]** — ручной запуск;
**[не проверено]** — с указанием причины.

---

## 1. Архитектура до и после

### До
`RadioDiscoveryEngine` обрабатывала одну стартовую страницу: HTML-парсер → внешние JavaScript-модули →
iframe → раскрытие плейлистов; special cases для 1.FM (прямой вызов API внутри движка) и
Triton Digital (внутри `JavaScriptDiscoveryParser`). Краулинг обычных ссылок отсутствовал,
sitemap не читался, data-атрибуты качества перечислялись поимённо (`data-track96/128/256`),
protocol-relative URL не распознавались, GET-эндпоинты не обнаруживались.

### После
Тот же конвейер + четыре новых слоя, встроенных в существующие типы без изменения их назначения:

1. **Каталожный слой (Этап A)**: `SitemapParser` (robots.txt, urlset, sitemap index), `CatalogUrlPolicy`
   (origin, нормализация, исключения, приоритеты), `CrawlBudget` (лимиты одного запуска) и
   `DiscoverCatalogAsync`/`CollectSitemapUrisAsync` в движке — ограниченный BFS-обход.
2. **Слой HTML-анализа (Этап B)**: `HtmlDiscoveryParser` — универсальный обход `data-*`,
   protocol-relative URL, inline JSON, `GetLinkUris`.
3. **Слой безопасных API (Этап C)**: `JsonApiResolver` — поиск `fetch`/`getJSON`/`axios.get` и
   ограниченное чтение same-origin JSON-ответов.
4. **Точка расширения (Этап D)**: интерфейс `IStreamResolver` + `StreamResolverContext`;
   `OneFmStreamResolver` переносит прежнюю логику 1.FM без изменения поведения.

`SafeHttpDiscoveryClient`, `PlaylistParser`, `OneFmCatalogParser`, `DiscoveryMethod`/`StreamFormat`
не изменялись. WPF UI, playback, LibVLC, SQLite, библиотека станций, установщик — не изменялись.

## 2. Список изменённых файлов

Изменённые (4):

| Файл | Что изменено |
|---|---|
| `src/RadioTray.Discovery/DiscoveryOptions.cs` | +5 лимитов каталога/sitemap/API |
| `src/RadioTray.Discovery/HtmlDiscoveryParser.cs` | data-* проход, protocol-relative, inline JSON, `GetLinkUris`, выделен `ProcessElement` |
| `src/RadioTray.Discovery/JavaScriptDiscoveryParser.cs` | regex URL-присваиваний поддерживает protocol-relative |
| `src/RadioTray.Discovery/RadioDiscoveryEngine.cs` | `CrawlBudget`, каталог-обход, sitemap, интеграция resolver'ов и API, подавление шумных предупреждений на страницах обхода |

Новые в `src/RadioTray.Discovery/` (6): `CrawlBudget.cs`, `CatalogUrlPolicy.cs`, `SitemapParser.cs`,
`IStreamResolver.cs`, `OneFmStreamResolver.cs`, `JsonApiResolver.cs`.

Тесты: изменён `tests/RadioTray.Discovery.Tests/DiscoveryEngineTests.cs` (общий fake-клиент вынесен);
новые: `FakeDiscoveryHttpClient.cs`, `SitemapParserTests.cs` (5), `CatalogCrawlTests.cs` (10),
`HtmlParserExtensionsTests.cs` (8), `JsonApiDiscoveryTests.cs` (6).

**Доработка R1–R5 (коммит `11a5f52`), 11 файлов, +1260/−90:**
изменены `CrawlBudget.cs` (единый бюджет), `DiscoveryHttpDocument.cs` (`RedirectCount`),
`SafeHttpDiscoveryClient.cs` (подсчёт переходов редиректов), `RadioDiscoveryEngine.cs`
(R1-проброс отмены, R2-слоты, R3-каталог), `JsonApiResolver.cs` (R2-слот, R4-группировка,
R5-методы), `OneFmStreamResolver.cs` (перевод на общий бюджет), `FakeDiscoveryHttpClient.cs`
(hook отмены, `RedirectCount`), `CatalogCrawlTests.cs` (+4 R3), `JsonApiDiscoveryTests.cs` (+15 R4/R5);
новые `CancellationBehaviourTests.cs` (4), `HttpBudgetTests.cs` (7).

Итог diff коммита реализации: **16 файлов, +1814 / −157**; доработки R1–R5: **11 файлов,
+1260 / −90** (коммит `11a5f52`). Полный diff от базы PR #6 — в §12. Другие проекты и ветки
не затрагивались.

## 3. Новый алгоритм обхода

`DiscoverAsync(inputUrl)`:

1. Загрузка и полный анализ стартовой страницы (прежний конвейер: HTML → scripts → iframe → плейлисты
   → resolver'ы). Страница больше не выдаёт warning «не удалось обнаружить поток» сразу —
   диагностика собирается в конце.
2. **Если кандидатов 0** — `DiscoverCatalogAsync`:
   - сбор ссылок стартовой (`GetLinkUris`: только http(s), без фрагментов, дедуп);
   - сбор sitemap: `robots.txt` (его отсутствие — норма, ошибки не показываются) → иначе
     `/sitemap.xml`; далее `SitemapParser` обрабатывает urlset и sitemap index до `MaxSitemaps`
     файлов и `MaxSitemapUrls` страниц; файлы другого origin пропускаются с предупреждением;
   - формирование очереди BFS: сначала отсортированные ссылки стартовой страницы
     (`SortStationFirst`: сегменты radio/station/stations/listen/fm/online — только приоритет,
     не фильтр), затем URL из sitemap; при вставке отбрасываются чужой origin и служебные разделы
     (`CatalogUrlPolicy.IsExcludedPath`: genre/artist/tag/local/city/help/promo/login/my/search/…);
   - каждая страница запрашивается через прежний `DiscoverUriAsync` (лимиты, SSRF-фильтр,
     iframe/плейлисты работают как раньше); страницы без кандидатов дают новые ссылки,
     пока глубина `< MaxCatalogDepth`;
   - защита от циклов: единый `CrawlBudget.Visited` (нормализованные URL без фрагментов);
   - при исчерпании `MaxCatalogPages` — понятное предупреждение «Достигнут лимит обхода каталога (N страниц)…».
3. Если кандидатов так и нет — итоговые предупреждения: «На странице … не удалось обнаружить поток…»
   и «Не удалось обнаружить ни одной станции или потока.» (§10 задания).
4. **Этап C** включается на каждой HTML-странице: `JsonApiResolver.FindEndpoints` ищет в HTML
   (включая inline JS) и во внешних JS-файлах литералы `fetch('…')`, `getJSON('…')`, `axios.get('…')`;
   затем GET только к same-origin эндпоинтам (см. §5), ответ парсится как JSON: все строковые
   значения, проходящие `IsLikelyStreamUrl`, становятся кандидатами (`DiscoveryMethod.SiteAdapter`,
   имя берётся из соседних полей name/title/display_name/station/radio/channel).

## 4. Фактические значения лимитов

Новые (в `DiscoveryOptions`, настраиваются через существующий механизм параметров):

| Параметр | Значение | Обоснование |
|---|---|---|
| `MaxCatalogPages` | 30 | укладывается в общий `MaxRequests=60` вместе со стартовой, scripts и iframe |
| `MaxCatalogDepth` | 2 | стартовая → ссылки каталога → ссылки со страниц первого уровня |
| `MaxSitemaps` | 3 | robots + корневой + один вложенный index; редко нужно больше |
| `MaxSitemapUrls` | 200 | типичный каталог в пределах одного обхода; большие sitemap обрезаются с предупреждением |
| `MaxApiRequests` | 8 | ограниченная выборка эндпоинтов; защита от превращения анализа в сканер API |

Существующие (без изменений): `MaxRequests=60` (общий бюджет — новые механизмы делят его через
`CrawlBudget.Visited`), `MaxCandidates=500`, `MaxScriptsPerPage=24`, `MaxScriptDepth=2`,
`MaxIframeDepth=2`, `MaxPlaylistDepth=3`, `MaxRedirects=5`, `MaxPageBytes=4 МБ`,
`MaxScriptBytes=2 МБ`, `TimeoutSeconds=20`.

## 5. Меры безопасности

- Все новые сетевые запросы идут исключительно через существующий `SafeHttpDiscoveryClient`
  (ручная проверка каждого редиректа, SSRF/DNS-фильтр, лимит размера, таймаут, браузерный UA).
- Обход каталога — только origin стартовой страницы (схема+хост+порт); внешние URL допустимы
  только как найденные адреса потоков, но не как цели обхода.
- sitemap другого origin пропускается с предупреждением; robots.txt опционален.
- API: только GET; только same-origin страницы-источника; итоговый адрес после редиректа
  повторно сверяется с origin (`FinalUri`); размер ответа ограничен `MaxPageBytes`;
  количество — `MaxApiRequests`; шаблонные/вычисляемые адреса (`fetch(\`/api/${id}\`)`,
  `fetch(variable)`) не выполняются и фиксируются предупреждением; произвольный JavaScript
  не исполняется, POST/авторизация/передача данных отсутствуют.
- XML sitemap: `DtdProcessing.Prohibit`, `XmlResolver = null`, лимит символов — DTD и внешние
  сущности невозможны (тот же приём, что в `PlaylistParser`).
- Нормализация URL (удаление фрагментов), дедупликация и защита от циклов — единый `CrawlBudget`.
- Отмена: `ThrowIfCancellationRequested` в начале каждой страницы, в циклах обхода, sitemap и API;
  `OperationCanceledException` → статус `Cancelled`.

## 6. Тесты и их результаты

**[синтаксис]** tree-sitter (c_sharp): 26 из 26 файлов `src/RadioTray.Discovery` и
`tests/RadioTray.Discovery.Tests` — без синтаксических ошибок (повторно после доработки R1–R5).
**[тесты] НЕ ВЫПОЛНЕНЫ** — причина в §7. Числа ниже — статический подсчёт, а не прогон.

Discovery.Tests: **47 → 106** `[TestMethod]` (+29 по исходному заданию, +30 по доработке
R1–R5, см. §12; первоначальные тесты не удалялись и не ослаблялись).

Новые тесты по группам задания (§8):

| № | Группа | Тест(ы) |
|---|---|---|
| 1 | Каталог со ссылками на станции | `Engine_FollowsCatalogLinksAndFindsStreamOnStationPage` |
| 2 | Sitemap urlset | `SitemapParser_ReadsUrlSetEntriesIncludingRelativeOnes`, `Engine_CatalogSitemapCrawlFindsStationStream` |
| 3 | Sitemap index | `SitemapParser_ReadsSitemapIndexChildren` |
| 4 | Лимиты sitemap и страниц | `Engine_CatalogCrawlRespectsPageLimitAndWarns`, `Engine_SitemapUrlLimitWarns` |
| 5 | Циклы и дедупликация | `Engine_CatalogCrawlHandlesCyclesAndDuplicates` |
| 6 | Относительные ссылки | `Engine_CatalogCrawlResolvesRelativeLinks`, `HtmlParser_GetLinkUrisReturnsNormalizedHttpLinks` |
| 7 | `data-track160` | `HtmlParser_FindsDataTrack160WithoutOtherTrackAttributes` |
| 8 | Произвольные data-* | `HtmlParser_FindsArbitraryDataAttributeWithStreamUrl`, `HtmlParser_DoesNotTreatArbitraryDataAttributesAsStreams` |
| 9 | Protocol-relative | `HtmlParser_ResolvesProtocolRelativeUrlsInInlineScripts`, `…InDataAttributes` |
| 10 | Inline JSON | `HtmlParser_ExtractsRelativeStreamUrlFromInlineJsonConfig`, `…WithoutStreamLikeValues…` |
| 11 | Обнаруженный GET API + JSON | `Engine_FetchesSameOriginJsonApiAndExtractsStreams`, `JsonApiResolver_FindsOnlyLiteralGetEndpoints` |
| 12 | API без потоковых полей | `Engine_JsonApiWithoutStreamFieldsYieldsNoCandidates` |
| 13 | Внешний API без адаптера | `Engine_SkipsExternalApiEndpointWithWarning` |
| 14 | Небезопасные редиректы/SSRF | `Engine_SkipsApiRedirectToAnotherOriginWithWarning`, `Engine_SkipsComputedApiEndpointWithWarning` (+ прежние SSRF-тесты `SafeHttpDiscoveryClientTests` не менялись) |
| 15 | Отмена CancellationToken | `Engine_CancelledTokenReturnsCancelledStatus` |
| 16 | Регрессии 1.FM | `Engine_UsesOneFmPublicApiToFindAllMusicChannels` (прежний, не менялся) |
| 17 | Регрессии Triton | `Engine_RecognizesTritonDigitalStationConfiguration` (прежний) |
| 18 | Регрессии M3U/PLS/XSPF/WPL/ASX | прежние в `HtmlAndPlaylistParserTests` (не менялись) |
| 19 | Регрессии HLS | `HlsPlaylistIsKeptAsSinglePlayableEndpoint`, `PlaylistParser_RecognizesHlsAsOneStreamNotManyStations` (прежние) |
| 20 | Регрессии iframe и JS | `Engine_FollowsIframeAndFindsItsAudio`, `Engine_FollowsExternalScriptAndFindsConfiguredRadioUrl`, `Engine_FollowsPreloadedAndDynamicPlayerModules` (прежние) |

Дополнительно: диагностика при нуле кандидатов
(`Engine_NoCandidatesProducesClearDiagnostics`), исключение служебных разделов
(`Engine_CatalogCrawlSkipsExcludedSections`), ограничение origin (`Engine_CatalogCrawlStaysOnSameOrigin`).

Все новые тесты работают на синтетических in-memory фикстурах (`FakeDiscoveryHttpClient`) —
CI не зависит от сторонних радиосайтов.

## 7. Результаты сборки

**[сборка] НЕ ВЫПОЛНЕНА — причина:** в песочнице отсутствуют `dotnet`, `mono`, `msbuild`, `csc`
(проверено `command -v` и поиск по системе), nuget-кэш отсутствует (`~/.nuget` не создан),
а исходящая сеть ограничена хостами github/npm/pypi — установить .NET SDK или восстановить
пакеты (nuget.org) невозможно. `dotnet restore`, `dotnet build`, `dotnet test` не выполнялись.
Успешной сборки или прогона тестов **не заявляется**.

Что проверено вместо этого:
- **[синтаксис]** tree-sitter — 26/26 файлов чисты (см. §6; повторно после доработки R1–R5);
- **[сборка] повторная проверка доступности SDK при доработке R1–R5 (п. 8.5 задания):**
  `which dotnet mono msbuild` — не найдены, `~/.dotnet` и `~/.nuget` отсутствуют —
  `dotnet restore`, Release-сборка и `dotnet test` не выполнялись и не заявляются;
- **[анализ кода]** сверка TargetFramework: изменения только в `netstandard2.0`-проекте Discovery
  и `net10.0`-проекте тестов; используются только BCL и уже подключённые пакеты
  (`AngleSharp 1.11.1`, `System.Text.Json 8.0.5`) — **новых зависимостей не добавлено**;
- **[анализ кода]** существующие тесты Discovery прослежены построчно против новых веток логики
  (1.FM, Triton, iframe, scripts, лимиты запросов/кандидатов, HLS/плейлисты) — ожидаемое поведение
  сохранено; это анализ, а не прогон.

## 8. Ручная проверка The-Radio

**[ручной] НЕ ВЫПОЛНЕНА — причина:** запуск движка требует `dotnet`, которого в песочнице нет
(§7). Сайт `https://the-radio.ru/` доступен в среде только через инструмент чтения страниц,
который не выполняет код RadioTray, — имитировать успешный тест запрещено, поэтому он не
выполняется и не заявляется.

Что сделано вместо этого: контрольный адрес `https://hls-01-regions.emgsound.ru/11_msk/playlist.m3u8`
(страница «Европа Плюс») зафиксирован в синтетических тестах как ожидаемый результат обхода
(группы 1, 2) — то есть проверяется именно универсальный механизм, без зашивания адреса в код.

Ожидаемое поведение на живом сайте (из анализа, **не проверено исполнением**): стартовая страница
каталога → 0 кандидатов → sitemap (`/v2/map.xml` объявлен в robots) + ссылки карточек → страницы
`/radio/<slug>-r<ID>` → парсинг плеера; если URL потока в сыром HTML отсутствует (диагностика
RT-DIAG), результат зависит от того, найдёт ли слой API/JSON/inline-конфиг его на этой странице.

## 9. Известные ограничения

1. Сборка и автотесты не выполнялись (§7) — главный незакрытый пункт приёмки; требуется
   выполнить `dotnet restore && dotnet build -c Release && dotnet test` в среде с .NET SDK
   (тесты `net10.0`, приложение `net48` x64, библиотеки `netstandard2.0`).
2. Живой тест The-Radio не выполнялся (§8).
3. Эндпоинты ищутся только в литеральных строковых вызовах; динамически собираемые URL API
   пропускаются с предупреждением (требование безопасности).
4. Обход — только по links/sitemap; SPA без sitemap и серверных ссылок (клиентские каталоги
   вроде полностью JS-сборных сайтов) не покрываются — это осознанное ограничение
   «не превращать Discovery в веб-краулер».
5. Приоритизация по сегментам пути (`radio/station/…`) — эвристика: на незнакомых сайтах порядок
   обхода может быть неоптимальным, но лимиты гарантируют завершение.
6. Пустой/битый sitemap даёт предупреждение даже когда причиной является отсутствие файла
   (для прозрачности диагностики, §10 задания).
7. Отмена в процессе сетевого I/O в синтетических тестах не воспроизводится (fake-клиент
   синхронный) — проверена отмена до запроса и в точках циклов.
8. Ранее опубликованный диагноз RT-DIAG (отсутствие краулинга каталога) устранён, но
   «где именно сайт хранит адрес потока» остаётся непроверенным (см. RT-DIAG, п. 3) —
   из этого следуют ограничения п. 4 и 8 раздела настоящего отчёта.

## 10. Сохранность посторонних задач

- Незакоммиченные изменения RT-AUD-001 в рабочем дереве сессии (`MainWindow.xaml.cs`,
  `src/RadioTray.Application/Playback/`, `PlaybackLifecycleTests.cs`, отчёт RT-AUD-001) —
  **не тронуты**: работа велась в отдельном clone `/tmp/rt-discovery` от HEAD `156482e`.
- PR #4 и PR #5 — не изменялись и не сливались.
- `main` и `work/prototype-libvlc` — не изменялись; force push и merge не выполнялись.
- Пользовательская SQLite-база и данные — не затрагивались.
- Изменения в коммите реализации — только `src/RadioTray.Discovery/` и
  `tests/RadioTray.Discovery.Tests/` (16 файлов).

## 11. Сводка идентификаторов

- SHA базового коммита (база PR #6): `156482e6cc7ae88fe3edb17ba62bedf5e591e356`
- SHA коммита реализации (код и тесты): `e54703c7050b3decc82fc0bb603ce995687dc7a8`
- SHA коммита первоначального отчёта: `b687e2ca3178afb2bf49e4c864b6c4e77d4f64d2`
- SHA коммита доработки R1–R5 (код и тесты): `11a5f52cb44dba36dbb77df4ffe8ac73926036c0`
- SHA коммита настоящего (обновлённого) отчёта: см. следующий коммит ветки
  (указан в итоговом отчёте публикации)
- Ветка: `rt-discovery-001-catalog-discovery`
- Draft PR: https://github.com/Vbnz73/RadioTray/pull/6 (остаётся Draft; merge не выполнялся)

## 12. Доработка RT-DISCOVERY-001-R1–R5 (по результатам независимого ревью)

Общая архитектура одобрена, исправлены пять замечаний. Первоначальные изменения и тесты
сохранены; PR #4 и PR #5 не затрагивались; `main` и `work/prototype-libvlc` не изменялись.

### R1. Корректная отмена операций

**Что было:** в `DiscoverUriAsync()` общий `catch (Exception)` вокруг `_http.GetAsync`
перехватывал `OperationCanceledException`: отмена во время выполняющегося запроса
превращалась в предупреждение `«host: …»` и сеанс завершался как Failed/CompletedWithWarnings.

**Как исправлено:** перед общим `catch` добавлен `catch (OperationCanceledException) { throw; }` —
отмена пробрасывается наверх и обрабатывается уже существующим `catch (OperationCanceledException)`
в `DiscoverAsync` (статус `Cancelled`, предупреждение «Анализ отменён.»). Остальные catch-all
внутри движка (robots, sitemap, scripts, API-резолверы) уже содержали такой проброс — проверено.
Отмена проходит через каталог, sitemap, API, iframe, scripts и плейлисты: все точки останова
(`ThrowIfCancellationRequested`) и единый catch сохранены; ресурсы (`IDisposable`-клиент)
освобождаются штатно через using/Dispose на уровне вызывающего кода.

**Тесты** (`CancellationBehaviourTests`, 4):
1. `Engine_CancelledTokenBeforeStartReturnsCancelledStatus` — токен отменён до начала: `Cancelled`,
   сетевых запросов нет.
2. `Engine_CancellationDuringHttpRequestIsNotReportedAsError` — отмена во время выполняющегося
   HTTP-запроса (hook `OnRequest` fake-клиента): `Cancelled`, только «Анализ отменён.»,
   нет «Не удалось завершить анализ» и нет предупреждения `«host: …»`.
3. `Engine_CancellationDuringCatalogCrawlStopsFurtherRequests` — отмена на второй странице каталога:
   `Cancelled`, третья страница не запрашивается.
4. `Engine_CancellationDuringApiRequestPropagatesAsCancelled` — отмена во время запроса к
   обнаруженному API: `Cancelled`, нет предупреждения о сбое API.

**Результат: [синтаксис] OK; [тесты] не выполнялись** (см. §7).

### R2. Единый общий бюджет HTTP-запросов

**Что было:** учёт `MaxRequests` — через `Visited.Count` с проверкой `> MaxRequests`
(off-by-one: счётчик включал URL до запроса), в `DiscoverScriptsAsync` — прямые `Visited.Add`,
`robots.txt` и API-резолверы вообще не проверяли общий бюджет, а редиректы внутри клиента
не учитывались.

**Как исправлено:** в `CrawlBudget` разделены два понятия: `Visited` — только дедупликация
(повторный URL не выполняет запрос и не расходует слот), `RequestsUsed` + `TryBeginRequest()` —
занятие ровно одного слота непосредственно перед каждым вызовом `GetAsync`
(`RequestsUsed >= MaxRequests` → отказ, без off-by-one). Все вызовы `GetAsync` в движке
(страницы, iframe, плейлисты, scripts, robots, sitemap), `JsonApiResolver` и `OneFmStreamResolver`
проходят через `TryBeginRequest`; локальные лимиты (`MaxApiRequests`, `MaxSitemaps`,
`MaxCatalogPages`) остались и согласованы с общим (общий проверяется дополнительно, обход
невозможен). **Редиректы:** `SafeHttpDiscoveryClient` следует редиректам вручную
(`AllowAutoRedirect = false` + цикл), поэтому каждый переход — отдельный сетевой ход;
клиент сообщает их число через новое свойство `DiscoveryHttpDocument.RedirectCount`,
и движок дозачитывает их в бюджет через `RecordRedirects` — бюджет отражает фактические
ходы, а не число начальных URL. Исчерпание бюджета во всех механизмах сопровождается
единым понятным предупреждением «Достигнут лимит количества страниц и плейлистов
для одного анализа.». SSRF-защита не изменялась.

**Тесты** (`HttpBudgetTests`, 7):
1. `Engine_AllowsExactlyMaxRequests` — ровно `MaxRequests` запросов разрешены.
2. `Engine_BlocksWithWarningOnNextRequestAfterBudgetIsExhausted` — следующий запрос блокируется + warning.
3. `Engine_RobotsTxtCountsAgainstGlobalBudget` — robots.txt учитывается в бюджете
   (fallback `sitemap.xml` после исчерпания не запрашивается).
4. `Engine_ApiCannotExceedGlobalBudget` — обнаруженный API не может обойти общий лимит.
5. `Engine_SitemapAndCatalogPagesShareGlobalBudget` — robots + sitemap + страницы каталога
   делят один бюджет (ровно `MaxRequests` ходов).
6. `Engine_RepeatedUrlsDoNotConsumeBudgetTwice` — повторные ссылки и циклы не расходуют слоты.
7. `Engine_RedirectHopsCountAgainstGlobalBudget` — переходы редиректов дозачитываются
   (следующий запрос блокируется).

**Результат: [синтаксис] OK; [тесты] не выполнялись** (см. §7).

### R3. Обход каталога при частичных результатах

**Что было:** `DiscoverCatalogAsync()` вызывался только при `session.Candidates.Count == 0`;
ссылки дочерней страницы добавлялись в очередь только если на этой странице не нашлось
новых кандидатов.

**Как исправлено:** обход по внутренним ссылкам запускается всегда, когда стартовая страница
загружена как HTML — даже при уже найденных потоках (стартовые потоки сохраняются, слияние
идёт по URL через `MergeCandidate`, дубликатов не возникает). Полный обход по sitemap
остался для случая пустого результата (`includeSitemap: Candidates.Count == 0`) — так
частично успешные сайты не получают лишних запросов и предупреждений о sitemap. Ссылки
добавляются и со страниц, где поток уже найден: поведение определено — поток сохраняется,
ссылки продолжают обход, ограничение — лимиты `MaxCatalogDepth`, `MaxCatalogPages` и
общий `MaxRequests` (бесконтрольный краулинг невозможен).

**Тесты** (`CatalogCrawlTests`, +4):
1. `Engine_ExpandsCatalogWhenStartPageAlreadyHasStream` — главная с одним потоком и двумя
   ссылками: все три результата, поток главной сохранён, статус `Completed`.
2. `Engine_RepeatedCatalogLinksDoNotCreateDuplicateRequests` — повторные ссылки не создают
   повторных запросов и дубликатов.
3. `Engine_CatalogPageLimitStillAppliesWithPartialResults` — `MaxCatalogPages` соблюдается
   при частичных результатах + warning, страницы за лимитом не запрашиваются.
4. `Engine_StationPageWithStreamAndLinksContinuesCrawl` — дочерняя страница с потоком
   и ссылкой: поток сохранён, ссылка продолжает обход (задокументировано и протестировано).

**Результат: [синтаксис] OK; [тесты] не выполнялись** (см. §7).

### R4. Группировка потоков из JSON API

**Что было:** `Walk()` создавал отдельный `StationCandidate` на каждый найденный URL —
несколько качеств одной станции давали несколько одинаковых станций.

**Как исправлено:** в `JsonApiResolver` введены группы `StationGroup`: ближайший объект-контейнер
с идентификатором (`id`/`station_id`/`uuid`, строковые и числовые) или названием
(`name`/`title`/…) образует станцию; все URL-строки в пределах контейнера (включая вложенные
объекты вида `{quality, url}`) попадают в один кандидат с метками качества. Ключ группы:
`id` при наличии, иначе — отдельный контейнер на каждый объект с названием, поэтому
две разные станции с одинаковыми названиями не сливаются, а потоки без идентификаторов
группируются в корне ответа. Дедуп URL внутри станции (без учёта регистра), сохранены
`Name`, `WebsiteUrl`, `DiscoveryEvidence`, `FoundOnPageUrl`, `Format`, `Confidence` (0.8),
`Method=SiteAdapter`, корректные URL (без фрагмента) и метки. Защита от больших JSON:
глубина ≤ 24, ≤ 100 групп, ≤ 32 потоков на станцию, общий потолок потоков; размер ответа
ограничен `MaxPageBytes`; некорректный JSON игнорируется (`JsonException`).

**Тесты** (`JsonApiDiscoveryTests`, +6):
1. `JsonApi_GroupsStreamQualitiesOfOneStation` — одна станция, два качества → один кандидат,
   два потока, метки «128 kbps»/«160 kbps».
2. `JsonApi_GroupsDifferentFormatsOfOneStation` — MP3 + HLS одной станции → один кандидат
   с корректными `Format`.
3. `JsonApi_KeepsDifferentStationIdsSeparate` — разные ID → отдельные кандидаты.
4. `JsonApi_DoesNotMergeStationsWithSameName` — одинаковые названия (с id и без) → не объединяются.
5. `JsonApi_DeduplicatesSameUrlWithinStation` — одинаковые URL (в т.ч. разный регистр хоста)
   внутри станции → один поток.
6. `JsonApi_HandlesJsonWithoutStationIdentifiers` — JSON без идентификаторов → корректная
   группировка в корне.

**Результат: [синтаксис] OK; [тесты] не выполнялись** (см. §7).

### R5. Проверка HTTP-метода для обнаруживаемых API

**Что было:** `EndpointLiteralRegex` находил `fetch(url)`, но второй аргумент
`fetch('/api', { method: 'POST' })` не анализировался — POST-вызов считался
подтверждённым GET-эндпоинтом.

**Как исправлено:** для вызовов `fetch()` разбор продолжается после URL-литерала:
нет второго аргумента — GET; второй аргумент — только объект `options` (иной аргумент —
пропуск с предупреждением); внутри объекта `method: 'GET'` — разрешён, любой другой
литеральный метод (`POST`/`PUT`/`PATCH`/`DELETE`/иные) — пропуск с предупреждением
«…с методом X — разрешены только GET…»; `method:` с не-литеральным значением (переменная,
шаблон) — пропуск с предупреждением о вычисляемом методе; объект без `method` — GET по
умолчанию. Вложенные скобки и строки в `options` учитываются (парсер с лимитом 800 символов).
`getJSON()` и `axios.get()` сохранены без изменений. JavaScript не исполняется.

**Тесты** (`JsonApiDiscoveryTests`, +8 unit + 1 engine):
1. `FindEndpoints_FetchWithoutOptionsIsAllowed` — `fetch('/api/stations')` разрешён.
2. `FindEndpoints_FetchWithExplicitGetIsAllowed` — `{ method: 'GET' }` разрешён.
3. `FindEndpoints_FetchWithPostIsSkipped` — POST пропущен + предупреждение.
4. `FindEndpoints_FetchWithPutIsSkipped` — PUT пропущен + предупреждение.
5. `FindEndpoints_FetchWithDynamicMethodIsSkipped` — вычисляемый метод пропущен + предупреждение.
6. `FindEndpoints_GetJsonIsSupported` — `getJSON` поддерживается.
7. `FindEndpoints_AxiosGetIsSupported` — `axios.get` поддерживается.
8. `FindEndpoints_PostDoesNotBlockOtherGetEndpoints` — POST не блокирует другие GET-эндпоинты.
9. `Engine_PostFetchIsSkippedButGetFetchWorks` — сквозной: POST не запрашивается, GET запрошен
   и даёт кандидата, предупреждение присутствует.

**Результат: [синтаксис] OK; [тесты] не выполнялись** (см. §7).

### Регрессионная проверка (§7 задания)

**[анализ кода]** повторно прослежены против новых механизмов: 1.FM (`OneFmStreamResolver` —
переведён на единый бюджет, поведение и warning не менялись), Triton Digital
(`JavaScriptDiscoveryParser` — не изменялся), HTML/JavaScript/iframe-конвейеры
(не переустроены), M3U/M3U8/PLS/XSPF/WPL/ASX и HLS (`PlaylistParser`/`IsExpandablePlaylist`
— не изменялись), sitemap и ограниченный каталог (работают на том же бюджете),
SSRF-защита (`SafeHttpDiscoveryClient.ValidatePublicHttpUriAsync` — не изменялась,
добавлен только подсчёт редиректов в возврате документа). Первоначальные тесты не удалялись
и не ослаблялись: `git diff` от базы PR #6 по `tests/` включает только добавления и
расширение `CatalogCrawlTests`/`JsonApiDiscoveryTests`/`FakeDiscoveryHttpClient`.

**[синтаксис]** tree-sitter — 26/26 файлов чисты.
**[сборка] и [тесты] НЕ выполнялись** — `dotnet`/`mono`/`msbuild` отсутствуют (§7).
Статический подсчёт: Discovery.Tests **106** `[TestMethod]` (+30 в этой доработке).
Это не прогон и не выдаётся за него.

## 13. Доработка RT-DISCOVERY-001-R6–R10 (по результатам второго независимого ревью)

Изменённые файлы: `IDiscoveryHttpClient.cs`, `SafeHttpDiscoveryClient.cs`, `CrawlBudget.cs`,
`RadioDiscoveryEngine.cs`, `JsonApiResolver.cs`, `OneFmStreamResolver.cs`,
`FakeDiscoveryHttpClient.cs`; тесты: `CancellationBehaviourTests.cs`, `HttpBudgetTests.cs`,
`CatalogCrawlTests.cs`, `JsonApiDiscoveryTests.cs`.

### R6. Пользовательская отмена vs HTTP timeout

- `SafeHttpDiscoveryClient.TranslateCancellation(OperationCanceledException, CancellationToken)`:
  исключение, возникшее при **неотменённом** пользовательском токене, транслируется в
  `TimeoutException("HTTP-запрос превысил лимит времени ожидания.")`; при отменённом токене
  возвращается исходное исключение (настоящая отмена не маскируется).
- `RadioDiscoveryEngine.DiscoverAsync`: отмена пользовательским токеном → статус `Cancelled`;
  внутренняя отмена при живом токене → `Failed` («внутренний тайм-аут»), **не** `Cancelled`.
- Локализация: `DiscoverUriAsync`, `DiscoverCatalogAsync` (robots/sitemap), `DiscoverScriptsAsync`,
  `JsonApiResolver`, `OneFmStreamResolver` — `catch (OCE) when (!user)` → предупреждение этого
  запроса и продолжение; `catch (OCE)` → проброс наверх для статуса `Cancelled`.

Тесты (+3, итого для R6 — 4):
`Engine_HttpTimeoutIsReportedAsRequestErrorNotCancellation`,
`Engine_UntranslatedInternalCancellationIsNotTreatedAsUserCancellation`,
`SafeClientTranslateCancellationDistinguishesUserCancelAndTimeout`
(плюс существующая отмена → `Cancelled`).

### R7. Каждый HTTP redirect в общем бюджете

- Сигнатура `IDiscoveryHttpClient.GetAsync(Uri, int, CancellationToken, Func<bool>? tryAcquireRequestSlot)`.
- `SafeHttpDiscoveryClient` запрашивает слот у делегата **до отправки каждого redirect-hop**
  (задним числом ничего не списывается); отказ слота → `InvalidOperationException`
  («Достигнут лимит количества страниц и плейлистов для одного анализа.») — запрос прерывается,
  его результат не используется.
- `CrawlBudget.RecordRedirects` удалён — дозачёта задним числом больше нет.
- Первый сетевой ход оплачивается вызывающим (`budget.TryBeginRequest`), hop-ходы — клиентом
  через тот же `CrawlBudget`: один общий бюджет на все этапы (страницы, iframe, robots, sitemap,
  API, 1.FM). SSRF-проверка каждого адреса и same-origin сохранены.

Тесты (+6): `Engine_RequestWithoutRedirectConsumesExactlyOneSlot`,
`Engine_TwoRedirectHopsConsumeThreeSlots`, `Engine_RedirectHopIsSkippedWhenBudgetExhausted`,
`Engine_RedirectResultIsNotUsedWhenHopIsBlocked`, `Engine_RedirectToAnotherOriginStillBlocked`,
`Engine_RedirectHopsShareBudgetWithOtherDiscoveryStages`.

### R8. Sitemap при частичных результатах

- Параметр `includeSitemap` убран: при наличии потоков на стартовой sitemap всё равно обходится
  (robots.txt → Sitemap-директория → fallback `sitemap.xml`), при отсутствии — как раньше.
- Лимиты `MaxSitemaps`, `MaxSitemapUrls`, `MaxCatalogPages`, `MaxCatalogDepth`, same-origin,
  дедуп и анти-циклы сохранены; повторные URL не запрашиваются повторно.

Тесты (+4): `Engine_SitemapFindsStationsWhenStartPageHasStream`,
`Engine_SitemapUnavailableKeepsPartialResultWithoutError`,
`Engine_SitemapUrlLimitStillAppliesWithPartialResults`,
`Engine_SitemapStationUrlIsNotRequestedTwice`;
адаптированы 3 существующих теста (фикстуры robots/sitemap для статуса `Completed`,
дедуп-ассерты вместо жёсткого счётчика запросов).

### R9. Объекты станций vs объекты потоков в JSON

- `JsonApiResolver.Walk` различает три роли: **станция** (id/name вне потокового контекста —
  образует группу; глобально по id, отдельно по имени), **поток** (прямой URL внутри
  `StreamCollectionKeys`-свойства: streams/stream_list/urls/formats/variants/sources/… —
  попадает в группу-владелец, его id/name становятся меткой качества) и **контейнер**
  (строки — в наследованную группу).
- Пример ревью: `{"stations":[{"id":1,"name":"Radio One","streams":[{"id":101,"name":"128 kbps",…}]}]}`
  → 1 кандидат с 2 потоками; разные id — раздельно; одинаковые имена не сливаются.

Тесты (+4): `JsonApi_StreamObjectsWithOwnIdsAndNamesStayInOneStation`,
`JsonApi_DifferentStationIdsWithNestedStreamsRemainSeparate`,
`JsonApi_SameNameStationsWithNestedStreamsNotMerged`,
`JsonApi_MultipleStreamsWithoutIdsGroupUnderStation`
(плюс существующие R4-тесты группировки/дедупа).

### R10. Spread и неизвестные параметры fetch

- В объекте options `fetch()` оператор spread (`...`) обнаруживается вне строк: вызов
  **пропускается** с предупреждением («…с оператором spread…») независимо от позиции
  относительно `method` — spread может добавить или переопределить метод.
- Разрешаются: `fetch()` без второго аргумента, `{}`, `method:'GET'` без spread;
  блокируются POST/PUT/PATCH/DELETE и вычисляемый метод (как в R5);
  `getJSON`/`axios.get` не изменялись; JavaScript не исполняется.

Тесты (+7): `FindEndpoints_FetchWithEmptyOptionsAllowed`,
`FindEndpoints_FetchPostPutPatchDeleteAreBlocked`, `FindEndpoints_SpreadWithoutMethodIsBlocked`,
`FindEndpoints_SpreadAfterGetIsBlocked`, `FindEndpoints_SpreadBeforeGetIsBlocked`,
`FindEndpoints_SafeGetNotBlockedByUnsafeSpreadEndpoint`,
`Engine_SpreadFetchIsSkippedButSafeFetchWorks`
(плюс существующие `FindEndpoints_FetchWithoutOptionsIsAllowed`,
`FindEndpoints_FetchWithDynamicMethodIsSkipped` — итого 9 по перечню ревью).

### Регрессионная проверка (§7 задания, повтор R1–R10)

**[синтаксис]** tree-sitter — 26/26 файлов (`src/RadioTray.Discovery` + тесты) чисты.
**[сборка]** и **[автотесты] НЕ выполнялись** — `dotnet`/`mono`/`msbuild` отсутствуют (§7);
статический подсчёт: Discovery.Tests **130** `[TestMethod]` (+24 в этой доработке) — это не прогон.
**[ручной]** live-тесты The-Radio/1.FM — не выполнялись (нет сборки и нет доступа к сети).

Статически проанализировано (влияние правок на уже покрытые сценарии):
- R1–R5-фиксации не ослаблены: `Engine_CancellationDuringHttpRequestIsNotReportedAsError`,
  `Engine_StopsAfterMaximumRequestCount` (лимит — предупреждение, не исключение),
  `Engine_SkipsApiRedirectToAnotherOriginWithWarning`, `Engine_UsesOneFmPublicApi…`,
  `JsonApiResolver_FindsOnlyLiteralGetEndpoints`, `Engine_CatalogCrawlHandlesCyclesAndDuplicates`
  (статус `Completed` — robots/sitemap-фикстуры сохранены).
- Ограничения: `MaxRequests=60`, `MaxCatalogPages=30`, `MaxApiRequests=8`, `MaxRedirects=5`,
  `MaxSitemaps`/`MaxSitemapUrls`, `MaxCatalogDepth`, `MaxIframeDepth`, `MaxPlaylistDepth` — не менялись.
- Безопасность: SSRF-проверка `IsPublicAddress` не изменялась (diff подтверждён), same-origin
  redirect, лимиты размеров ответов, отсутствие исполнения JavaScript — сохранены.
- Дедуп: повторные URL каталога/sitemap, циклы iframe, повторные API-запросы — покрыты
  существующими и адаптированными тестами; hop-слоты не задваивают первый ход.
- HTML-ссылки/каталог, robots/sitemap index, protocol-relative URL, data-track160, inline JSON,
  HLS/M3U8, iframe, вложенные плейлисты, 1.FM, Triton — код этих веток не менялся; тесты на них
  не удалялись.

**[непроверенное]** фактическая компиляция и прогон всех 130 тестов; поведение на реальных
сайтах. Данный раздел — результат анализа кода и статических проверок, а не прогона тестов.

## 14. Доработка RT-DISCOVERY-001-R11–R12 (третий этап по результатам независимого ревью)

Изменённые файлы: `IDiscoveryHttpClient.cs`, `SafeHttpDiscoveryClient.cs`,
`JsonApiResolver.cs` (код), `FakeDiscoveryHttpClient.cs` (тестовая инфраструктура),
`JsonApiDiscoveryTests.cs`, `SafeHttpDiscoveryClientTests.cs` (тесты).

### R11. Проверка каждого redirect-hop до сетевого обращения

- `IDiscoveryHttpClient.GetAsync` получил параметр `Func<Uri, bool>? isHopAllowed` —
  политику допустимости перехода. Вызывается для **каждого** redirect-hop **до** сетевого
  обращения и **до** расходования бюджетного слота: запрещённый hop не получает ни
  запроса, ни слота (`false` → `InvalidOperationException`, цепочка редиректов прерывается —
  обход через несколько переходов невозможен).
- `SafeHttpDiscoveryClient`: порядок для hop'а — политика (`isHopAllowed`) → слот бюджета
  (`tryAcquireRequestSlot`) → SSRF-фильтр (`ValidatePublicHttpUriAsync`) → отправка.
  Проверки SSRF/публичности IP сохранены без изменений; R6-обработка отмены/timeout не
  менялась. Добавлен тестовый конструктор `SafeHttpDiscoveryClient(options, HttpClient)`
  (не владеет переданным клиентом) — для проверки фактического списка сетевых обращений.
- `JsonApiResolver` передаёт в `GetAsync` политику `CatalogUrlPolicy.IsSameOrigin(hop, PageUri)`:
  same-origin проверяется каждым hop'ом до отправки (финальная проверка `FinalUri` сохранена
  как вторая линия обороны). Страницы и 1.FM политику не передают — их поведение не менялось.
- `FakeDiscoveryHttpClient` воспроизводит контракт клиента: политика → слот → факт hop-запроса
  (разрешённый hop-адрес попадает в `RequestedUris` — тесты видят фактический список запросов).

Тесты R11 (+9, из них +3 unit клиента и +6 engine):
1. `SameOriginRedirectHopIsAllowedAndExecuted` — same-origin hop разрешён, оба адреса в логе;
2. `CrossOriginRedirectHopIsBlockedBeforeHttpRequest` — unit: чужой origin отсутствует в
   фактическом логе `HttpMessageHandler` (только исходный запрос);
3. `RedirectHopToPrivateAddressIsBlockedBeforeHttpRequest` — unit: hop на `127.0.0.1`
   блокируется SSRF-фильтром до отправки (в логе только исходный адрес);
4. `Engine_SameOriginApiRedirectIsAllowedAndLogged` — поток найден, hop в `RequestedUris`;
5. `Engine_CrossOriginApiRedirectBlockedBeforeHttpRequest` — `evil.test` отсутствует в
   `RequestedUris`, кандидатов нет, предупреждение «редирект на другой origin»;
6. `Engine_BlockedCrossOriginDoesNotAffectSafeEndpoint` — заблокированный endpoint не мешает
   безопасному (в логе: safe-хоп есть, evil нет);
7. `Engine_MultipleSameOriginRedirectsWithinBudget` — цепочка из3 same-origin переходов
   в пределах `MaxRequests=6`, итоговый адрес в логе, без предупреждения о лимите;
8. `Engine_UserCancellationDuringApiRedirectDoesNotLeakProtectedHop` — отмена → `Cancelled`
   (R6), hop на чужой origin не выполняется;
9. `Engine_ApiTimeoutIsNotUserCancellationWithHopProtection` — timeout API → не `Cancelled`
   (R6), чужой origin не запрошен.

Требования «hop в общем бюджете» и «при исчерпании hop не выполняется» покрыты
существующими R7-тестами `Engine_RedirectHopsCountAgainstBudget` и
`Engine_RedirectHopIsSkippedWhenBudgetExhausted` (не изменялись).

### R12. Вычисляемые имена свойств в fetch

- `IsSafeGetFetch` при извлечении объекта options отслеживает позицию ключа
  (`{`/`,` → ожидается ключ, `:` → ожидается значение): `[` в позиции ключа —
  вычисляемое имя свойства (`['method']: …`). Любое такое имя блокируется с
  предупреждением «…вычисляемым именем свойства options…» **до** проверок значения:
  `['method']: 'POST'`, `['method']: 'GET'` и `['method']: dynamicValue` — все блокируются.
- Существующие блокировки сохранены: spread (R10), динамический `method`, необъектный и
  нераспознаваемый options (R5). Разрешаются: `fetch()` без второго аргумента, `{}`,
  `method:'GET'` без spread. `getJSON`/`axios.get` не менялись; JavaScript не исполняется.

Тесты R12 (+4): `FindEndpoints_ComputedPropertyNamePostIsBlocked`,
`FindEndpoints_ComputedPropertyNameGetIsBlocked`,
`FindEndpoints_ComputedPropertyNameWithDynamicValueIsBlocked`,
`FindEndpoints_AmbiguousOptionsVariantsAreSkipped` (необъектный, нераспознаваемый,
вычисляемый ключ — каждый с предупреждением).
Положительные сценарии (без второго аргумента, `{}`, `method:'GET'`, getJSON, axios.get)
покрыты существующими тестами R5/R10 — не удалялись и не ослаблялись; «небезопасный не
мешает безопасному» — существующий `FindEndpoints_SafeGetNotBlockedByUnsafeSpreadEndpoint`.

### Регрессионная проверка (§4 задания)

**[синтаксис]** tree-sitter — 26/26 файлов чисты (после R11–R12).
**[статический анализ]**: R1–R5 (отмена, общий бюджет, частичные результаты, группировка
JSON, методы fetch), R6 (отмена/timeout), R7 (слот до отправки hop'а — политика поставлена
перед слотом), R8 (sitemap), R9 (роли станций/потоков), R10 (spread) — правками не
затронуты или сохранены; SSRF `IsPublicAddress` не изменялся; поддержка 1.FM и Triton
не менялась (OneFmStreamResolver — только неизменённый вызов GetAsync с необязательными
параметрами). Старые тесты не удалялись и не изменялись: правки тестов — только
`FakeDiscoveryHttpClient` (расширение контракта) и добавления в два файла тестов.
**[сборка]** и **[автотесты] НЕ выполнялись** — `dotnet`/`mono`/`msbuild` отсутствуют (§7);
статический подсчёт: Discovery.Tests **143** `[TestMethod]` (+13 в этой доработке) — не прогон.
**[ручной]** live-проверки не выполнялись.
**[непроверенное]** фактическая компиляция и прогон; поведение на реальных сайтах.

### 14.1. Исправления замечаний независимого ревью R11 (R11-A, R11-B)

Изменённые файлы: `src/RadioTray.Discovery/SafeHttpDiscoveryClient.cs` (код),
`tests/RadioTray.Discovery.Tests/SafeHttpDiscoveryClientTests.cs` (тесты).

**R11-A — детерминизм тестов редиректов (DNS).**
Резолвинг DNS выделен в подменяемый `Func<string, Task<IPAddress[]>> _resolveDns`
(боевой дефолт — `Dns.GetHostAddressesAsync`, в тестах — стаб, возвращающий фиксированный
публичный IP `93.184.216.34`). Тестовый конструктор
`SafeHttpDiscoveryClient(options, HttpClient, resolveDns?)` позволяет подставить и handler,
и резолвер. Метод `ValidatePublicHttpUriAsync` стал экземплярным (доступ к резолверу);
его логика (схемы, внутренние имена, `IsPublicAddress`, тайм-аут ожидания) не менялась.
Все тесты редиректов детерминированы: подменённый handler фиксирует фактические запросы,
подменённый DNS исключает обращения к внешнему резолверу, сеть и сторонние серверы
не используются (проверки: same-origin выполняется; cross-origin блокируется до отправки;
в логе есть исходный адрес и нет запрещённого; loopback-redirect блокируется до отправки).

**R11-B — порядок проверок для redirect-hop: политика → SSRF → бюджетный слот → отправка.**
`ValidatePublicHttpUriAsync` перенесён **до** `tryAcquireRequestSlot`: запрещённый
адрес (по origin-политике или SSRF) больше не расходует бюджетный слот. Первый ход
по-прежнему оплачивается вызывающим кодом до `GetAsync` (проверка внутри клиента слот
не списывает — двойного списания нет). Порядок для каждого hop'а:
1) origin-политика; 2) SSRF-проверка адреса/публичности IP; 3) слот бюджета; 4) отправка.
`IsPublicAddress`, DNS-проверки и остальные SSRF-защиты не ослаблялись.

Тесты R11-B (+2 новых, +2 расширены счётчиком слотов; итого в файле 15):
- `SameOriginRedirectHopConsumesAdditionalBudgetSlot` — разрешённый hop вызывает
  `tryAcquire` ровно один раз (дополнительный слот), оба запроса в логе;
- `CrossOriginRedirectHopIsBlockedBeforeHttpRequest` — расширён: `slotRequests == 0`
  (блокировка без списания), в логе только исходный адрес, `evil.test` отсутствует;
- `RedirectHopToPrivateAddressIsBlockedBeforeHttpRequest` — расширён: `slotRequests == 0`
  (SSRF-блок без списания), `127.0.0.1` отсутствует в логе;
- `ExhaustedBudgetSkipsAllowedHopBeforeHttpRequest` — при `tryAcquire → false` hop-запрос
  не отправляется (в логе только исходный адрес), вызов слота — ровно один.

**Регрессия R1–R12:** правки ограничены `SafeHttpDiscoveryClient` и его тестами;
движок, fake-клиент, `JsonApiResolver` (R11-политика/R12) не менялись; поведение
1.FM и Triton не затрагивалось; существующие тесты не удалялись и не ослаблялись
(изменения — только в двух файлах тестов: подстановка DNS-стаба, счётчики слотов и
два новых теста). SSRF-фильтр `IsPublicAddress` — без изменений.

**Результаты проверок (этап R11-A/R11-B):**
- **[синтаксис]** tree-sitter — 26/26 файлов чисты.
- **[статический анализ]** — порядок проверок и подмена DNS прослежены (см. выше);
  старые тесты и их ожидаемые результаты не менялись.
- **[компиляция] НЕ выполнялась** — `dotnet`/`mono`/`msbuild` в среде отсутствуют (§7).
- **[автотесты] НЕ запускались** — та же причина. Статический подсчёт Discovery.Tests:
  **145** `[TestMethod]` (+2 к предыдущему этапу) — подсчёт не является прогоном.
- **[ручные проверки] НЕ выполнялись.**
