using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using Yakku.Domain.Entities;
using Yakku.Infrastructure.Persistence;

namespace Yakku.Tests;

/// <summary>
/// The 24 hour window for made weekly checks: the migration gives open cards that had no expiry a fresh one,
/// leaves closed cards and cards that already had an expiry alone, and reverses cleanly.
/// </summary>
[Collection(PostgresCollection.Name)]
public sealed class MadeChecksExpiryMigrationTests
{
    private const string Before = "20261128085309_AddUserPlansTable";
    private const string After = "20261129114759_MadeChecksExpireAfter24Hours";

    private readonly PostgresFixture _fixture;

    public MadeChecksExpiryMigrationTests(PostgresFixture fixture)
    {
        _fixture = fixture;
    }

    [SkippableFact]
    public async Task TheMigration_GivesOpenCardsWithoutAnExpiryA24HourWindow_ThenReverses()
    {
        Skip.IfNot(_fixture.IsAvailable, _fixture.SkipReason);
        var scratch = "migration_check_" + Guid.NewGuid().ToString("N");
        var builder = new NpgsqlConnectionStringBuilder(_fixture.ConnectionString);
        await using (var admin = new NpgsqlConnection(_fixture.ConnectionString))
        {
            await admin.OpenAsync();
            await using var create = new NpgsqlCommand($"CREATE DATABASE \"{scratch}\"", admin);
            await create.ExecuteNonQueryAsync();
        }

        builder.Database = scratch;
        try
        {
            var options = new DbContextOptionsBuilder<YakkuDbContext>().UseNpgsql(builder.ConnectionString).Options;
            await using var context = new YakkuDbContext(options);
            var migrator = context.GetService<IMigrator>();
            await migrator.MigrateAsync(Before);

            // Same schema before and after (data-only migration), so the current model can write the old rows.
            var weeklyMonday = new DateOnly(2026, 11, 23);
            var openWeekly = Guid.NewGuid();
            var closedWeekly = Guid.NewGuid();
            var weeklyWithExpiry = Guid.NewGuid();
            var funCard = Guid.NewGuid();
            await InsertCheckAsync(context, openWeekly, weeklyMonday);
            await InsertCheckAsync(context, closedWeekly, weeklyMonday);
            await InsertCheckAsync(context, weeklyWithExpiry, weeklyMonday);
            await InsertCheckAsync(context, funCard, null);

            // The row is written with SQL, not the current model: later migrations add columns to users, and this
            // database is only migrated as far as Before.
            var user = new User("+15559" + Random.Shared.Next(100000, 999999), "migration-owner");
            await context.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO users ("Id", "PhoneNumber", "Status", "CreatedAt", "UpdatedAt", "AnonymousName")
                VALUES ({user.Id}, {user.PhoneNumber}, {"Active"}, {DateTime.UtcNow}, {DateTime.UtcNow}, {user.AnonymousName})
                """);

            var keepExpiry = DateTime.UtcNow.AddHours(2);
            var funExpiry = DateTime.UtcNow.AddHours(5);
            var openCard = UserCheck.Create(user.Id, openWeekly, "open" + Guid.NewGuid().ToString("N")[..6]);
            var closedCard = UserCheck.Create(user.Id, closedWeekly, "clsd" + Guid.NewGuid().ToString("N")[..6]);
            Assert.True(closedCard.TryClose());
            var expiringCard = UserCheck.Create(user.Id, weeklyWithExpiry, "exp_" + Guid.NewGuid().ToString("N")[..6], keepExpiry);
            var funUserCard = UserCheck.Create(user.Id, funCard, "fun_" + Guid.NewGuid().ToString("N")[..6], funExpiry);
            context.UserChecks.AddRange(openCard, closedCard, expiringCard, funUserCard);
            await context.SaveChangesAsync();

            var beforeMigration = DateTime.UtcNow;
            await migrator.MigrateAsync(After);
            var afterMigration = DateTime.UtcNow;

            // The open weekly card now has a 24 hour window from the migration (the database clock is used).
            var backfilled = await ExpiresAtAsync(context, openCard.Id);
            Assert.NotNull(backfilled);
            Assert.InRange(
                backfilled!.Value,
                beforeMigration.AddHours(24).AddMinutes(-5),
                afterMigration.AddHours(24).AddMinutes(5));

            // A closed card stays closed with no expiry; cards that already had one keep it.
            Assert.Null(await ExpiresAtAsync(context, closedCard.Id));
            Assert.Equal(keepExpiry, (await ExpiresAtAsync(context, expiringCard.Id))!.Value, TimeSpan.FromSeconds(1));
            Assert.Equal(funExpiry, (await ExpiresAtAsync(context, funUserCard.Id))!.Value, TimeSpan.FromSeconds(1));

            // Going back returns weekly-check cards to "no expiry" (the old behaviour) and keeps fun-card expiries.
            await migrator.MigrateAsync(Before);

            Assert.Null(await ExpiresAtAsync(context, openCard.Id));
            Assert.Null(await ExpiresAtAsync(context, closedCard.Id));
            Assert.Null(await ExpiresAtAsync(context, expiringCard.Id));
            Assert.Equal(funExpiry, (await ExpiresAtAsync(context, funUserCard.Id))!.Value, TimeSpan.FromSeconds(1));
        }
        finally
        {
            NpgsqlConnection.ClearAllPools();
            await using var admin = new NpgsqlConnection(_fixture.ConnectionString);
            await admin.OpenAsync();
            await using var drop = new NpgsqlCommand($"DROP DATABASE IF EXISTS \"{scratch}\" WITH (FORCE)", admin);
            await drop.ExecuteNonQueryAsync();
        }
    }

    private static Task InsertCheckAsync(YakkuDbContext context, Guid id, DateOnly? liveWeekStart)
        => context.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO checks (id, live_week_start, title, question)
            VALUES ({id}, {liveWeekStart}, {"Migration check"}, {"Is this a migration test?"})
            """);

    private static Task<DateTime?> ExpiresAtAsync(YakkuDbContext context, Guid userCheckId)
        => context.Database
            .SqlQuery<DateTime?>($"""SELECT expires_at AS "Value" FROM user_checks WHERE id = {userCheckId}""")
            .SingleAsync();
}
