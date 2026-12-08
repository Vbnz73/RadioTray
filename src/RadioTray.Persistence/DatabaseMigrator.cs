using System;
using System.IO;
using System.Reflection;
using Microsoft.Data.Sqlite;

namespace RadioTray.Persistence
{
    internal static class DatabaseMigrator
    {
        internal static void ApplyPendingMigrations(SqliteConnection connection)
        {
            var version = ReadSchemaVersion(connection);
            if (version > RadioTrayDatabase.CurrentSchemaVersion)
            {
                throw new InvalidOperationException(
                    "База создана более новой версией RadioTray. Обновите приложение.");
            }

            if (version < 1)
                ApplyInitialSchema(connection);
        }

        private static int ReadSchemaVersion(SqliteConnection connection)
        {
            using (var command = connection.CreateCommand())
            {
                command.CommandText = "PRAGMA user_version;";
                return Convert.ToInt32(command.ExecuteScalar());
            }
        }

        private static void ApplyInitialSchema(SqliteConnection connection)
        {
            using (var transaction = connection.BeginTransaction())
            {
                try
                {
                    var assembly = typeof(DatabaseMigrator).GetTypeInfo().Assembly;
                    const string resourceName = "RadioTray.Persistence.Migrations.001_InitialSchema.sql";

                    using (var stream = assembly.GetManifestResourceStream(resourceName))
                    {
                        if (stream == null)
                            throw new InvalidOperationException("Не найден файл начальной миграции базы.");

                        using (var reader = new StreamReader(stream))
                        using (var command = connection.CreateCommand())
                        {
                            command.Transaction = transaction;
                            command.CommandText = reader.ReadToEnd();
                            command.ExecuteNonQuery();
                        }
                    }

                    using (var command = connection.CreateCommand())
                    {
                        command.Transaction = transaction;
                        command.CommandText = "PRAGMA user_version = 1;";
                        command.ExecuteNonQuery();
                    }

                    transaction.Commit();
                }
                catch
                {
                    transaction.Rollback();
                    throw;
                }
            }
        }
    }
}