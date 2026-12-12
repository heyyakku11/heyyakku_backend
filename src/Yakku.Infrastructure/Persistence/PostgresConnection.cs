using Npgsql;

namespace Yakku.Infrastructure.Persistence
{
    public static class PostgresConnection
    {
        public static string Normalize(string connectionString)
        {
            if (!connectionString.StartsWith("postgres://", StringComparison.OrdinalIgnoreCase) &&
                !connectionString.StartsWith("postgresql://", StringComparison.OrdinalIgnoreCase))
            {
                return connectionString;
            }

            var uri = new Uri(connectionString);
            var userInfo = uri.UserInfo.Split(':', 2);
            var builder = new NpgsqlConnectionStringBuilder
            {
                Host = uri.Host,
                Port = uri.IsDefaultPort ? 5432 : uri.Port,
                Database = uri.AbsolutePath.Trim('/'),
                Username = Uri.UnescapeDataString(userInfo[0]),
                Password = userInfo.Length > 1 ? Uri.UnescapeDataString(userInfo[1]) : string.Empty,
                SslMode = ReadSslMode(uri)
            };

            return builder.ConnectionString;
        }

        /// <summary>
        /// The URL's <c>sslmode</c> when it states one (a local Postgres without TLS needs <c>disable</c>), otherwise
        /// TLS is required.
        /// </summary>
        private static SslMode ReadSslMode(Uri uri)
        {
            foreach (var pair in uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                var parts = pair.Split('=', 2);
                if (parts.Length != 2 || !parts[0].Equals("sslmode", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                // libpq writes verify-ca and verify-full; Npgsql names them VerifyCA and VerifyFull.
                var value = Uri.UnescapeDataString(parts[1]).Replace("-", string.Empty);
                return Enum.TryParse<SslMode>(value, ignoreCase: true, out var mode) && Enum.IsDefined(mode)
                    ? mode
                    : throw new InvalidOperationException("The database URL has an unrecognised sslmode.");
            }

            return SslMode.Require;
        }
    }
}
