using Yakku.Domain.Entities;
using Yakku.Infrastructure.Persistence.Repositories;

namespace Yakku.Tests;

[Collection(PostgresCollection.Name)]
public sealed class CommunityWaitlistExistsTests
{
    private static int _sequence = 8000;
    private readonly PostgresFixture _fixture;

    public CommunityWaitlistExistsTests(PostgresFixture fixture)
    {
        _fixture = fixture;
    }

    [SkippableFact]
    public async Task Exists_IsTrueOnlyForAUserWhoJoinedTheWaitlist()
    {
        Skip.IfNot(_fixture.IsAvailable, _fixture.SkipReason);
        await using var context = _fixture.CreateContext();
        var sequence = Interlocked.Increment(ref _sequence);
        var joined = new User($"558{sequence:D10}", $"waitlist-anon-{sequence}");
        var other = new User($"559{sequence:D10}", $"waitlist-other-{sequence}");
        context.Users.AddRange(joined, other);
        await context.SaveChangesAsync();
        var repository = new CommunityWaitlistRepository(context);

        Assert.False(await repository.ExistsAsync(joined.Id));

        await repository.AddIfMissingAsync(joined.Id);

        Assert.True(await repository.ExistsAsync(joined.Id));
        Assert.False(await repository.ExistsAsync(other.Id));
    }
}
