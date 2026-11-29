using Yakku.Application.Checks.DTOs;
using Yakku.Application.Checks.Services;
using Yakku.Application.Checks.Validators;
using Yakku.Domain.Entities;
using Yakku.Domain.Enums;
using Yakku.Infrastructure.Persistence;
using Yakku.Infrastructure.Persistence.Repositories;

namespace Yakku.Tests;

/// <summary>
/// The reason and custom-answer lists of a card put registered users first and guests after them, each group
/// newest first. The votes below arrive oldest to newest as: guest, user, guest, user.
/// </summary>
[Collection(PostgresCollection.Name)]
public sealed class ReasonOrderIntegrationTests
{
    private readonly PostgresFixture _fixture;

    public ReasonOrderIntegrationTests(PostgresFixture fixture)
    {
        _fixture = fixture;
    }

    [SkippableFact]
    public async Task PollOptionReasons_ListUsersFirst_ThenGuests_EachNewestFirst()
    {
        Skip.IfNot(_fixture.IsAvailable, _fixture.SkipReason);
        await using var context = _fixture.CreateContext();
        var owner = await AskBackIntegrationTests.AddUserAsync(context);
        await AskBackIntegrationTests.ActivatePlanAsync(context, owner.Id, Plan.YakkuLoveCode); // every text readable
        var poll = await AskBackIntegrationTests.AddPollAsync(context, owner.Id);
        var option = poll.Options.First().Id;

        foreach (var (role, text) in Arrivals)
        {
            var voterId = role == VoterRole.User ? (await AskBackIntegrationTests.AddUserAsync(context)).Id : Guid.NewGuid();
            context.PollVotes.Add(PollVote.ForOption(voterId, poll.Id, option, text, role));
            await context.SaveChangesAsync();
            await Task.Delay(10);
        }

        var list = await new ReasonRepository(context).GetPollOptionReasonsAsync(poll.Id, owner.Id, option);

        Assert.Equal(ExpectedOrder, list!.Items.Select(item => item.Text));
        Assert.Equal([true, true, false, false], list.Items.Select(item => item.CanAskBack));
    }

    [SkippableFact]
    public async Task PollCustomAnswers_ListUsersFirst_ThenGuests_EachNewestFirst()
    {
        Skip.IfNot(_fixture.IsAvailable, _fixture.SkipReason);
        await using var context = _fixture.CreateContext();
        var owner = await AskBackIntegrationTests.AddUserAsync(context);
        await AskBackIntegrationTests.ActivatePlanAsync(context, owner.Id, Plan.YakkuLoveCode);
        var poll = await AskBackIntegrationTests.AddPollAsync(context, owner.Id);

        foreach (var (role, text) in Arrivals)
        {
            var voterId = role == VoterRole.User ? (await AskBackIntegrationTests.AddUserAsync(context)).Id : Guid.NewGuid();
            context.PollVotes.Add(PollVote.ForCustomAnswer(voterId, poll.Id, "Answer " + text, reason: null, role));
            await context.SaveChangesAsync();
            await Task.Delay(10);
        }

        var list = await new ReasonRepository(context).GetPollCustomAnswersAsync(poll.Id, owner.Id);

        Assert.Equal(ExpectedOrder.Select(text => "Answer " + text), list!.Items.Select(item => item.Answer));
        Assert.Equal([true, true, false, false], list.Items.Select(item => item.CanAskBack));
    }

    [SkippableFact]
    public async Task CheckOptionReasons_AndCustomAnswers_ListUsersFirst_ThenGuests_EachNewestFirst()
    {
        Skip.IfNot(_fixture.IsAvailable, _fixture.SkipReason);
        await using var context = _fixture.CreateContext();
        var owner = await AskBackIntegrationTests.AddUserAsync(context);
        await AskBackIntegrationTests.ActivatePlanAsync(context, owner.Id, Plan.YakkuLoveCode);
        var checks = new CheckService(new CheckRepository(context), new CastCheckVoteValidator(), new NoOpStreakService());
        var live = (await checks.GetChecksAsync(owner.Id)).First();
        var made = await checks.MakeAsync(owner.Id, new MakeCheckRequest { CheckId = live.Id, CustomAnswer = "my answer" });
        var option = live.Options[0].Id;

        foreach (var (role, text) in Arrivals)
        {
            // A voter answers a card once, so the option vote and the custom answer come from two voters of the role.
            var optionVoter = role == VoterRole.User ? (await AskBackIntegrationTests.AddUserAsync(context)).Id : Guid.NewGuid();
            var answerVoter = role == VoterRole.User ? (await AskBackIntegrationTests.AddUserAsync(context)).Id : Guid.NewGuid();
            context.UserCheckVotes.Add(UserCheckVote.ForOption(made.Id, live.Id, option, optionVoter, text, role));
            context.UserCheckVotes.Add(UserCheckVote.ForCustomAnswer(made.Id, live.Id, "Answer " + text, answerVoter, reason: null, role));
            await context.SaveChangesAsync();
            await Task.Delay(10);
        }

        var repository = new ReasonRepository(context);
        var reasons = await repository.GetCheckOptionReasonsAsync(made.Id, owner.Id, option);
        var answers = await repository.GetCheckCustomAnswersAsync(made.Id, owner.Id);

        Assert.Equal(ExpectedOrder, reasons!.Items.Select(item => item.Text));
        Assert.Equal(ExpectedOrder.Select(text => "Answer " + text), answers!.Items.Select(item => item.Answer));
    }

    private static readonly (VoterRole Role, string Text)[] Arrivals =
    [
        (VoterRole.Guest, "guest-oldest"),
        (VoterRole.User, "user-older"),
        (VoterRole.Guest, "guest-newest"),
        (VoterRole.User, "user-newest")
    ];

    private static readonly string[] ExpectedOrder = ["user-newest", "user-older", "guest-newest", "guest-oldest"];
}
