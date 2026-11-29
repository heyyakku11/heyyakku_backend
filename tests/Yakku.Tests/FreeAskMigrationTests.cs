using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using Yakku.Domain.Entities;
using Yakku.Domain.Enums;
using Yakku.Infrastructure.Persistence;

namespace Yakku.Tests;

/// <summary>
/// The per-user free ask migration: everyone starts with the free ask, except accounts that already bought a plan or a
/// card unlock or started an ask back, which are marked consumed. It also reverses cleanly.
/// </summary>
[Collection(PostgresCollection.Name)]
public sealed class FreeAskMigrationTests
{
    private const string Before = "20261129114759_MadeChecksExpireAfter24Hours";
    private const string After = "20261129135201_AddUserFreeAskConsumedAt";

    private readonly PostgresFixture _fixture;

    public FreeAskMigrationTests(PostgresFixture fixture)
    {
        _fixture = fixture;
    }

    [SkippableFact]
    public async Task TheMigration_MarksTheFreeAskConsumed_OnlyForAccountsThatAlreadyBoughtOrAsked_ThenReverses()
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

            // Write the rows with the new columns in place, then go back and forward again so the migration's
            // backfill runs over existing data. The history tables are unchanged between the two schemas.
            await migrator.MigrateAsync(After);
            var now = DateTime.UtcNow;

            var fresh = NewUser("fresh");
            var withEntitlement = NewUser("entitled");
            var withLegacyPlan = NewUser("legacy");
            var withUnlock = NewUser("unlock");
            var asker = NewUser("asker");
            var voter = NewUser("voter");
            context.Users.AddRange(fresh, withEntitlement, withLegacyPlan, withUnlock, asker, voter);
            await context.SaveChangesAsync();

            context.UserPlanEntitlements.Add(UserPlanEntitlement.Activate(
                withEntitlement.Id, Plan.YakkuLiteId, now, now.AddDays(7), paymentOrderId: null));
            var lite = await context.Plans.SingleAsync(plan => plan.Id == Plan.YakkuLiteId);
            // A paid plan on the user's plan row with no entitlement history (set before entitlements existed).
            withLegacyPlan.ActivatePlan(lite, now);
            context.CardUnlocks.Add(CardUnlock.Create(
                withUnlock.Id, ShareContentType.Poll, Guid.NewGuid(), CardUnlockSource.Purchase, now));
            context.AskBackConversations.Add(AskBackConversation.Create(
                ShareContentType.Poll, Guid.NewGuid(), Guid.NewGuid(), asker.Id, voter.Id, now));
            await context.SaveChangesAsync();

            await migrator.MigrateAsync(Before);
            await migrator.MigrateAsync(After);

            Assert.False(await ConsumedAsync(context, fresh.Id));
            Assert.False(await ConsumedAsync(context, voter.Id)); // being asked about does not use anyone's free ask
            Assert.True(await ConsumedAsync(context, withEntitlement.Id));
            Assert.True(await ConsumedAsync(context, withLegacyPlan.Id));
            Assert.True(await ConsumedAsync(context, withUnlock.Id));
            Assert.True(await ConsumedAsync(context, asker.Id));

            // Going back removes the columns.
            await migrator.MigrateAsync(Before);
            var columns = await context.Database
                .SqlQuery<string>($"""
                    SELECT column_name AS "Value" FROM information_schema.columns
                    WHERE table_name = 'users' AND column_name = 'free_ask_consumed_at'
                    """)
                .ToListAsync();
            Assert.Empty(columns);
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

    private static User NewUser(string name)
    {
        var suffix = Guid.NewGuid().ToString("N");
        return new User("+15558" + Random.Shared.Next(1000000, 9999999), $"{name}-{suffix}"[..24]);
    }

    private static Task<bool> ConsumedAsync(YakkuDbContext context, Guid userId)
        => context.Database
            .SqlQuery<bool>($"""SELECT (free_ask_consumed_at IS NOT NULL) AS "Value" FROM users WHERE "Id" = {userId}""")
            .SingleAsync();
}
