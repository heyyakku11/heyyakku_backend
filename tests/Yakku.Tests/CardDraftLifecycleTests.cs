using Yakku.Domain.Entities;
using Yakku.Domain.Enums;

namespace Yakku.Tests;

/// <summary>A made check or fun card starts as a draft, is editable until the owner shares it, then is Active and locked.</summary>
public class CardDraftLifecycleTests
{
    private static readonly DateTime Now = new(2026, 12, 9, 10, 0, 0, DateTimeKind.Utc);

    [Theory]
    [InlineData(CardStatus.Draft, true)]
    [InlineData(CardStatus.Active, false)]
    [InlineData(CardStatus.Closed, false)]
    [InlineData(CardStatus.Expired, false)]
    public void OnlyDraftCreatedAndRegisteredAreEditable(CardStatus status, bool editable) =>
        Assert.Equal(editable, status.IsEditable());

    [Fact]
    public void ANewMadeCheck_IsADraftWithNoExpiry()
    {
        var card = UserCheck.Create(Guid.NewGuid(), Guid.NewGuid(), "code123");

        Assert.Equal(CardStatus.Draft, card.Status);
        Assert.True(card.IsEditable);
        Assert.Null(card.ExpiresAt);
    }

    [Fact]
    public void ANewFunCard_IsADraftWithNoExpiry()
    {
        var card = UserFunCard.Create(Guid.NewGuid(), Guid.NewGuid(), "code123");

        Assert.Equal(CardStatus.Draft, card.Status);
        Assert.True(card.IsEditable);
        Assert.Null(card.ExpiresAt);
    }

    [Fact]
    public void SharingActivatesTheCard_LocksIt_AndStartsThe24HourClock()
    {
        var card = UserFunCard.Create(Guid.NewGuid(), Guid.NewGuid(), "code123");

        Assert.True(card.TryActivate(Now));

        Assert.Equal(CardStatus.Active, card.Status);
        Assert.False(card.IsEditable);
        Assert.Equal(Now.AddHours(24), card.ExpiresAt);
    }

    [Fact]
    public void AnActiveCardCannotBeActivatedAgain_AndItsClockDoesNotRestart()
    {
        var card = UserCheck.Create(Guid.NewGuid(), Guid.NewGuid(), "code123");
        card.TryActivate(Now);

        Assert.False(card.TryActivate(Now.AddHours(5)));
        Assert.Equal(Now.AddHours(24), card.ExpiresAt);
    }

    [Fact]
    public void ClosingAndReopeningMovesTheStatus()
    {
        var card = UserCheck.Create(Guid.NewGuid(), Guid.NewGuid(), "code123");
        card.TryActivate(Now);

        Assert.True(card.TryClose());
        Assert.Equal(CardStatus.Closed, card.Status);

        Assert.True(card.TryReshare(Now.AddHours(1)));
        Assert.Equal(CardStatus.Active, card.Status);
        Assert.False(card.IsEditable);
    }

    [Fact]
    public void ReplacingTheAnswerChangesTheVoteInPlace()
    {
        var optionA = Guid.NewGuid();
        var vote = UserCheckVote.ForOption(Guid.NewGuid(), Guid.NewGuid(), optionA, Guid.NewGuid(), "because");

        vote.ReplaceAnswer(null, "my own", null);

        Assert.Null(vote.CheckOptionId);
        Assert.Equal("my own", vote.CustomAnswer);
        Assert.Null(vote.Reason);
    }
}
