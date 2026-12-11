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

Итог diff коммита реализации: **16 файлов, +1814 / −157**. Другие проекты и ветки не затрагивались.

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

**[синтаксис]** tree-sitter (c_sharp): 24 из 24 файлов `src/RadioTray.Discovery` и
`tests/RadioTray.Discovery.Tests` — без синтаксических ошибок.
**[тесты] НЕ ВЫПОЛНЕНЫ** — причина в §7. Числа ниже — статический подсчёт, а не прогон.

Discovery.Tests: **47 → 76** `[TestMethod]` (+29 новых, 5 файлов не менялись).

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
- **[синтаксис]** tree-sitter — 24/24 файла чисты (см. §6);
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

- SHA базового коммита: `156482e6cc7ae88fe3edb17ba62bedf5e591e356`
- SHA коммита реализации (код и тесты): `e54703c7050b3decc82fc0bb603ce995687dc7a8`
- SHA коммита настоящего отчёта: см. следующий коммит ветки (указан в итоговом отчёте публикации)
- Ветка: `rt-discovery-001-catalog-discovery`
- Draft PR: см. итоговый отчёт публикации
