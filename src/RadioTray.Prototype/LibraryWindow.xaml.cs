using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using RadioTray.Application;
using RadioTray.Core.Entities;

namespace RadioTray.Prototype
{
    public partial class LibraryWindow : Window
    {
        private readonly RadioLibraryService _service;
        private readonly Action<StreamEndpoint> _playStream;
        private bool _loading;

        public LibraryWindow(RadioLibraryService service, Action<StreamEndpoint> playStream, bool favoritesOnly = false)
        {
            _service = service ?? throw new ArgumentNullException(nameof(service));
            _playStream = playStream ?? throw new ArgumentNullException(nameof(playStream));
            InitializeComponent();
            WindowLayoutManager.Attach(this, "Library", StationsColumn, StreamsColumn, LibrarySplitter);
            ConfigureContextMenus();
            LoadProfilesAndGenres();
            if (favoritesOnly)
            {
                FavoritesOnlyCheckBox.IsChecked = true;
                IncludeHiddenCheckBox.IsChecked = false;
                RefreshStations();
            }
        }

        private void Window_Activated(object sender, EventArgs e)
        {
            if (!_loading)
                RefreshStations();
        }

        private void LoadProfilesAndGenres()
        {
            _loading = true;
            var activeProfile = _service.GetOrCreateDefaultProfile();
            ProfileComboBox.ItemsSource = _service.GetProfiles();
            ProfileComboBox.SelectedValuePath = "Id";
            ProfileComboBox.SelectedValue = activeProfile.Id;

            ReloadGenres();
            _loading = false;

            RefreshStations();
        }

        private void ReloadGenres()
        {
            var currentFilter = GenreFilterComboBox.SelectedItem as GenreFilterItem;
            var genres = _service.GetGenres();
            var filters = new List<GenreFilterItem> { new GenreFilterItem(null, "Все жанры") };
            filters.AddRange(genres.Select(genre => new GenreFilterItem(genre.Id, genre.Name)));
            GenreFilterComboBox.ItemsSource = filters;
            GenreFilterComboBox.SelectedItem = filters.FirstOrDefault(item => item.Id == currentFilter?.Id) ?? filters[0];
            var genreChoices = new[] { "Поп", "Рок", "Альтернатива", "Метал", "Джаз", "Блюз", "Классика", "Электроника", "Танцевальная музыка", "Рэп / хип-хоп", "Регги", "Шансон", "Ретро", "Фолк", "Лаунж", "Разговорное радио", "Новости", "Юмор", "Спорт", "Детское радио", "Образование", "Религиозное", "Разная музыка" }
                .Concat(genres.Select(genre => genre.Name)).Distinct(StringComparer.CurrentCultureIgnoreCase)
                .OrderBy(name => name, StringComparer.CurrentCultureIgnoreCase).ToList();
            GenreAssignComboBox.ItemsSource = genreChoices;
        }

        private void RefreshStations()
        {
            var profile = ProfileComboBox.SelectedItem as ListenerProfile;
            if (profile == null)
                return;

            // Сохраняем выбор станции при обновлении списка после оценки,
            // избранного, скрытия или изменения жанра/поиска.
            var previouslySelectedId = SelectedStation?.Station.Id;

            var favoritesOnly = FavoritesOnlyCheckBox.IsChecked == true;
            var includeHidden = IncludeHiddenCheckBox.IsChecked == true;
            var search = SearchTextBox.Text?.Trim() ?? string.Empty;
            var genreFilter = GenreFilterComboBox.SelectedItem as GenreFilterItem;
            var rows = new List<StationListItem>();

            foreach (var station in _service.GetStations(profile.Id, favoritesOnly, includeHidden))
            {
                if (genreFilter?.Id.HasValue == true &&
                    !station.Streams.Any(stream => stream.GenreIds.Contains(genreFilter.Id.Value)))
                    continue;

                if (!string.IsNullOrWhiteSpace(search) &&
                    station.Name.IndexOf(search, StringComparison.CurrentCultureIgnoreCase) < 0 &&
                    !station.AlternateNames.Any(name => name.IndexOf(search, StringComparison.CurrentCultureIgnoreCase) >= 0))
                    continue;

                var preference = _service.GetStationPreference(profile.Id, station.Id);
                rows.Add(new StationListItem
                {
                    Station = station,
                    Name = station.Name,
                    SourceText = string.Join(", ", station.Sources
                        .Select(source => Uri.TryCreate(source.PageUrl, UriKind.Absolute, out var sourceUri) ? sourceUri.Host : source.PageUrl)
                        .Distinct(StringComparer.OrdinalIgnoreCase)),
                    WebsiteUrl = station.WebsiteUrl ?? string.Empty,
                    StreamCount = station.Streams.Count,
                    IsFavorite = preference?.IsFavorite ?? false,
                    FavoriteMark = preference?.IsFavorite == true ? "★" : "☆",
                    RatingText = preference?.Rating?.ToString() ?? "—",
                    IsHidden = preference?.IsHidden ?? false
                });
            }

            StationsGrid.ItemsSource = rows;

            // Возвращаем выделение, если станция осталась в текущей выборке.
            var restoredSelection = previouslySelectedId.HasValue
                ? rows.FirstOrDefault(row => row.Station.Id == previouslySelectedId.Value)
                : null;
            StationsGrid.SelectedItem = restoredSelection;
            var allStations = _service.GetAllStations();
            InfoTextBlock.Text = "В выборке: " + rows.Count + "; в библиотеке: " + allStations.Count + " станций, " + allStations.Sum(item => item.Streams.Count) + " потоков.";
            UpdateSelectionActions();
        }

        private void UpdateSelectionActions()
        {
            var selected = StationsGrid.SelectedItem as StationListItem;
            if (selected == null)
            {
                FavoriteButton.Content = "В избранное";
                DeleteButton.Content = "Удалить";
                GenreAssignComboBox.Text = string.Empty;
                RatingComboBox.SelectedIndex = 0;
                return;
            }

            FavoriteButton.Content = selected.IsFavorite ? "Убрать из избранного" : "В избранное";
            DeleteButton.Content = "Удалить";
            var profile = SelectedProfile;
            var preference = profile == null ? null : _service.GetStationPreference(profile.Id, selected.Station.Id);
            var genres = _service.GetGenres();
            var selectedStream = (StreamsGrid.SelectedItem as StreamListItem)?.Stream;
            GenreAssignComboBox.Text = selectedStream == null
                ? string.Empty
                : string.Join(", ", genres.Where(genre => selectedStream.GenreIds.Contains(genre.Id)).Select(genre => genre.Name));
            RatingComboBox.SelectedIndex = preference?.Rating ?? 0;
        }

        public void SelectStation(Guid stationId)
        {
            // Снимаем фильтры, чтобы выбранная из избранного станция точно попала в список.
            _loading = true;
            SearchTextBox.Clear();
            GenreFilterComboBox.SelectedIndex = 0;
            FavoritesOnlyCheckBox.IsChecked = false;
            IncludeHiddenCheckBox.IsChecked = true;
            _loading = false;

            RefreshStations();
            var row = (StationsGrid.ItemsSource as List<StationListItem>)?.FirstOrDefault(item => item.Station.Id == stationId);
            if (row == null)
                return;

            StationsGrid.SelectedItem = row;
            StationsGrid.ScrollIntoView(row);
            Activate();
        }

        private ListenerProfile SelectedProfile => ProfileComboBox.SelectedItem as ListenerProfile;
        private StationListItem SelectedStation => StationsGrid.SelectedItem as StationListItem;

        private void ProfileComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_loading)
                return;

            var profile = SelectedProfile;
            if (profile != null)
                _service.ActivateProfile(profile);
            RefreshStations();
        }

        private void NewProfileButton_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new ProfileNameDialog { Owner = this };
            if (dialog.ShowDialog() != true)
                return;

            try
            {
                var profile = _service.CreateProfile(dialog.ProfileName);
                _loading = true;
                ProfileComboBox.ItemsSource = _service.GetProfiles();
                ProfileComboBox.SelectedValuePath = "Id";
                ProfileComboBox.SelectedValue = profile.Id;
                _loading = false;
                RefreshStations();
            }
            catch (Exception ex)
            {
                _loading = false;
                MessageBox.Show(ex.Message, "RadioTray", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private void SearchTextBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (!_loading) RefreshStations();
        }

        private void GenreFilterComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!_loading) RefreshStations();
        }

        private void FilterCheckBox_Changed(object sender, RoutedEventArgs e)
        {
            if (!_loading) RefreshStations();
        }

        private void RefreshButton_Click(object sender, RoutedEventArgs e) => RefreshStations();

        private void StationsGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            var station = SelectedStation?.Station;
            var genres = _service.GetGenres().ToDictionary(genre => genre.Id, genre => genre.Name);
            StreamsGrid.ItemsSource = station == null
                ? null
                : station.Streams.Select(stream => new StreamListItem(stream, genres)).ToList();
            if (StreamsGrid.Items.Count > 0)
                StreamsGrid.SelectedIndex = 0;
            UpdateSelectionActions();
        }

        private void AssignGenreButton_Click(object sender, RoutedEventArgs e)
        {
            var selected = SelectedStation;
            var selectedStream = (StreamsGrid.SelectedItem as StreamListItem)?.Stream;
            var genreNames = (GenreAssignComboBox.Text ?? string.Empty)
                .Split(new[] { ',', ';', '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(name => name.Trim())
                .Where(name => name.Length > 0)
                .Distinct(StringComparer.CurrentCultureIgnoreCase)
                .ToList();
            if (selected == null || selectedStream == null)
            {
                MessageBox.Show("Сначала выберите конкретный поток в правой таблице.", "RadioTray",
                    MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            if (genreNames.Count == 0)
            {
                MessageBox.Show("Выберите или введите один или несколько жанров. Разделитель — запятая.", "RadioTray",
                    MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            try
            {
                var stationId = selected.Station.Id;
                foreach (var genreName in genreNames)
                    _service.AddGenreToStream(selectedStream.Id, genreName);
                _loading = true;
                ReloadGenres();
                _loading = false;
                RefreshStations();

                var rows = StationsGrid.ItemsSource as List<StationListItem>;
                StationsGrid.SelectedItem = rows?.FirstOrDefault(row => row.Station.Id == stationId);
                var streamRows = StreamsGrid.ItemsSource as List<StreamListItem>;
                StreamsGrid.SelectedItem = streamRows?.FirstOrDefault(row => row.Stream.Id == selectedStream.Id);
                GenreAssignComboBox.Text = string.Join(", ", genreNames);
                InfoTextBlock.Text = "Жанров назначено выбранному потоку: " + genreNames.Count + ".";
            }
            catch (Exception ex)
            {
                _loading = false;
                MessageBox.Show("Не удалось назначить жанр.\n\n" + ex.Message,
                    "RadioTray", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void StreamsGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            var stream = (StreamsGrid.SelectedItem as StreamListItem)?.Stream;
            var genres = _service.GetGenres();
            GenreAssignComboBox.Text = stream == null
                ? string.Empty
                : string.Join(", ", genres.Where(genre => stream.GenreIds.Contains(genre.Id)).Select(genre => genre.Name));
        }

        private void StreamsGrid_MouseDoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            // Запускаем только при двойном щелчке по строке, а не по пустому месту таблицы.
            var clickedRow = ItemsControl.ContainerFromElement(
                StreamsGrid, e.OriginalSource as DependencyObject) as DataGridRow;
            if (clickedRow == null)
                return;

            var stream = (clickedRow.Item as StreamListItem)?.Stream;
            if (stream == null)
                return;

            _playStream(stream);
            e.Handled = true;
        }

        private void PlayButton_Click(object sender, RoutedEventArgs e)
        {
            var station = SelectedStation?.Station;
            if (station == null)
                return;

            var stream = (StreamsGrid.SelectedItem as StreamListItem)?.Stream ?? station.Streams.FirstOrDefault();
            if (stream == null)
            {
                MessageBox.Show("У этой станции пока нет сохранённых потоков.", "RadioTray",
                    MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            _playStream(stream.Url);
        }

        private void FavoriteButton_Click(object sender, RoutedEventArgs e)
        {
            var profile = SelectedProfile;
            var station = SelectedStation;
            if (profile == null || station == null)
                return;

            _service.SetFavorite(profile.Id, station.Station.Id, !station.IsFavorite);
            RefreshStations();
        }

        private void RatingButton_Click(object sender, RoutedEventArgs e)
        {
            var profile = SelectedProfile;
            var station = SelectedStation;
            if (profile == null || station == null)
                return;

            int? rating = null;
            if (RatingComboBox.SelectedIndex > 0)
                rating = RatingComboBox.SelectedIndex;

            _service.SetRating(profile.Id, station.Station.Id, rating);
            RefreshStations();
        }

        private void DeleteButton_Click(object sender, RoutedEventArgs e)
        {
            var selected = SelectedStation;
            if (selected == null) return;

            var answer = MessageBox.Show(
                "Удалить станцию «" + selected.Station.Name + "», все её потоки и записи избранного из всех профилей? Это действие нельзя отменить.",
                "Подтверждение удаления", MessageBoxButton.YesNo, MessageBoxImage.Warning);
            if (answer != MessageBoxResult.Yes) return;

            try
            {
                _service.DeleteStation(selected.Station.Id);
                RefreshStations();
                InfoTextBlock.Text = "Станция и её потоки удалены из библиотеки.";
            }
            catch (Exception ex)
            {
                MessageBox.Show("Не удалось удалить станцию:\n\n" + ex.Message,
                    "RadioTray", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void ConfigureContextMenus()
        {
            var stationMenu = new ContextMenu();
            var favoriteItem = new MenuItem();
            favoriteItem.Click += (sender, args) => FavoriteButton_Click(sender, args);
            var deleteItem = new MenuItem { Header = "Удалить станцию" };
            deleteItem.Click += (sender, args) => DeleteButton_Click(sender, args);
            stationMenu.Items.Add(favoriteItem);
            stationMenu.Items.Add(deleteItem);
            stationMenu.Opened += (sender, args) =>
            {
                var selected = SelectedStation;
                favoriteItem.Header = selected?.IsFavorite == true
                    ? "Убрать станцию из избранного"
                    : "Добавить станцию в избранное";
                favoriteItem.IsEnabled = selected != null;
                deleteItem.IsEnabled = selected != null;
            };
            StationsGrid.ContextMenu = stationMenu;

            var streamMenu = new ContextMenu();
            var playItem = new MenuItem { Header = "Слушать поток" };
            playItem.Click += (sender, args) =>
            {
                var stream = (StreamsGrid.SelectedItem as StreamListItem)?.Stream;
                if (stream != null) _playStream(stream.Url);
            };
            streamMenu.Items.Add(playItem);
            StreamsGrid.ContextMenu = streamMenu;
        }

        private void StationsGrid_PreviewMouseRightButtonDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            var row = ItemsControl.ContainerFromElement(StationsGrid, e.OriginalSource as DependencyObject) as DataGridRow;
            if (row != null) StationsGrid.SelectedItem = row.Item;
        }

        private void StreamsGrid_PreviewMouseRightButtonDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            var row = ItemsControl.ContainerFromElement(StreamsGrid, e.OriginalSource as DependencyObject) as DataGridRow;
            if (row != null) StreamsGrid.SelectedItem = row.Item;
        }
        private sealed class GenreFilterItem
        {
            public GenreFilterItem(Guid? id, string name) { Id = id; Name = name; }
            public Guid? Id { get; }
            public string Name { get; }
        }

        private sealed class StreamListItem
        {
            public StreamListItem(StreamEndpoint stream, IDictionary<Guid, string> genres)
            {
                Stream = stream;
                Url = stream.Url;
                FormatText = stream.Format.ToString();
                BitrateText = stream.BitrateKbps.HasValue ? stream.BitrateKbps.Value + " кбит/с" : "неизвестно";
                GenresText = string.Join(", ", stream.GenreIds.Where(genres.ContainsKey).Select(id => genres[id]));
                if (string.IsNullOrWhiteSpace(GenresText))
                    GenresText = "Не указан";
            }

            public StreamEndpoint Stream { get; }
            public string Url { get; }
            public string FormatText { get; }
            public string BitrateText { get; }
            public string GenresText { get; }
        }

        private sealed class StationListItem
        {
            public Station Station { get; set; } = null!;
            public string Name { get; set; } = string.Empty;
            public string SourceText { get; set; } = string.Empty;
            public string WebsiteUrl { get; set; } = string.Empty;
            public int StreamCount { get; set; }
            public bool IsFavorite { get; set; }
            public string FavoriteMark { get; set; } = string.Empty;
            public string RatingText { get; set; } = string.Empty;
            public bool IsHidden { get; set; }
        }
    }
}