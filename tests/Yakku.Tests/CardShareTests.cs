using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Yakku.Application.CardShares.DTOs;
using Yakku.Application.CardShares.Services;
using Yakku.Application.CardShares.Validators;
using Yakku.Application.Checks.DTOs;
using Yakku.Application.Checks.Services;
using Yakku.Application.Checks.Validators;
using Yakku.Application.Common.Exceptions;
using Yakku.Domain.Entities;
using Yakku.Domain.Enums;
using Yakku.Infrastructure.Persistence;
using Yakku.Infrastructure.Persistence.Repositories;

namespace Yakku.Tests;

/// <summary>Share tracking: the validator (no database), and the card_shares table on a real PostgreSQL.</summary>
[Collection(PostgresCollection.Name)]
public sealed class CardShareTests
{
    private static int _sequence;
    private readonly PostgresFixture _fixture;

    public CardShareTests(PostgresFixture fixture)
    {
        _fixture = fixture;
    }

    // ---- validator (runs without a database) ----

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void Validator_AcceptsEveryShareRoute(int route)
    {
        var result = new TrackCardShareRequestValidator().Validate(
            new TrackCardShareRequest { ShareCode = "abc123", ShareRoute = route });

        Assert.True(result.IsValid);
    }

    [Theory]
    [InlineData(null, 1)]
    [InlineData("", 1)]
    [InlineData("   ", 1)]
    [InlineData("abc123", null)]
    [InlineData("abc123", -1)]
    [InlineData("abc123", 4)]
    [InlineData("abc123", 99)]
    [InlineData("far-too-long-for-any-share-code", 1)]
    public void Validator_RejectsABlankCode_ALongCode_AndAnUnknownOrMissingRoute(string? code, int? route)
    {
        var result = new TrackCardShareRequestValidator().Validate(
            new TrackCardShareRequest { ShareCode = code, ShareRoute = route });

        Assert.False(result.IsValid);
    }

    [Fact]
    public void RouteNumbers_AreThePublishedOnes()
    {
        Assert.Equal(0, (int)CardShareRoute.Instagram);
        Assert.Equal(1, (int)CardShareRoute.Whatsapp);
        Assert.Equal(2, (int)CardShareRoute.Snapchat);
        Assert.Equal(3, (int)CardShareRoute.Facebook);
    }

    // ---- a row is created with every card ----

    [SkippableFact]
    public async Task APoll_GetsAZeroedRow_WithItsOwnerAndShareCode()
    {
        Skip.IfNot(_fixture.IsAvailable, _fixture.SkipReason);
        await using var context = _fixture.CreateContext();
        var owner = await AskBackIntegrationTests.AddUserAsync(context);

        var poll = await AskBackIntegrationTests.AddPollAsync(context, owner.Id);

        var row = await context.CardShares.AsNoTracking().SingleAsync(item => item.ShareCode == poll.ShareCode);
        Assert.Equal((owner.Id, poll.Id, ShareContentType.Poll), (row.UserId, row.CardId, row.CardType));
        AssertCounts(row, 0, 0, 0, 0);
    }

    [SkippableFact]
    public async Task AMadeCheck_GetsAZeroedRow()
    {
        Skip.IfNot(_fixture.IsAvailable, _fixture.SkipReason);
        await using var context = _fixture.CreateContext();
        var owner = await AskBackIntegrationTests.AddUserAsync(context);
        var checks = new CheckService(new CheckRepository(context), new CastCheckVoteValidator(), new NoOpStreakService());
        var live = (await checks.GetChecksAsync(owner.Id)).First();

        var made = await checks.MakeAsync(owner.Id, new MakeCheckRequest { CheckId = live.Id, CheckOptionId = live.Options[0].Id });

        var row = await context.CardShares.AsNoTracking().SingleAsync(item => item.ShareCode == made.ShareCode);
        Assert.Equal((owner.Id, made.Id, ShareContentType.Check), (row.UserId, row.CardId, row.CardType));
        AssertCounts(row, 0, 0, 0, 0);
    }

    [SkippableFact]
    public async Task ANewAccount_GetsARowForItsPersonalityCard()
    {
        Skip.IfNot(_fixture.IsAvailable, _fixture.SkipReason);
        await using var context = _fixture.CreateContext();
        var sequence = Interlocked.Increment(ref _sequence);
        var user = new User($"572{sequence:D10}", $"card-share-anon-{sequence}");

        var users = new UserRepository(context);
        await users.AddAsync(user);
        await users.SaveChangesAsync();

        var card = user.PersonalityCard;
        var row = await context.CardShares.AsNoTracking().SingleAsync(item => item.ShareCode == card.ShareCode);
        Assert.Equal((user.Id, card.Id, ShareContentType.Personality), (row.UserId, row.CardId, row.CardType));
        AssertCounts(row, 0, 0, 0, 0);
    }

    // ---- tracking a share ----

    [SkippableFact]
    public async Task EachRoute_RaisesOnlyItsOwnCounter()
    {
        Skip.IfNot(_fixture.IsAvailable, _fixture.SkipReason);
        await using var context = _fixture.CreateContext();
        var owner = await AskBackIntegrationTests.AddUserAsync(context);
        var poll = await AskBackIntegrationTests.AddPollAsync(context, owner.Id);
        var service = ServiceFor(context);

        var first = await service.TrackAsync(owner.Id, Request(poll.ShareCode, CardShareRoute.Whatsapp));
        Assert.Equal("poll", first.CardType);
        AssertCounts(first, instagram: 0, whatsapp: 1, snapchat: 0, facebook: 0);

        await service.TrackAsync(owner.Id, Request(poll.ShareCode, CardShareRoute.Whatsapp));
        await service.TrackAsync(owner.Id, Request(poll.ShareCode, CardShareRoute.Instagram));
        await service.TrackAsync(owner.Id, Request(poll.ShareCode, CardShareRoute.Snapchat));
        var last = await service.TrackAsync(owner.Id, Request(poll.ShareCode, CardShareRoute.Facebook));

        AssertCounts(last, instagram: 1, whatsapp: 2, snapchat: 1, facebook: 1);
        var stored = await context.CardShares.AsNoTracking().SingleAsync(item => item.ShareCode == poll.ShareCode);
        AssertCounts(stored, 1, 2, 1, 1);
        Assert.True(stored.UpdatedAt >= first.UpdatedAt);
    }

    [SkippableFact]
    public async Task ACodeWithSurroundingSpaces_IsTrimmed()
    {
        Skip.IfNot(_fixture.IsAvailable, _fixture.SkipReason);
        await using var context = _fixture.CreateContext();
        var owner = await AskBackIntegrationTests.AddUserAsync(context);
        var poll = await AskBackIntegrationTests.AddPollAsync(context, owner.Id);

        var result = await ServiceFor(context).TrackAsync(
            owner.Id, new TrackCardShareRequest { ShareCode = $"  {poll.ShareCode} ", ShareRoute = (int)CardShareRoute.Instagram });

        Assert.Equal(1, result.Instagram);
    }

    [SkippableFact]
    public async Task SomeoneElsesCard_AndAnUnknownCode_AreTheSame404_AndCountNothing()
    {
        Skip.IfNot(_fixture.IsAvailable, _fixture.SkipReason);
        await using var context = _fixture.CreateContext();
        var owner = await AskBackIntegrationTests.AddUserAsync(context);
        var stranger = await AskBackIntegrationTests.AddUserAsync(context);
        var poll = await AskBackIntegrationTests.AddPollAsync(context, owner.Id);
        var service = ServiceFor(context);

        var foreign = await Assert.ThrowsAsync<AppException>(
            () => service.TrackAsync(stranger.Id, Request(poll.ShareCode, CardShareRoute.Whatsapp)));
        var unknown = await Assert.ThrowsAsync<AppException>(
            () => service.TrackAsync(owner.Id, Request("nocode", CardShareRoute.Whatsapp)));

        Assert.Equal(404, foreign.StatusCode);
        Assert.Equal(404, unknown.StatusCode);
        var stored = await context.CardShares.AsNoTracking().SingleAsync(item => item.ShareCode == poll.ShareCode);
        AssertCounts(stored, 0, 0, 0, 0);
    }

    [SkippableFact]
    public async Task AnInvalidRoute_IsRejected_AndCountsNothing()
    {
        Skip.IfNot(_fixture.IsAvailable, _fixture.SkipReason);
        await using var context = _fixture.CreateContext();
        var owner = await AskBackIntegrationTests.AddUserAsync(context);
        var poll = await AskBackIntegrationTests.AddPollAsync(context, owner.Id);
        var service = ServiceFor(context);

        await Assert.ThrowsAsync<ValidationException>(() => service.TrackAsync(
            owner.Id, new TrackCardShareRequest { ShareCode = poll.ShareCode, ShareRoute = 4 }));
        await Assert.ThrowsAsync<ValidationException>(() => service.TrackAsync(
            owner.Id, new TrackCardShareRequest { ShareCode = poll.ShareCode, ShareRoute = null }));

        var stored = await context.CardShares.AsNoTracking().SingleAsync(item => item.ShareCode == poll.ShareCode);
        AssertCounts(stored, 0, 0, 0, 0);
    }

    [SkippableFact]
    public async Task ParallelShares_AreAllCounted()
    {
        Skip.IfNot(_fixture.IsAvailable, _fixture.SkipReason);
        await using var setup = _fixture.CreateContext();
        var owner = await AskBackIntegrationTests.AddUserAsync(setup);
        var poll = await AskBackIntegrationTests.AddPollAsync(setup, owner.Id);

        await Task.WhenAll(Enumerable.Range(0, 20).Select(async _ =>
        {
            await using var context = _fixture.CreateContext();
            await ServiceFor(context).TrackAsync(owner.Id, Request(poll.ShareCode, CardShareRoute.Whatsapp));
        }));

        var stored = await setup.CardShares.AsNoTracking().SingleAsync(item => item.ShareCode == poll.ShareCode);
        AssertCounts(stored, 0, 20, 0, 0);
    }

    [SkippableFact]
    public async Task DeletingThePoll_RemovesItsRow()
    {
        Skip.IfNot(_fixture.IsAvailable, _fixture.SkipReason);
        await using var context = _fixture.CreateContext();
        var owner = await AskBackIntegrationTests.AddUserAsync(context);
        var poll = await AskBackIntegrationTests.AddPollAsync(context, owner.Id);
        var code = poll.ShareCode;
        await ServiceFor(context).TrackAsync(owner.Id, Request(code, CardShareRoute.Instagram));

        var polls = new PollRepository(context);
        polls.Delete(poll);
        await context.SaveChangesAsync();

        Assert.False(await context.CardShares.AnyAsync(item => item.ShareCode == code));
        var gone = await Assert.ThrowsAsync<AppException>(
            () => ServiceFor(context).TrackAsync(owner.Id, Request(code, CardShareRoute.Instagram)));
        Assert.Equal(404, gone.StatusCode);
    }

    // ---- helpers ----

    private static CardShareService ServiceFor(YakkuDbContext context)
    {
        return new CardShareService(new CardShareRepository(context), new TrackCardShareRequestValidator());
    }

    private static TrackCardShareRequest Request(string shareCode, CardShareRoute route)
    {
        return new TrackCardShareRequest { ShareCode = shareCode, ShareRoute = (int)route };
    }

    private static void AssertCounts(CardShare row, int instagram, int whatsapp, int snapchat, int facebook)
    {
        Assert.Equal((instagram, whatsapp, snapchat, facebook), (row.Instagram, row.Whatsapp, row.Snapchat, row.Facebook));
    }

    private static void AssertCounts(CardShareResponse row, int instagram, int whatsapp, int snapchat, int facebook)
    {
        Assert.Equal((instagram, whatsapp, snapchat, facebook), (row.Instagram, row.Whatsapp, row.Snapchat, row.Facebook));
    }
}
