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
        private readonly Action<string> _playStream;
        private CancellationTokenSource _searchCancellation;

        public DiscoveryWindow(
            StationDiscoveryService discoveryService,
            RadioLibraryService libraryService,
            Guid profileId,
            Action<string> playStream,
            string initialPageUrl = null)
        {
            _discoveryService = discoveryService ?? throw new ArgumentNullException(nameof(discoveryService));
            _libraryService = libraryService ?? throw new ArgumentNullException(nameof(libraryService));
            _profileId = profileId;
            _playStream = playStream ?? throw new ArgumentNullException(nameof(playStream));
            InitializeComponent();
            ConfigureFavoriteContextMenus();
            if (!string.IsNullOrWhiteSpace(initialPageUrl)) PageUrlTextBox.Text = initialPageUrl;
            GenreComboBox.ItemsSource = _libraryService.GetGenres().Select(genre => genre.Name).ToList();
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
            CandidatesGrid.ItemsSource = null;
            StreamsGrid.ItemsSource = null;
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
                var savedCount = await Task.Run(() =>
                {
                    var count = 0;
                    foreach (var candidate in result.Session.Candidates)
                    {
                        try { _libraryService.AddDiscoveredCandidate(_profileId, candidate, false); count++; }
                        catch (Exception saveError) { System.Diagnostics.Debug.WriteLine("Не удалось сохранить найденную станцию: " + saveError); }
                    }
                    return count;
                });

                var rows = result.Session.Candidates
                    .Select(candidate => new CandidateListItem(candidate))
                    .ToList();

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
            var candidate = (CandidatesGrid.SelectedItem as CandidateListItem)?.Candidate;
            StreamsGrid.ItemsSource = candidate == null
                ? null
                : candidate.Streams
                    // Сначала показываем прямые аудиопотоки: у некоторых сайтов HLS-ссылка
                    // в каталоге устарела, а AAC/MP3-вариант рядом продолжает работать.
                    .OrderBy(stream => stream.Format == StreamFormat.DirectAudio ? 0 : 1)
                    .Select(stream => new StreamListItem(stream))
                    .ToList();
            GenreComboBox.Text = candidate?.GenreNames.FirstOrDefault() ?? string.Empty;

            if (StreamsGrid.Items.Count > 0)
                StreamsGrid.SelectedIndex = 0;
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

            _playStream(stream.Url);
        }

        // Двойной щелчок именно по строке потока запускает его сразу,
        // без необходимости нажимать отдельную кнопку «Слушать поток».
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

        private void SaveSelectedCandidate(bool favorite, bool favoriteStation = false)
        {
            var candidate = (CandidatesGrid.SelectedItem as CandidateListItem)?.Candidate;
            if (candidate == null)
            {
                MessageBox.Show("Сначала выберите найденную станцию.", "RadioTray",
                    MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            try
            {
                var selectedGenre = GenreComboBox.Text.Trim();
                if (!string.IsNullOrWhiteSpace(selectedGenre) &&
                    !candidate.GenreNames.Any(name => string.Equals(name, selectedGenre, StringComparison.OrdinalIgnoreCase)))
                    candidate.GenreNames.Add(selectedGenre);

                var selectedStream = (StreamsGrid.SelectedItem as StreamListItem)?.Stream;
                if (favorite && selectedStream == null)
                    throw new InvalidOperationException("Сначала выберите конкретный поток для избранного.");

                // Сохраняем найденную станцию и её потоки. В избранное добавляем только выбранный поток.
                var station = _libraryService.AddDiscoveredCandidate(_profileId, candidate, false);
                if (favoriteStation) _libraryService.SetFavorite(_profileId, station.Id, true);
                if (favorite && selectedStream != null)
                {
                    var savedStream = station.Streams.FirstOrDefault(item => string.Equals(item.Url, selectedStream.Url, StringComparison.Ordinal));
                    if (savedStream == null) throw new InvalidOperationException("\u0412\u044b\u0431\u0440\u0430\u043d\u043d\u044b\u0439 \u043f\u043e\u0442\u043e\u043a \u043d\u0435 \u043d\u0430\u0439\u0434\u0435\u043d \u0432 \u0441\u043e\u0445\u0440\u0430\u043d\u0451\u043d\u043d\u043e\u0439 \u0441\u0442\u0430\u043d\u0446\u0438\u0438.");
                    _libraryService.SetStreamFavorite(_profileId, savedStream.Id, true);
                }
                var savedGenre = GenreComboBox.Text;
                GenreComboBox.ItemsSource = _libraryService.GetGenres().Select(genre => genre.Name).ToList();
                GenreComboBox.Text = savedGenre;
                StatusTextBlock.Text = favoriteStation
                    ? "\u0421\u0442\u0430\u043d\u0446\u0438\u044f \u00ab" + station.Name + "\u00bb \u0434\u043e\u0431\u0430\u0432\u043b\u0435\u043d\u0430 \u0432 \u0438\u0437\u0431\u0440\u0430\u043d\u043d\u044b\u0435 \u0441\u0442\u0430\u043d\u0446\u0438\u0438."
                    : favorite
                        ? "\u041f\u043e\u0442\u043e\u043a \u0441\u0442\u0430\u043d\u0446\u0438\u0438 \u00ab" + station.Name + "\u00bb \u0434\u043e\u0431\u0430\u0432\u043b\u0435\u043d \u0432 \u0438\u0437\u0431\u0440\u0430\u043d\u043d\u044b\u0435 \u043f\u043e\u0442\u043e\u043a\u0438."
                        : "\u0421\u0442\u0430\u043d\u0446\u0438\u044f \u00ab" + station.Name + "\u00bb \u0434\u043e\u0431\u0430\u0432\u043b\u0435\u043d\u0430 \u0432 \u0431\u0438\u0431\u043b\u0438\u043e\u0442\u0435\u043a\u0443.";
                InfoTextBlock.Text = "Можно продолжить поиск или закрыть это окно.";
            }
            catch (Exception ex)
            {
                MessageBox.Show("Не удалось сохранить станцию.\n\n" + ex.Message,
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
            public CandidateListItem(StationCandidate candidate)
            {
                Candidate = candidate;
                Name = candidate.Name;
                StreamCount = candidate.Streams.Count;
                GenresText = candidate.GenreNames.Count == 0 ? "Не определён" : string.Join(", ", candidate.GenreNames);
            }

            public StationCandidate Candidate { get; }
            public string Name { get; }
            public int StreamCount { get; }
            public string GenresText { get; }
        }

        private sealed class StreamListItem
        {
            public StreamListItem(StreamCandidate stream)
            {
                Stream = stream;
                Name = string.IsNullOrWhiteSpace(stream.Label) ? "Без названия" : stream.Label;
                Url = stream.Url;
                FormatText = stream.Format.ToString();
                BitrateText = stream.BitrateKbps.HasValue ? stream.BitrateKbps.Value + " кбит/с" : "неизвестно";
            }

            public StreamCandidate Stream { get; }
            public string Name { get; }
            public string Url { get; }
            public string FormatText { get; }
            public string BitrateText { get; }
        }
    }
}