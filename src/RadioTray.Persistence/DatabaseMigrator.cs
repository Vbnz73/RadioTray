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
                throw new InvalidOperationException("База создана более новой версией RadioTray. Обновите приложение.");

            if (version < 1)
            {
                ApplyInitialSchema(connection);
                version = 1;
            }

            if (version < 2)
                ApplyMigration(connection, 2, "RadioTray.Persistence.Migrations.002_Sites_And_StreamFavorites.sql");

            if (version < 3)
                ApplyMigration(connection, 3, "RadioTray.Persistence.Migrations.003_SiteFavorites.sql");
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
            ApplyMigration(connection, 1, "RadioTray.Persistence.Migrations.001_InitialSchema.sql");
        }

        private static void ApplyMigration(SqliteConnection connection, int targetVersion, string resourceName)
        {
            using (var transaction = connection.BeginTransaction())
            {
                try
                {
                    var assembly = typeof(DatabaseMigrator).GetTypeInfo().Assembly;
                    using (var stream = assembly.GetManifestResourceStream(resourceName))
                    {
                        if (stream == null)
                            throw new InvalidOperationException("Не найдена миграция базы: " + resourceName);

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
                        command.CommandText = "PRAGMA user_version = " + targetVersion + ";";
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
