using System;
using System.IO;
using Microsoft.Data.Sqlite;

namespace RadioTray.Persistence
{
    /// <summary>
    /// Создание подключений к локальной базе RadioTray и применение миграций.
    /// Один экземпляр подключения предназначен для одного короткого действия.
    /// </summary>
    public sealed class RadioTrayDatabase
    {
        public const int CurrentSchemaVersion = 2;

        private readonly string _databasePath;

        public RadioTrayDatabase(string databasePath)
        {
            if (string.IsNullOrWhiteSpace(databasePath))
                throw new ArgumentException("Не задан путь к базе данных.", nameof(databasePath));

            _databasePath = Path.GetFullPath(databasePath);
        }

        public string DatabasePath => _databasePath;

        /// <summary>Путь базы по умолчанию в профиле текущего пользователя Windows.</summary>
        public static string GetDefaultDatabasePath()
        {
            var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            return Path.Combine(localAppData, "RadioTray", "radio-tray.db");
        }

        /// <summary>Создаёт каталог, базу и применяет все недостающие миграции.</summary>
        public void Initialize()
        {
            var directory = Path.GetDirectoryName(_databasePath);
            if (string.IsNullOrEmpty(directory))
                throw new InvalidOperationException("Не удалось определить каталог базы данных.");

            Directory.CreateDirectory(directory);

            using (var connection = OpenConnection())
            {
                ExecuteNonQuery(connection, "PRAGMA journal_mode = WAL;");
                ExecuteNonQuery(connection, "PRAGMA synchronous = NORMAL;");
                DatabaseMigrator.ApplyPendingMigrations(connection);
            }
        }

        /// <summary>Открывает соединение с включёнными внешними ключами и тайм-аутом блокировки.</summary>
        public SqliteConnection OpenConnection()
        {
            var builder = new SqliteConnectionStringBuilder
            {
                DataSource = _databasePath,
                Mode = SqliteOpenMode.ReadWriteCreate,
                Cache = SqliteCacheMode.Shared,
                Pooling = true,
                DefaultTimeout = 5
            };

            var connection = new SqliteConnection(builder.ToString());
            connection.Open();

            try
            {
                ExecuteNonQuery(connection, "PRAGMA foreign_keys = ON;");
                ExecuteNonQuery(connection, "PRAGMA busy_timeout = 5000;");
                return connection;
            }
            catch
            {
                connection.Dispose();
                throw;
            }
        }

        private static void ExecuteNonQuery(SqliteConnection connection, string sql)
        {
            using (var command = connection.CreateCommand())
            {
                command.CommandText = sql;
                command.ExecuteNonQuery();
            }
        }
    }
}