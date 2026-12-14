using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using RadioTray.Application;
using RadioTray.Core.Discovery;
using RadioTray.Core.Entities;

namespace RadioTray.Prototype
{
    public partial class DiscoveryWindow : Window
    {
        private readonly StationDiscoveryService _discoveryService;
        private readonly RadioLibraryService _libraryService;
        private readonly Guid _profileId;
        private readonly Action<StreamEndpoint> _playStream;
        private readonly Guid? _siteId;
        private Dictionary<Guid, string> _genreCache;
        private CancellationTokenSource _searchCancellation;

        public DiscoveryWindow(
            StationDiscoveryService discoveryService,
            RadioLibraryService libraryService,
            Guid profileId,
            Action<StreamEndpoint> playStream,
            string initialPageUrl = null,
            Guid? siteId = null)
        {
            _discoveryService = discoveryService ?? throw new ArgumentNullException(nameof(discoveryService));
            _libraryService = libraryService ?? throw new ArgumentNullException(nameof(libraryService));
            _profileId = profileId;
            _playStream = playStream ?? throw new ArgumentNullException(nameof(playStream));
            _siteId = siteId;
            InitializeComponent();
            WindowLayoutManager.Attach(this, "Discovery", CandidatesColumn, DiscoveryStreamsColumn, DiscoverySplitter);
            ConfigureFavoriteContextMenus();
            if (!string.IsNullOrWhiteSpace(initialPageUrl)) PageUrlTextBox.Text = initialPageUrl;
            if (_siteId.HasValue)
                PageUrlTextBox.IsReadOnly = true;
            _genreCache = _libraryService.GetGenres().ToDictionary(genre => genre.Id, genre => genre.Name);
            GenreComboBox.ItemsSource = _genreCache.Values.OrderBy(name => name).ToList();
            if (_siteId.HasValue)
                LoadSavedSiteStations();
        }

        private void ConfigureFavoriteContextMenus()
        {
            var stationMenu = new ContextMenu();
            var addStation = new MenuItem { Header = "\u0414\u043e\u0431\u0430\u0432\u0438\u0442\u044c \u0441\u0442\u0430\u043d\u0446\u0438\u044e \u0432 \u0438\u0437\u0431\u0440\u0430\u043d\u043d\u043e\u0435" };
            addStation.Click += (sender, args) => SaveSelectedCandidate(false, true);
            stationMenu.Items.Add(addStation); CandidatesGrid.ContextMenu = stationMenu;
            var streamMenu = new ContextMenu();
            var addStream = new MenuItem { Header = "\u0414\u043e\u0431\u0430\u0432\u0438\u0442\u044c \u043f\u043e\u0442\u043e\u043a \u0432 \u0438\u0437\u0431\u0440\u0430\u043d\u043d\u043e\u0435" };
            addStream.Click += (sender, args) => SaveSelectedCandidate(true);
            streamMenu.Items.Add(addStream); StreamsGrid.ContextMenu = streamMenu;
        }

        private void CandidatesGrid_PreviewMouseRightButtonDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            var row = ItemsControl.ContainerFromElement(CandidatesGrid, e.OriginalSource as DependencyObject) as DataGridRow;
            if (row != null) CandidatesGrid.SelectedItem = row.Item;
        }

        private void StreamsGrid_PreviewMouseRightButtonDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            var row = ItemsControl.ContainerFromElement(StreamsGrid, e.OriginalSource as DependencyObject) as DataGridRow;
            if (row != null) StreamsGrid.SelectedItem = row.Item;
        }

        // Вызывается внешней командой «Найти станции на сайте»; поиск остаётся явным действием.
        public void StartSearch()
        {
            FindButton_Click(this, new RoutedEventArgs());
        }

        private async void FindButton_Click(object sender, RoutedEventArgs e)
        {
            var pageUrl = PageUrlTextBox.Text.Trim();
            if (!Uri.TryCreate(pageUrl, UriKind.Absolute, out var uri) ||
                (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            {
                MessageBox.Show("Укажите полный адрес сайта, начинающийся с http:// или https://.",
                    "RadioTray", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            _searchCancellation?.Cancel();
            var searchCancellation = new CancellationTokenSource();
            _searchCancellation = searchCancellation;
            SetSearching(true);
            // Для сайта прежние результаты не очищаем: повторный поиск дополняет сохранённый каталог.
            if (!_siteId.HasValue)
            {
                CandidatesGrid.ItemsSource = null;
                StreamsGrid.ItemsSource = null;
            }
            WarningsTextBlock.Text = string.Empty;
            StatusTextBlock.Text = "Анализирую страницу и доступные плейлисты…";
            InfoTextBlock.Text = "Это может занять несколько секунд.";

            try
            {
                var result = await _discoveryService.DiscoverAsync(uri.AbsoluteUri, searchCancellation.Token);
                if (result.Session.Status == DiscoverySessionStatus.Cancelled)
                {
                    StatusTextBlock.Text = "Поиск отменён.";
                    return;
                }
                // Сохраняем найденные станции в библиотеку автоматически, но не добавляем их в избранное.
                // Пользователь сам выбирает, какие станции и потоки ему нужны в избранном.
                var savedStations = await Task.Run(() =>
                {
                    var saved = new List<Station>();
                    foreach (var candidate in result.Session.Candidates)
                    {
                        try
                        {
                            var station = _libraryService.AddDiscoveredCandidate(_profileId, candidate, false);
                            if (_siteId.HasValue)
                            {
                                var sourceUrl = candidate.Streams
                                    .Select(stream => stream.FoundOnPageUrl)
                                    .FirstOrDefault(url => !string.IsNullOrWhiteSpace(url)) ?? uri.AbsoluteUri;
                                _libraryService.LinkStationToSite(_siteId.Value, station.Id, sourceUrl);
                            }
                            saved.Add(station);
                        }
                        catch (Exception saveError)
                        {
                            System.Diagnostics.Debug.WriteLine("Не удалось сохранить найденную станцию: " + saveError);
                        }
                    }
                    return saved;
                });

                var rows = _siteId.HasValue
                    ? LoadSavedSiteStations()
                    : savedStations.Select(station => new CandidateListItem(station)).ToList();

                if (!_siteId.HasValue)
                    CandidatesGrid.ItemsSource = rows;
                if (rows.Count > 0)
                    CandidatesGrid.SelectedIndex = 0;

                var streamCount = rows.Sum(row => row.StreamCount);
                StatusTextBlock.Text = result.Session.Status == DiscoverySessionStatus.CompletedWithWarnings
                    ? "Готово с предупреждениями: станций — " + rows.Count + ", потоков — " + streamCount + "."
                    : "Готово: станций-кандидатов — " + rows.Count + ", потоков — " + streamCount + ".";
                WarningsTextBlock.Text = result.Warnings.Count == 0
                    ? "Предупреждений нет. Потоки пока не проверены на реальную доступность."
                    : string.Join(Environment.NewLine, result.Warnings);
                InfoTextBlock.Text = rows.Count == 0
                    ? "Явные потоки не найдены. Возможно, сайт использует динамический плеер."
                    : "Выберите станцию, затем поток и действие.";
            }
            catch (OperationCanceledException)
            {
                StatusTextBlock.Text = "Поиск отменён.";
            }
            catch (Exception ex)
            {
                StatusTextBlock.Text = "Не удалось выполнить поиск.";
                WarningsTextBlock.Text = ex.Message;
            }
            finally
            {
                if (ReferenceEquals(_searchCancellation, searchCancellation))
                    _searchCancellation = null;
                searchCancellation.Dispose();
                if (IsLoaded)
                    SetSearching(false);
            }
        }

        private List<CandidateListItem> LoadSavedSiteStations()
        {
            if (!_siteId.HasValue)
                return new List<CandidateListItem>();

            var rows = _libraryService.GetStationsForSite(_siteId.Value)
                .Select(station => new CandidateListItem(station))
                .ToList();
            CandidatesGrid.ItemsSource = rows;
            return rows;
        }

        private void SetSearching(bool searching)
        {
            FindButton.IsEnabled = !searching;
            CancelButton.IsEnabled = searching;
            PageUrlTextBox.IsEnabled = !searching;
        }

        private void CancelButton_Click(object sender, RoutedEventArgs e)
        {
            _searchCancellation?.Cancel();
        }

        private void CandidatesGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            var station = (CandidatesGrid.SelectedItem as CandidateListItem)?.Station;
            StreamsGrid.ItemsSource = station == null
                ? null
                : station.Streams
                    .OrderBy(stream => stream.Format == StreamFormat.DirectAudio ? 0 : 1)
                    .Select(stream => new StreamListItem(stream, _genreCache))
                    .ToList();

            if (StreamsGrid.Items.Count > 0)
                StreamsGrid.SelectedIndex = 0;

            GenreComboBox.Text = (StreamsGrid.SelectedItem as StreamListItem)?.GenresText ?? string.Empty;
        }

        private void StreamsGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            GenreComboBox.Text = (StreamsGrid.SelectedItem as StreamListItem)?.GenresText ?? string.Empty;
        }

        private void ListenButton_Click(object sender, RoutedEventArgs e)
        {
            var stream = (StreamsGrid.SelectedItem as StreamListItem)?.Stream;
            if (stream == null)
            {
                MessageBox.Show("Сначала выберите поток.", "RadioTray",
                    MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            _playStream(stream);
        }

        private void StreamsGrid_MouseDoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            var clickedRow = ItemsControl.ContainerFromElement(
                StreamsGrid, e.OriginalSource as DependencyObject) as DataGridRow;
            if (clickedRow == null)
                return;

            var stream = (clickedRow.Item as StreamListItem)?.Stream;
            if (stream == null)
                return;

            StreamsGrid.SelectedItem = clickedRow.Item;
            _playStream(stream.Url);
        }

        private void AddToLibraryButton_Click(object sender, RoutedEventArgs e)
        {
            SaveSelectedCandidate(false);
        }

        private void AddFavoriteStationButton_Click(object sender, RoutedEventArgs e) => SaveSelectedCandidate(false, true);
        private void AddFavoriteButton_Click(object sender, RoutedEventArgs e)
        {
            SaveSelectedCandidate(true);
        }

        private void AssignGenreButton_Click(object sender, RoutedEventArgs e)
        {
            var selectedStream = (StreamsGrid.SelectedItem as StreamListItem)?.Stream;
            if (selectedStream == null)
            {
                MessageBox.Show("Сначала выберите поток.", "RadioTray", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            var genreNames = (GenreComboBox.Text ?? string.Empty)
                .Split(new[] { ',', ';', '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(name => name.Trim())
                .Where(name => name.Length > 0)
                .Distinct(StringComparer.CurrentCultureIgnoreCase)
                .ToList();
            if (genreNames.Count == 0)
            {
                MessageBox.Show("Введите или выберите жанр.", "RadioTray", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            try
            {
                var stationId = selectedStream.StationId;
                var streamId = selectedStream.Id;
                foreach (var genreName in genreNames)
                    _libraryService.AddGenreToStream(streamId, genreName);

                _genreCache = _libraryService.GetGenres().ToDictionary(genre => genre.Id, genre => genre.Name);
                GenreComboBox.ItemsSource = _genreCache.Values.OrderBy(name => name).ToList();

                List<CandidateListItem> rows;
                if (_siteId.HasValue)
                {
                    rows = LoadSavedSiteStations();
                }
                else
                {
                    rows = CandidatesGrid.ItemsSource as List<CandidateListItem> ?? new List<CandidateListItem>();
                    var refreshedStation = _libraryService.GetAllStations().FirstOrDefault(item => item.Id == stationId);
                    var index = rows.FindIndex(item => item.Station.Id == stationId);
                    if (refreshedStation != null && index >= 0)
                        rows[index] = new CandidateListItem(refreshedStation);
                    CandidatesGrid.ItemsSource = null;
                    CandidatesGrid.ItemsSource = rows;
                }

                var selectedRow = rows.FirstOrDefault(item => item.Station.Id == stationId);
                if (selectedRow != null)
                {
                    CandidatesGrid.SelectedItem = selectedRow;
                    StreamsGrid.SelectedItem = (StreamsGrid.ItemsSource as List<StreamListItem>)?
                        .FirstOrDefault(item => item.Stream.Id == streamId);
                }

                InfoTextBlock.Text = "Жанр назначен выбранному потоку.";
            }
            catch (Exception ex)
            {
                MessageBox.Show("Не удалось назначить жанр потоку.\n\n" + ex.Message,
                    "RadioTray", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void SaveSelectedCandidate(bool favorite, bool favoriteStation = false)
        {
            var station = (CandidatesGrid.SelectedItem as CandidateListItem)?.Station;
            if (station == null)
            {
                MessageBox.Show("Сначала выберите станцию.", "RadioTray",
                    MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            try
            {
                var selectedStream = (StreamsGrid.SelectedItem as StreamListItem)?.Stream;
                if (favorite && selectedStream == null)
                    throw new InvalidOperationException("Сначала выберите конкретный поток для избранного.");

                if (favoriteStation)
                {
                    var preference = _libraryService.GetStationPreference(_profileId, station.Id);
                    if (preference?.IsFavorite == true)
                    {
                        MessageBox.Show(
                            "Станция «" + station.Name + "» уже находится в избранном.",
                            "RadioTray", MessageBoxButton.OK, MessageBoxImage.Information);
                        return;
                    }

                    _libraryService.SetFavorite(_profileId, station.Id, true);
                }

                if (favorite && selectedStream != null)
                    _libraryService.SetStreamFavorite(_profileId, selectedStream.Id, true);

                _genreCache = _libraryService.GetGenres().ToDictionary(genre => genre.Id, genre => genre.Name);
                GenreComboBox.ItemsSource = _genreCache.Values.OrderBy(name => name).ToList();
                if (_siteId.HasValue)
                    LoadSavedSiteStations();
                StatusTextBlock.Text = favoriteStation
                    ? "Станция «" + station.Name + "» добавлена в избранные станции."
                    : favorite
                        ? "Поток станции «" + station.Name + "» добавлен в избранные потоки."
                        : "Станция «" + station.Name + "» уже сохранена в библиотеке.";
                InfoTextBlock.Text = "Результаты сохранены. Можно продолжить поиск или закрыть окно.";
            }
            catch (Exception ex)
            {
                MessageBox.Show("Не удалось сохранить выбранную запись.\n\n" + ex.Message,
                    "RadioTray", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void Window_Closing(object sender, System.ComponentModel.CancelEventArgs e)
        {
            _searchCancellation?.Cancel();
            _searchCancellation?.Dispose();
            _searchCancellation = null;
        }

        private sealed class CandidateListItem
        {
            public CandidateListItem(Station station)
            {
                Station = station;
                Name = station.Name;
                StreamCount = station.Streams.Count;
            }

            public Station Station { get; }
            public string Name { get; }
            public int StreamCount { get; }
        }

        private sealed class StreamListItem
        {
            public StreamListItem(StreamEndpoint stream, IDictionary<Guid, string> genres)
            {
                Stream = stream;
                Name = string.IsNullOrWhiteSpace(stream.DisplayName) ? "Без названия" : stream.DisplayName;
                Url = stream.Url;
                FormatText = stream.Format.ToString();
                BitrateText = stream.BitrateKbps.HasValue ? stream.BitrateKbps.Value + " кбит/с" : "неизвестно";
                GenresText = string.Join(", ", stream.GenreIds.Where(genres.ContainsKey).Select(id => genres[id]));
                if (string.IsNullOrWhiteSpace(GenresText))
                    GenresText = "Не указан";
            }

            public StreamEndpoint Stream { get; }
            public string Name { get; }
            public string Url { get; }
            public string FormatText { get; }
            public string BitrateText { get; }
            public string GenresText { get; }
        }
    }
}