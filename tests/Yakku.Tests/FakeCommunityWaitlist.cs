using Yakku.Application.Community.Interfaces;
using Yakku.Domain.Entities;

namespace Yakku.Tests;

/// <summary>In-memory community waitlist for tests that build the auth service without a database.</summary>
internal sealed class FakeCommunityWaitlist : ICommunityWaitlistRepository
{
    public HashSet<Guid> Members { get; } = [];

    public Task<bool> ExistsAsync(Guid userId, CancellationToken cancellationToken = default)
        => Task.FromResult(Members.Contains(userId));

    public Task<(CommunityWaitlistEntry Entry, bool Added)> AddIfMissingAsync(
        Guid userId,
        CancellationToken cancellationToken = default)
    {
        var added = Members.Add(userId);
        return Task.FromResult((CommunityWaitlistEntry.Create(userId), added));
    }
}
