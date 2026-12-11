using System;
using System.Collections.Generic;
using System.Linq;

namespace RadioTray.Discovery
{
    /// <summary>
    /// Правила ограниченного обхода каталога: только исходный origin, нормализация URL,
    /// исключение служебных разделов и приоритет страниц станций.
    /// </summary>
    public static class CatalogUrlPolicy
    {
        // Служебные разделы, которые не ведут к страницам станций и не должны обходиться.
        private static readonly string[] ExcludedSegments =
        {
            "genre", "genres", "artist", "artists", "tag", "tags",
            "country", "countries", "city", "cities", "local",
            "help", "about", "contact", "promo", "login", "register", "account",
            "my", "myfav", "search", "events", "privacy", "terms", "ads", "banner"
        };

        // Сегменты, характерные для страниц отдельных радиостанций.
        // Используются только для приоритизации обхода, не как фильтр адресов.
        private static readonly string[] StationLikeSegments =
        {
            "radio", "station", "stations", "listen", "fm", "online"
        };

        /// <summary>Убирает фрагмент (#...) и приводит адрес к виду, пригодному для обхода.</summary>
        public static Uri Normalize(Uri uri)
        {
            if (uri == null) throw new ArgumentNullException(nameof(uri));
            if (string.IsNullOrEmpty(uri.Fragment)) return uri;

            var builder = new UriBuilder(uri) { Fragment = string.Empty };
            return builder.Uri;
        }

        /// <summary>Область обхода по умолчанию — только исходный origin (схема, хост, порт).</summary>
        public static bool IsSameOrigin(Uri left, Uri right)
        {
            if (left == null || right == null) return false;
            return string.Equals(left.Scheme, right.Scheme, StringComparison.OrdinalIgnoreCase) &&
                   string.Equals(left.Host, right.Host, StringComparison.OrdinalIgnoreCase) &&
                   left.Port == right.Port;
        }

        /// <summary>Служебные разделы каталога (жанры, авторы, промо и подобные) не обходим.</summary>
        public static bool IsExcludedPath(Uri uri)
        {
            if (uri == null) return true;

            var segments = uri.AbsolutePath
                .Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(segment => Uri.UnescapeDataString(segment).ToLowerInvariant());

            return segments.Any(segment => ExcludedSegments.Contains(segment));
        }

        /// <summary>Похож ли путь на страницу отдельной радиостанции (только для приоритета).</summary>
        public static bool IsStationLike(Uri uri)
        {
            if (uri == null) return false;

            var segments = uri.AbsolutePath
                .Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(segment => Uri.UnescapeDataString(segment).ToLowerInvariant());

            return segments.Any(segment => StationLikeSegments.Contains(segment));
        }

        /// <summary>Стабильная сортировка: страницы станций первыми, порядок документа сохраняется.</summary>
        public static IList<Uri> SortStationFirst(IEnumerable<Uri> uris)
        {
            return uris
                .Select((uri, index) => new { uri, index })
                .OrderByDescending(item => IsStationLike(item.uri))
                .ThenBy(item => item.index)
                .Select(item => item.uri)
                .ToList();
        }
    }
}
