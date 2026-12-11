using System.Data.Common;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Yakku.Application.Diagnostics;

namespace Yakku.Infrastructure.Persistence
{
    // EF Core interceptors feeding AuthPerf. Each one returns immediately unless the current request has an AuthPerf
    // scope (only the OTP send/verify routes do), so every other endpoint pays one AsyncLocal read per event.
    //
    // What the numbers mean:
    //   Db.ConnectionOpen  - DbConnection.OpenAsync. For Npgsql that is the pool checkout: it includes any wait for a
    //                        free slot AND, when the pool has to grow, the physical connect + auth. Npgsql does not
    //                        report those separately here; the sampler's db.client.connection.wait_time / create_time
    //                        metrics do.
    //   Db.Cmd.<VERB>.<table> - time for the command to execute until the reader is returned / the statement finishes.
    //                        It does not include connection acquisition.
    //   Db.TransactionBegin / Db.TransactionCommit / Db.TransactionRollback - the round trips for those statements.

    public sealed class AuthPerfConnectionInterceptor : DbConnectionInterceptor
    {
        // Independent cross-check of EF's own Duration: our own stopwatch from ConnectionOpening to ConnectionOpened,
        // keyed by EF's connection id. It also covers any interceptor/EF work around OpenAsync that Duration excludes.
        // Reported as Db.ConnectionOpenWall; if it matches Db.ConnectionOpen, EF's figure is the OpenAsync wall time.
        private static readonly global::System.Collections.Concurrent.ConcurrentDictionary<Guid, long> OpenStarts = new();

        public override ValueTask<InterceptionResult> ConnectionOpeningAsync(
            DbConnection connection,
            ConnectionEventData eventData,
            InterceptionResult result,
            CancellationToken cancellationToken = default)
        {
            if (AuthPerf.Current is not null)
            {
                OpenStarts[eventData.ConnectionId] = global::System.Diagnostics.Stopwatch.GetTimestamp();
            }

            return new ValueTask<InterceptionResult>(result);
        }

        public override Task ConnectionOpenedAsync(
            DbConnection connection,
            ConnectionEndEventData eventData,
            CancellationToken cancellationToken = default)
        {
            AuthPerf.RecordDetail("Db.ConnectionOpen", eventData.Duration.TotalMilliseconds, true, null);
            if (OpenStarts.TryRemove(eventData.ConnectionId, out var started))
            {
                AuthPerf.RecordDetail(
                    "Db.ConnectionOpenWall",
                    global::System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds,
                    true,
                    null);
            }

            return Task.CompletedTask;
        }

        public override void ConnectionOpened(DbConnection connection, ConnectionEndEventData eventData)
        {
            AuthPerf.RecordDetail("Db.ConnectionOpen", eventData.Duration.TotalMilliseconds, true, null);
        }

        public override Task ConnectionFailedAsync(
            DbConnection connection,
            ConnectionErrorEventData eventData,
            CancellationToken cancellationToken = default)
        {
            OpenStarts.TryRemove(eventData.ConnectionId, out _);
            AuthPerf.RecordDetail(
                "Db.ConnectionOpen", eventData.Duration.TotalMilliseconds, false, eventData.Exception.GetType().Name);
            return Task.CompletedTask;
        }
    }

    public sealed partial class AuthPerfCommandInterceptor : DbCommandInterceptor
    {
        public override ValueTask<DbDataReader> ReaderExecutedAsync(
            DbCommand command,
            CommandExecutedEventData eventData,
            DbDataReader result,
            CancellationToken cancellationToken = default)
        {
            Record(command, eventData.Duration, null);
            return new ValueTask<DbDataReader>(result);
        }

        public override DbDataReader ReaderExecuted(
            DbCommand command,
            CommandExecutedEventData eventData,
            DbDataReader result)
        {
            Record(command, eventData.Duration, null);
            return result;
        }

        public override ValueTask<int> NonQueryExecutedAsync(
            DbCommand command,
            CommandExecutedEventData eventData,
            int result,
            CancellationToken cancellationToken = default)
        {
            Record(command, eventData.Duration, null, result);
            return new ValueTask<int>(result);
        }

        public override int NonQueryExecuted(DbCommand command, CommandExecutedEventData eventData, int result)
        {
            Record(command, eventData.Duration, null, result);
            return result;
        }

        public override ValueTask<object?> ScalarExecutedAsync(
            DbCommand command,
            CommandExecutedEventData eventData,
            object? result,
            CancellationToken cancellationToken = default)
        {
            Record(command, eventData.Duration, null);
            return new ValueTask<object?>(result);
        }

        public override object? ScalarExecuted(DbCommand command, CommandExecutedEventData eventData, object? result)
        {
            Record(command, eventData.Duration, null);
            return result;
        }

        public override Task CommandFailedAsync(
            DbCommand command,
            CommandErrorEventData eventData,
            CancellationToken cancellationToken = default)
        {
            Record(command, eventData.Duration, eventData.Exception.GetType().Name);
            return Task.CompletedTask;
        }

        public override void CommandFailed(DbCommand command, CommandErrorEventData eventData)
        {
            Record(command, eventData.Duration, eventData.Exception.GetType().Name);
        }

        private static void Record(DbCommand command, TimeSpan duration, string? exceptionType, int? rows = null)
        {
            if (AuthPerf.Current is null)
            {
                return;
            }

            AuthPerf.RecordDetail(
                Label(command.CommandText),
                duration.TotalMilliseconds,
                exceptionType is null,
                exceptionType,
                rows is null ? null : "RowsAffected:" + rows);
        }

        /// <summary>
        /// "Db.Cmd.SELECT.users": the verb and first table only. EF command text holds parameter placeholders, never
        /// values, and nothing but this label is logged.
        /// </summary>
        private static string Label(string sql)
        {
            var text = sql.AsSpan().TrimStart();
            var end = text.IndexOfAny(" \r\n\t".AsSpan());
            var verb = (end < 0 ? text : text[..end]).ToString().ToUpperInvariant();
            if (verb.Length is 0 or > 12)
            {
                verb = "SQL";
            }

            var table = TableRegex().Match(sql);
            var label = table.Success ? $"Db.Cmd.{verb}.{table.Groups[1].Value}" : $"Db.Cmd.{verb}";
            return sql.Contains("FOR UPDATE", StringComparison.OrdinalIgnoreCase) ? label + ".ForUpdate" : label;
        }

        [GeneratedRegex("""\b(?:FROM|INTO|UPDATE)\s+"?([A-Za-z_][A-Za-z0-9_]*)"?""", RegexOptions.IgnoreCase)]
        private static partial Regex TableRegex();
    }

    /// <summary>
    /// "Db.SaveChanges": the whole SaveChangesAsync call on a verify request (change detection, connection open,
    /// commands and commit), with the number of rows written. It overlaps the Db.Cmd/ConnectionOpen entries inside it.
    /// </summary>
    public sealed class AuthPerfSaveChangesInterceptor : SaveChangesInterceptor
    {
        // A DbContext runs one SaveChanges at a time, so one start timestamp per context is enough.
        private static readonly global::System.Runtime.CompilerServices.ConditionalWeakTable<
            Microsoft.EntityFrameworkCore.DbContext, global::System.Runtime.CompilerServices.StrongBox<long>> Starts = new();

        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData,
            InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            if (eventData.Context is { } context
                && AuthPerf.Current?.Endpoint.EndsWith("VerifyOtp", StringComparison.Ordinal) == true)
            {
                Starts.AddOrUpdate(context, new(global::System.Diagnostics.Stopwatch.GetTimestamp()));
            }

            return new ValueTask<InterceptionResult<int>>(result);
        }

        public override ValueTask<int> SavedChangesAsync(
            SaveChangesCompletedEventData eventData,
            int result,
            CancellationToken cancellationToken = default)
        {
            Finish(eventData.Context, null, "RowsAffected:" + result);
            return new ValueTask<int>(result);
        }

        public override Task SaveChangesFailedAsync(
            DbContextErrorEventData eventData,
            CancellationToken cancellationToken = default)
        {
            Finish(eventData.Context, eventData.Exception.GetType().Name, null);
            return Task.CompletedTask;
        }

        public override Task SaveChangesCanceledAsync(
            DbContextEventData eventData,
            CancellationToken cancellationToken = default)
        {
            Finish(eventData.Context, nameof(OperationCanceledException), null);
            return Task.CompletedTask;
        }

        private static void Finish(Microsoft.EntityFrameworkCore.DbContext? context, string? exceptionType, string? info)
        {
            if (context is null || !Starts.TryGetValue(context, out var start))
            {
                return;
            }

            Starts.Remove(context);
            AuthPerf.RecordDetail(
                "Db.SaveChanges",
                global::System.Diagnostics.Stopwatch.GetElapsedTime(start.Value).TotalMilliseconds,
                exceptionType is null,
                exceptionType,
                info);
        }
    }

    public sealed class AuthPerfTransactionInterceptor : DbTransactionInterceptor
    {
        public override ValueTask<DbTransaction> TransactionStartedAsync(
            DbConnection connection,
            TransactionEndEventData eventData,
            DbTransaction result,
            CancellationToken cancellationToken = default)
        {
            AuthPerf.RecordDetail("Db.TransactionBegin", eventData.Duration.TotalMilliseconds, true, null);
            return new ValueTask<DbTransaction>(result);
        }

        public override Task TransactionCommittedAsync(
            DbTransaction transaction,
            TransactionEndEventData eventData,
            CancellationToken cancellationToken = default)
        {
            AuthPerf.RecordDetail("Db.TransactionCommit", eventData.Duration.TotalMilliseconds, true, null);
            return Task.CompletedTask;
        }

        public override Task TransactionRolledBackAsync(
            DbTransaction transaction,
            TransactionEndEventData eventData,
            CancellationToken cancellationToken = default)
        {
            AuthPerf.RecordDetail("Db.TransactionRollback", eventData.Duration.TotalMilliseconds, true, null);
            return Task.CompletedTask;
        }

        public override Task TransactionFailedAsync(
            DbTransaction transaction,
            TransactionErrorEventData eventData,
            CancellationToken cancellationToken = default)
        {
            AuthPerf.RecordDetail(
                "Db." + eventData.Action, eventData.Duration.TotalMilliseconds, false, eventData.Exception.GetType().Name);
            return Task.CompletedTask;
        }
    }
}
