using Yakku.Application.AskBack;
using Yakku.Application.Common.Exceptions;
using Yakku.Domain.Entities;
using Yakku.Domain.Enums;

namespace Yakku.Tests;

public class AskBackDomainTests
{
    private static readonly DateTime Now = new(2026, 10, 30, 12, 0, 0, DateTimeKind.Utc);

    private static AskBackConversation NewConversation(Guid? asker = null, Guid? voter = null)
    {
        return AskBackConversation.Create(
            ShareContentType.Poll, Guid.NewGuid(), Guid.NewGuid(), asker ?? Guid.NewGuid(), voter ?? Guid.NewGuid(), Now);
    }

    [Fact]
    public void Create_MakesAnActiveConversationWithExactlyTwoParticipants()
    {
        var asker = Guid.NewGuid();
        var voter = Guid.NewGuid();

        var conversation = NewConversation(asker, voter);

        Assert.Equal(AskBackStatus.Active, conversation.Status);
        Assert.Equal(2, conversation.Participants.Count);
        Assert.Contains(conversation.Participants, p => p.UserId == asker);
        Assert.Contains(conversation.Participants, p => p.UserId == voter);
        Assert.True(conversation.CanSend);
        Assert.Equal(Now, conversation.LastActivityAt);
        Assert.Null(conversation.LastMessageAt);
    }

    [Fact]
    public void Create_RefusesAConversationWithOneself()
    {
        var user = Guid.NewGuid();

        Assert.Throws<ArgumentException>(() => NewConversation(user, user));
    }

    [Fact]
    public void IsParticipant_IsTrueOnlyForTheTwoUsers()
    {
        var asker = Guid.NewGuid();
        var voter = Guid.NewGuid();
        var conversation = NewConversation(asker, voter);

        Assert.True(conversation.IsParticipant(asker));
        Assert.True(conversation.IsParticipant(voter));
        Assert.False(conversation.IsParticipant(Guid.NewGuid()));
        Assert.False(conversation.IsParticipant(Guid.Empty));
        Assert.Equal(voter, conversation.OtherParticipant(asker));
        Assert.Equal(asker, conversation.OtherParticipant(voter));
    }

    [Fact]
    public void Close_ByEitherParticipant_MakesItReadOnly_AndOnlyTheAskerCanReopen()
    {
        var asker = Guid.NewGuid();
        var voter = Guid.NewGuid();
        var conversation = NewConversation(asker, voter);

        Assert.True(conversation.TryClose(Now));
        Assert.Equal(AskBackStatus.Closed, conversation.Status);
        Assert.False(conversation.CanSend);
        Assert.False(conversation.TryClose(Now));

        Assert.False(conversation.TryReopen(voter));
        Assert.True(conversation.TryReopen(asker));
        Assert.Equal(AskBackStatus.Active, conversation.Status);
        Assert.Null(conversation.ClosedAt);
        Assert.True(conversation.CanSend);
    }

    [Fact]
    public void Block_IsSeparateFromClose_AndOnlyTheBlockerCanLiftIt()
    {
        var asker = Guid.NewGuid();
        var voter = Guid.NewGuid();
        var conversation = NewConversation(asker, voter);

        Assert.True(conversation.TryBlock(voter, Now));
        Assert.Equal(AskBackStatus.Blocked, conversation.Status);
        Assert.Equal(voter, conversation.BlockedByUserId);
        Assert.False(conversation.CanSend);

        // The asker cannot reopen a block, close it, or lift it.
        Assert.False(conversation.TryReopen(asker));
        Assert.False(conversation.TryClose(Now));
        Assert.False(conversation.TryUnblock(asker));
        Assert.False(conversation.TryBlock(asker, Now));

        Assert.True(conversation.TryUnblock(voter));
        Assert.Equal(AskBackStatus.Active, conversation.Status);
        Assert.Null(conversation.BlockedByUserId);
    }

    [Fact]
    public void Block_ByAStranger_IsRefused()
    {
        var conversation = NewConversation();

        Assert.False(conversation.TryBlock(Guid.NewGuid(), Now));
        Assert.Equal(AskBackStatus.Active, conversation.Status);
    }

    [Fact]
    public void Block_OfAClosedConversation_WinsOverClosing()
    {
        var asker = Guid.NewGuid();
        var conversation = NewConversation(asker);
        conversation.TryClose(Now);

        Assert.True(conversation.TryBlock(asker, Now.AddMinutes(1)));

        Assert.Equal(AskBackStatus.Blocked, conversation.Status);
        Assert.True(conversation.TryUnblock(asker));
        Assert.Equal(AskBackStatus.Active, conversation.Status);
    }

    [Fact]
    public void RecordMessage_MovesTheListSortKey()
    {
        var conversation = NewConversation();
        var later = Now.AddMinutes(5);

        conversation.RecordMessage(later);

        Assert.Equal(later, conversation.LastMessageAt);
        Assert.Equal(later, conversation.LastActivityAt);
    }

    [Fact]
    public void Turns_AskerFirst_ThenVoterReplies_ThenTheAskerAgain()
    {
        var asker = Guid.NewGuid();
        var voter = Guid.NewGuid();
        var conversation = NewConversation(asker, voter);

        Assert.Equal(AskBackTurn.Me, conversation.TurnFor(asker, 3));
        Assert.Equal(AskBackTurn.Them, conversation.TurnFor(voter, 3));
        Assert.Equal(AskBackSendResult.NotYourTurn, conversation.TryRecordMessage(voter, 3, Now));

        Assert.Equal(AskBackSendResult.Ok, conversation.TryRecordMessage(asker, 3, Now));
        Assert.Equal(AskBackTurn.Them, conversation.TurnFor(asker, 3));
        Assert.Equal(AskBackTurn.Me, conversation.TurnFor(voter, 3));
        Assert.Equal(AskBackSendResult.NotYourTurn, conversation.TryRecordMessage(asker, 3, Now));

        Assert.Equal(AskBackSendResult.Ok, conversation.TryRecordMessage(voter, 3, Now));
        Assert.Equal(AskBackTurn.Me, conversation.TurnFor(asker, 3));
        Assert.Equal(AskBackTurn.Them, conversation.TurnFor(voter, 3));
    }

    [Fact]
    public void Limit_EndsTheChat_AfterTheLastReply_AndCountsWhatIsLeft()
    {
        var asker = Guid.NewGuid();
        var voter = Guid.NewGuid();
        var conversation = NewConversation(asker, voter);

        Assert.Equal(1, conversation.MessagesLeft(asker, 1));
        Assert.Equal(AskBackSendResult.Ok, conversation.TryRecordMessage(asker, 1, Now));
        Assert.Equal(0, conversation.MessagesLeft(asker, 1));

        // The voter may still answer the last question; only then is the chat done.
        Assert.Equal(AskBackTurn.Me, conversation.TurnFor(voter, 1));
        Assert.Equal(AskBackSendResult.Ok, conversation.TryRecordMessage(voter, 1, Now));

        Assert.Equal(AskBackTurn.Done, conversation.TurnFor(asker, 1));
        Assert.Equal(AskBackTurn.Done, conversation.TurnFor(voter, 1));
        Assert.Equal(AskBackSendResult.LimitReached, conversation.TryRecordMessage(asker, 1, Now));
        Assert.Equal(AskBackSendResult.LimitReached, conversation.TryRecordMessage(voter, 1, Now));
        // Voters have no personal ask-back budget.
        Assert.Null(conversation.MessagesLeft(voter, 1));
    }

    [Fact]
    public void NoLimit_NeverEndsTheChat_AndHasNoMessagesLeftCount()
    {
        var asker = Guid.NewGuid();
        var voter = Guid.NewGuid();
        var conversation = NewConversation(asker, voter);

        for (var round = 0; round < 20; round++)
        {
            Assert.Equal(AskBackSendResult.Ok, conversation.TryRecordMessage(asker, null, Now));
            Assert.Equal(AskBackSendResult.Ok, conversation.TryRecordMessage(voter, null, Now));
        }

        Assert.Equal(AskBackTurn.Me, conversation.TurnFor(asker, null));
        Assert.Null(conversation.MessagesLeft(asker, null));
    }

    [Fact]
    public void WithoutTurns_EitherPersonSendsInARow_ButTheAskerWritesFirst()
    {
        var asker = Guid.NewGuid();
        var voter = Guid.NewGuid();
        var conversation = NewConversation(asker, voter);

        // The voter still waits for the asker's first message.
        Assert.Equal(AskBackTurn.Me, conversation.TurnFor(asker, null, enforceTurns: false));
        Assert.Equal(AskBackTurn.Them, conversation.TurnFor(voter, null, enforceTurns: false));
        Assert.Equal(AskBackSendResult.NotYourTurn, conversation.TryRecordMessage(voter, null, Now, enforceTurns: false));
        Assert.Equal(0, conversation.VoterMessageCount);

        // After that nobody has to wait: three in a row each, in any order.
        for (var i = 0; i < 3; i++)
        {
            Assert.Equal(AskBackSendResult.Ok, conversation.TryRecordMessage(asker, null, Now, enforceTurns: false));
        }

        Assert.Equal(AskBackTurn.Me, conversation.TurnFor(asker, null, enforceTurns: false));
        Assert.Equal(AskBackTurn.Me, conversation.TurnFor(voter, null, enforceTurns: false));
        for (var i = 0; i < 3; i++)
        {
            Assert.Equal(AskBackSendResult.Ok, conversation.TryRecordMessage(voter, null, Now, enforceTurns: false));
        }

        Assert.Equal(AskBackSendResult.Ok, conversation.TryRecordMessage(asker, null, Now, enforceTurns: false));
        Assert.Equal(4, conversation.AskerMessageCount);
        Assert.Equal(3, conversation.VoterMessageCount);
    }

    [Fact]
    public void WithTurns_TheSameSequenceIsStillRefused()
    {
        var asker = Guid.NewGuid();
        var voter = Guid.NewGuid();
        var conversation = NewConversation(asker, voter);

        Assert.Equal(AskBackSendResult.Ok, conversation.TryRecordMessage(asker, 3, Now));
        Assert.Equal(AskBackSendResult.NotYourTurn, conversation.TryRecordMessage(asker, 3, Now));
        Assert.Equal(AskBackSendResult.Ok, conversation.TryRecordMessage(voter, 3, Now));
        Assert.Equal(AskBackSendResult.NotYourTurn, conversation.TryRecordMessage(voter, 3, Now));
    }

    [Fact]
    public void TurnsReturn_WhenTheChatStopsBeingWithoutTurns()
    {
        var asker = Guid.NewGuid();
        var voter = Guid.NewGuid();
        var conversation = NewConversation(asker, voter);

        // Sent while the asker was on Love: asker 2, voter 0.
        conversation.TryRecordMessage(asker, null, Now, enforceTurns: false);
        conversation.TryRecordMessage(asker, null, Now, enforceTurns: false);

        // Love ended: the one-by-one rule applies again, to the counts as they are.
        Assert.Equal(AskBackTurn.Them, conversation.TurnFor(asker, 3));
        Assert.Equal(AskBackTurn.Me, conversation.TurnFor(voter, 3));
        Assert.Equal(AskBackSendResult.NotYourTurn, conversation.TryRecordMessage(asker, 3, Now));
        Assert.Equal(AskBackSendResult.Ok, conversation.TryRecordMessage(voter, 3, Now));
    }

    [Fact]
    public void PlanPurchase_ResetsTheBudget_WithAFullNewBudget()
    {
        var asker = Guid.NewGuid();
        var voter = Guid.NewGuid();
        var conversation = NewConversation(asker, voter);
        conversation.TryRecordMessage(asker, 1, Now);
        conversation.TryRecordMessage(voter, 1, Now);
        Assert.Equal(AskBackTurn.Done, conversation.TurnFor(asker, 1));

        // Buying a plan grandfathers every send made so far: the asker gets the full new limit.
        conversation.ResetAskerBudget(3);
        Assert.Equal(AskBackTurn.Me, conversation.TurnFor(asker, 3));
        Assert.Equal(3, conversation.MessagesLeft(asker, 3));
        Assert.Null(conversation.MessagesLeft(voter, 3));
    }

    [Fact]
    public void LosingThePlan_DoesNotHandOutQuestionsBack()
    {
        var asker = Guid.NewGuid();
        var voter = Guid.NewGuid();
        var conversation = NewConversation(asker, voter);
        for (var round = 0; round < 3; round++)
        {
            Assert.Equal(AskBackSendResult.Ok, conversation.TryRecordMessage(asker, 3, Now));
            Assert.Equal(AskBackSendResult.Ok, conversation.TryRecordMessage(voter, 3, Now));
        }

        // A lower limit (plan expired or downgraded) does not reopen the chat or refill the budget.
        Assert.Equal(AskBackTurn.Done, conversation.TurnFor(asker, 1));
        Assert.Equal(0, conversation.MessagesLeft(asker, 1));
    }

    [Fact]
    public void TopUpCredits_LetTheAskerSendPastTheLimit_AndSpendOneEach()
    {
        var asker = Guid.NewGuid();
        var voter = Guid.NewGuid();
        var conversation = NewConversation(asker, voter);
        Assert.Equal(AskBackSendResult.Ok, conversation.TryRecordMessage(asker, 1, Now));
        Assert.Equal(AskBackSendResult.Ok, conversation.TryRecordMessage(voter, 1, Now));
        Assert.Equal(AskBackTurn.Done, conversation.TurnFor(asker, 1));

        conversation.AddTopUpCredits(2);

        Assert.Equal(AskBackTurn.Me, conversation.TurnFor(asker, 1));
        Assert.Equal(2, conversation.MessagesLeft(asker, 1));
        Assert.Equal(AskBackSendResult.Ok, conversation.TryRecordMessage(asker, 1, Now));
        Assert.Equal(1, conversation.TopUpCreditsLeft);
        Assert.Equal(1, conversation.MessagesLeft(asker, 1));
        Assert.Equal(AskBackSendResult.Ok, conversation.TryRecordMessage(voter, 1, Now));
        Assert.Equal(AskBackSendResult.Ok, conversation.TryRecordMessage(asker, 1, Now));
        Assert.Equal(0, conversation.MessagesLeft(asker, 1));
        Assert.Equal(AskBackSendResult.Ok, conversation.TryRecordMessage(voter, 1, Now));
        Assert.Equal(AskBackTurn.Done, conversation.TurnFor(asker, 1));
        Assert.Equal(AskBackSendResult.LimitReached, conversation.TryRecordMessage(asker, 1, Now));
    }

    [Fact]
    public void TopUpCredits_SurviveAPlanBudgetReset()
    {
        var asker = Guid.NewGuid();
        var voter = Guid.NewGuid();
        var conversation = NewConversation(asker, voter);
        conversation.TryRecordMessage(asker, 1, Now);
        conversation.TryRecordMessage(voter, 1, Now);
        conversation.AddTopUpCredits(2);

        conversation.ResetAskerBudget(3);

        Assert.Equal(2, conversation.TopUpCreditsLeft);
        Assert.Equal(5, conversation.MessagesLeft(asker, 3));
    }

    [Fact]
    public void TopUpBlockReason_AllowsOnlyTheAskerOnceTheBudgetIsUsedUp()
    {
        var asker = Guid.NewGuid();
        var voter = Guid.NewGuid();
        var conversation = NewConversation(asker, voter);
        Assert.NotNull(conversation.TopUpBlockReason(asker, 1, true, false));

        // The last question still waiting for a reply already counts as used.
        conversation.TryRecordMessage(asker, 1, Now);
        Assert.Null(conversation.TopUpBlockReason(asker, 1, true, false));

        Assert.NotNull(conversation.TopUpBlockReason(voter, 1, true, false));
        Assert.NotNull(conversation.TopUpBlockReason(asker, 1, false, false));
        Assert.NotNull(conversation.TopUpBlockReason(asker, 1, true, true));
        Assert.NotNull(conversation.TopUpBlockReason(asker, null, true, false));
    }

    [Fact]
    public void TopUpBlockReason_RefusesBlockedAndClosedChats_UntilReopened()
    {
        var asker = Guid.NewGuid();
        var voter = Guid.NewGuid();
        var conversation = NewConversation(asker, voter);
        conversation.TryRecordMessage(asker, 1, Now);

        Assert.True(conversation.TryBlock(voter, Now));
        Assert.NotNull(conversation.TopUpBlockReason(asker, 1, true, false));
        Assert.True(conversation.TryUnblock(voter));

        Assert.True(conversation.TryClose(Now));
        Assert.NotNull(conversation.TopUpBlockReason(asker, 1, true, false));
        Assert.True(conversation.TryReopen(asker));
        Assert.Null(conversation.TopUpBlockReason(asker, 1, true, false));
    }

    [Fact]
    public void ActivatePlan_SetsAnExpiry_ForAPlanWithADuration_AndClearsItForFree()
    {
        var user = new User("5710000000001", "plan-anon-1");
        var lite = Plan.Create(Plan.YakkuLiteId, Plan.YakkuLiteCode, "Yakku Lite", durationDays: 7, unlockTickets: 3, askBackMessageLimit: 3);
        var free = Plan.Create(Plan.FreeId, Plan.FreeCode, "Free", durationDays: null, unlockTickets: 0, askBackMessageLimit: 1);

        user.ActivatePlan(lite, Now);

        Assert.Equal(Plan.YakkuLiteCode, user.UserPlan.PlanCode);
        Assert.Equal(Now, user.UserPlan.PlanActivatedAt);
        Assert.Equal(Now.AddDays(7), user.UserPlan.PlanExpiresAt);
        Assert.True(user.IsPlanActive(Now.AddDays(6)));
        Assert.False(user.IsPlanActive(Now.AddDays(7).AddSeconds(1)));

        // Buying it again restarts the period from that moment.
        user.ActivatePlan(lite, Now.AddDays(5));
        Assert.Equal(Now.AddDays(12), user.UserPlan.PlanExpiresAt);

        user.ActivatePlan(free, Now.AddDays(6));
        Assert.Equal(Plan.FreeCode, user.UserPlan.PlanCode);
        Assert.Null(user.UserPlan.PlanActivatedAt);
        Assert.Null(user.UserPlan.PlanExpiresAt);
        Assert.True(user.IsPlanActive(Now.AddYears(5)));
    }

    [Fact]
    public void PlanUpdate_MapsMinusOneToUnlimited_AndLeavesUntouchedFieldsAlone()
    {
        var plan = Plan.Create(Plan.YakkuLiteId, Plan.YakkuLiteCode, "Yakku Lite", durationDays: 7, unlockTickets: 3, askBackMessageLimit: 3);

        plan.Update(name: null, priceMinor: null, isActive: null, unlockTickets: Plan.Unlimited);
        Assert.Null(plan.UnlockTickets);
        Assert.Equal(3, plan.AskBackMessageLimit);
        Assert.Equal(7, plan.DurationDays);

        plan.Update(name: null, priceMinor: null, isActive: null, durationDays: 14, askBackMessageLimit: Plan.Unlimited);
        Assert.Null(plan.AskBackMessageLimit);
        Assert.Equal(14, plan.DurationDays);
    }

    [Fact]
    public void CardUnlock_IsForPollsAndChecksOnly_AndAPurchaseNeverGoesBackToAPlanUnlock()
    {
        var owner = Guid.NewGuid();
        Assert.Throws<ArgumentException>(() => CardUnlock.Create(
            owner, ShareContentType.Personality, Guid.NewGuid(), CardUnlockSource.Plan, Now));

        var unlock = CardUnlock.Create(owner, ShareContentType.Poll, Guid.NewGuid(), CardUnlockSource.Plan, Now);
        Assert.True(unlock.PromoteToPurchase());
        Assert.Equal(CardUnlockSource.Purchase, unlock.Source);
        Assert.False(unlock.PromoteToPurchase());
    }

    [Fact]
    public void Participant_ReadPosition_OnlyMovesForward()
    {
        var conversation = NewConversation();
        var participant = conversation.Participants.First();
        var first = (Id: Guid.NewGuid(), At: Now);
        var second = (Id: Guid.NewGuid(), At: Now.AddSeconds(1));

        Assert.True(participant.TryAdvanceRead(second.Id, second.At, Now));
        Assert.False(participant.TryAdvanceRead(first.Id, first.At, Now));
        Assert.False(participant.TryAdvanceRead(second.Id, second.At, Now));

        Assert.Equal(second.Id, participant.LastReadMessageId);
        Assert.True(participant.TryAdvanceRead(Guid.NewGuid(), second.At.AddSeconds(1), Now));
    }

    [Fact]
    public void Participant_ReadPosition_BreaksTiesByIdInUuidOrder()
    {
        var conversation = NewConversation();
        var participant = conversation.Participants.First();
        var lower = Guid.Parse("00000000-0000-0000-0000-000000000001");
        var higher = Guid.Parse("00000000-0000-0000-0000-000000000002");

        Assert.True(participant.TryAdvanceRead(lower, Now, Now));
        Assert.True(participant.TryAdvanceRead(higher, Now, Now));
        Assert.False(participant.TryAdvanceRead(lower, Now, Now));
    }

    [Fact]
    public void Cursor_RoundTrips_AndRejectsGarbage()
    {
        var id = Guid.NewGuid();

        var decoded = AskBackCursor.TryDecode(AskBackCursor.Encode(Now, id));

        Assert.Equal((Now, id), decoded);
        Assert.Null(AskBackCursor.TryDecode(null));
        Assert.Null(AskBackCursor.TryDecode("  "));
        Assert.Throws<AppException>(() => AskBackCursor.TryDecode("not-base64!"));
        Assert.Throws<AppException>(() => AskBackCursor.TryDecode(Convert.ToBase64String("nope"u8.ToArray())));
    }

    // ---- the user's one free ask back ----

    private static AskBackConversation NewFreeAsk(Guid asker)
    {
        return AskBackConversation.Create(
            ShareContentType.Poll, Guid.NewGuid(), Guid.NewGuid(), asker, Guid.NewGuid(), Now, isFreeAsk: true);
    }

    [Fact]
    public void Create_MarksAConversationStartedWithTheFreeAsk()
    {
        Assert.False(NewConversation().IsFreeAsk);
        Assert.True(NewFreeAsk(Guid.NewGuid()).IsFreeAsk);
    }

    [Fact]
    public void FreeAsk_AllowsTheFreeAskLimit_ThenTheChatIsDone()
    {
        var asker = Guid.NewGuid();
        var conversation = NewFreeAsk(asker);
        var limit = AskBackOptions.FreeAskMessageLimit;

        Assert.Equal(limit, conversation.MessagesLeft(asker, limit));
        Assert.Equal(AskBackSendResult.Ok, conversation.TryRecordMessage(asker, limit, Now));
        Assert.Equal(AskBackSendResult.Ok, conversation.TryRecordMessage(conversation.VoterUserId!.Value, limit, Now));

        Assert.Equal(AskBackTurn.Done, conversation.TurnFor(asker, limit));
        Assert.Equal(0, conversation.MessagesLeft(asker, limit));
        Assert.Equal(AskBackSendResult.LimitReached, conversation.TryRecordMessage(asker, limit, Now));
    }

    [Fact]
    public void FinishedFreeAsk_OnALockedCard_CanBeContinuedWithAPlan_ButOtherLockedChatsCannot()
    {
        var asker = Guid.NewGuid();
        var free = NewFreeAsk(asker);
        free.TryRecordMessage(asker, 1, Now);
        free.TryRecordMessage(free.VoterUserId!.Value, 1, Now);

        // Locked card, budget used up: only the free-ask chat offers the upgrade.
        Assert.True(free.CanContinueWithPlan(asker, 1, unlocked: false, paused: false));
        Assert.False(free.CanContinueWithPlan(Guid.NewGuid(), 1, unlocked: false, paused: false));
        Assert.False(NewConversation(asker).CanContinueWithPlan(asker, 1, unlocked: false, paused: false));

        // Not yet used up: nothing to continue.
        var fresh = NewFreeAsk(asker);
        Assert.False(fresh.CanContinueWithPlan(asker, 1, unlocked: false, paused: false));

        // A blocked chat is never continued.
        free.TryBlock(free.VoterUserId!.Value, Now);
        Assert.False(free.CanContinueWithPlan(asker, 1, unlocked: false, paused: false));
    }

    [Fact]
    public void User_FreeAsk_IsAvailableOnce_AndTheFirstConsumeStaysOnRecord()
    {
        var user = new User("+15550001111", "free-ask-anon");
        Assert.True(user.FreeAskAvailable);
        Assert.Null(user.FreeAskConsumedAt);

        Assert.True(user.ConsumeFreeAsk(Now));
        Assert.False(user.FreeAskAvailable);
        Assert.Equal(Now, user.FreeAskConsumedAt);

        Assert.False(user.ConsumeFreeAsk(Now.AddDays(1)));
        Assert.Equal(Now, user.FreeAskConsumedAt);
    }
}
