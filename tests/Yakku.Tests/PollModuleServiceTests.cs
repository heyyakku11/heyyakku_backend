using FluentValidation;
using Yakku.Application.Audit;
using Yakku.Application.Common.Exceptions;
using Yakku.Application.Common.Responses;
using Yakku.Application.Polls;
using Yakku.Application.Polls.DTOs;
using Yakku.Application.Polls.Services;
using Yakku.Application.Polls.Validators;
using Yakku.Application.Votes.DTOs;
using Yakku.Application.Votes.Services;
using Yakku.Application.Votes.Validators;
using Yakku.Domain.Entities;
using Yakku.Domain.Enums;

namespace Yakku.Tests;

public class PollModuleServiceTests
{
    private static readonly byte[] Jpeg =
    [
        0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10, 0x4A, 0x46, 0x49, 0x46, 0x00, 0x01
    ];

    private static readonly byte[] Mp4 =
    [
        0x00, 0x00, 0x00, 0x18, 0x66, 0x74, 0x79, 0x70, 0x6D, 0x70, 0x34, 0x32
    ];

    private static readonly byte[] Webm =
    [
        0x1A, 0x45, 0xDF, 0xA3, 0x01, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00
    ];

    [Fact]
    public async Task CreateQuestionPoll_IsADraftWithoutMedia()
    {
        var harness = new PollHarness();
        var created = await harness.Polls.CreateAsync(QuestionRequest(), harness.UserId);

        Assert.Equal("draft", created.Status);
        Assert.Equal("none", created.MediaReadiness);
        Assert.Equal(2, created.Options.Count);
        Assert.Null(created.Media);
    }

    [Fact]
    public async Task CreatePoll_WithSameIdempotencyKey_ReturnsTheOriginalPollAndCreatesOnlyOne()
    {
        var harness = new PollHarness();

        var first = await harness.Polls.CreateAsync(QuestionRequest(), harness.UserId, "key-1");
        var retry = await harness.Polls.CreateAsync(QuestionRequest(), harness.UserId, "key-1");

        Assert.Equal(first.Id, retry.Id);
        Assert.Equal(first.ShareCode, retry.ShareCode);
        Assert.Single(harness.PollStore.Polls);
    }

    [Fact]
    public async Task CreatePoll_WithoutIdempotencyKey_CreatesEachTime()
    {
        var harness = new PollHarness();

        await harness.Polls.CreateAsync(QuestionRequest(), harness.UserId);
        await harness.Polls.CreateAsync(QuestionRequest(), harness.UserId);

        Assert.Equal(2, harness.PollStore.Polls.Count);
    }

    [Fact]
    public async Task CreatePoll_ReusingAKeyForADifferentRequest_IsAConflict()
    {
        var harness = new PollHarness();
        await harness.Polls.CreateAsync(QuestionRequest(), harness.UserId, "key-1");

        var different = QuestionRequest();
        different.Question = "A completely different question?";

        var exception = await Assert.ThrowsAsync<AppException>(() =>
            harness.Polls.CreateAsync(different, harness.UserId, "key-1"));

        Assert.Equal(409, exception.StatusCode);
        Assert.Single(harness.PollStore.Polls);
    }

    [Fact]
    public async Task CreatePoll_TheSameKeyFromAnotherUser_IsAnIndependentPoll()
    {
        var harness = new PollHarness();
        await harness.Polls.CreateAsync(QuestionRequest(), harness.UserId, "key-1");
        await harness.Polls.CreateAsync(QuestionRequest(), Guid.NewGuid(), "key-1");

        Assert.Equal(2, harness.PollStore.Polls.Count);
    }

    [Theory]
    [InlineData("")]
    [InlineData("has space")]
    [InlineData("bad#char")]
    public async Task CreatePoll_RejectsAMalformedIdempotencyKey(string key)
    {
        var harness = new PollHarness();

        var exception = await Assert.ThrowsAsync<AppException>(() =>
            harness.Polls.CreateAsync(QuestionRequest(), harness.UserId, key));
        Assert.Equal(400, exception.StatusCode);
        Assert.Empty(harness.PollStore.Polls);
    }

    [Fact]
    public async Task EditPoll_ChangesQuestionAndOptions_WhileItHasNotBeenShared()
    {
        var harness = new PollHarness();
        var created = await harness.Polls.CreateAsync(QuestionRequest(), harness.UserId);

        var edited = await harness.Polls.UpdateAsync(
            created.Id,
            new UpdatePollRequest
            {
                Question = "A better question?",
                Options =
                [
                    new CreatePollOptionRequest { Text = "Yes" },
                    new CreatePollOptionRequest { Text = "No" },
                    new CreatePollOptionRequest { Text = "Maybe" }
                ]
            },
            harness.UserId);

        Assert.Equal("A better question?", edited.Question);
        Assert.Equal(3, edited.Options.Count);
        Assert.Equal("draft", edited.Status);
    }

    [Fact]
    public async Task EditPoll_IsRefusedOnceTheOwnerHasSharedIt()
    {
        var harness = new PollHarness();
        var created = await harness.Polls.CreateAsync(QuestionRequest(), harness.UserId);
        Activate(harness, created.Id);

        var exception = await Assert.ThrowsAsync<AppException>(() =>
            harness.Polls.UpdateAsync(created.Id, new UpdatePollRequest { Question = "Too late?" }, harness.UserId));

        Assert.Equal(409, exception.StatusCode);
    }

    [Fact]
    public async Task EditPoll_OfSomeoneElse_IsNotFound()
    {
        var harness = new PollHarness();
        var created = await harness.Polls.CreateAsync(QuestionRequest(), harness.UserId);

        var exception = await Assert.ThrowsAsync<AppException>(() =>
            harness.Polls.UpdateAsync(created.Id, new UpdatePollRequest { Question = "Mine now?" }, Guid.NewGuid()));

        Assert.Equal(404, exception.StatusCode);
    }

    [Fact]
    public async Task EditMyAnswer_SetsThenChangesTheOwnersOpinion_UntilTheCardIsShared()
    {
        var harness = new PollHarness();
        var created = await harness.Polls.CreateAsync(QuestionRequest(), harness.UserId);
        var optionA = created.Options[0].Id;
        var optionB = created.Options[1].Id;

        await harness.Polls.EditMyAnswerAsync(created.Id, harness.UserId, new Yakku.Application.Votes.DTOs.CastVoteRequest { PollOptionId = optionA });
        await harness.Polls.EditMyAnswerAsync(created.Id, harness.UserId, new Yakku.Application.Votes.DTOs.CastVoteRequest { PollOptionId = optionB, Reason = "changed my mind" });

        var vote = Assert.Single(harness.StoredVotes);
        Assert.Equal(optionB, vote.PollOptionId);
        Assert.Equal("changed my mind", vote.Reason);

        Activate(harness, created.Id);
        var locked = await Assert.ThrowsAsync<AppException>(() =>
            harness.Polls.EditMyAnswerAsync(created.Id, harness.UserId, new Yakku.Application.Votes.DTOs.CastVoteRequest { PollOptionId = optionA }));
        Assert.Equal(409, locked.StatusCode);
        Assert.Equal(optionB, Assert.Single(harness.StoredVotes).PollOptionId);
    }

    [Fact]
    public async Task EditMyAnswer_RejectsAnOptionFromAnotherPoll()
    {
        var harness = new PollHarness();
        var created = await harness.Polls.CreateAsync(QuestionRequest(), harness.UserId);

        var exception = await Assert.ThrowsAsync<AppException>(() =>
            harness.Polls.EditMyAnswerAsync(created.Id, harness.UserId, new Yakku.Application.Votes.DTOs.CastVoteRequest { PollOptionId = Guid.NewGuid() }));

        Assert.Equal(400, exception.StatusCode);
    }

    [Fact]
    public async Task CreatePoll_RejectsFewerThanTwoOptions()
    {
        var harness = new PollHarness();
        var request = QuestionRequest();
        request.Options = [new CreatePollOptionRequest { Text = "Only one" }];

        var exception = await Assert.ThrowsAsync<ValidationException>(() =>
            harness.Polls.CreateAsync(request, harness.UserId));

        Assert.Contains("at least 2", exception.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task CreatePoll_RejectsMoreThanThreeOptions()
    {
        var harness = new PollHarness();
        var request = QuestionRequest();
        request.Options =
        [
            new CreatePollOptionRequest { Text = "A" },
            new CreatePollOptionRequest { Text = "B" },
            new CreatePollOptionRequest { Text = "C" },
            new CreatePollOptionRequest { Text = "D" }
        ];

        var exception = await Assert.ThrowsAsync<ValidationException>(() =>
            harness.Polls.CreateAsync(request, harness.UserId));

        Assert.Contains("at most 3", exception.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("image")]
    [InlineData("video")]
    [InlineData("audio")]
    public async Task CreateMediaPoll_WithoutUpload_IsRejected(string contentType)
    {
        var harness = new PollHarness();
        var exception = await Assert.ThrowsAsync<ValidationException>(() =>
            harness.Polls.CreateAsync(QuestionRequest(contentType), harness.UserId));

        Assert.Contains("media upload", exception.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task CreateMediaPoll_RejectsPendingUpload()
    {
        var harness = new PollHarness();
        var session = await harness.CreateSessionAsync("image", "image/jpeg", 1);
        var request = QuestionRequest("image");
        request.MediaUploadSessionId = session.SessionId;

        var exception = await Assert.ThrowsAsync<AppException>(() =>
            harness.Polls.CreateAsync(request, harness.UserId));

        Assert.Equal(409, exception.StatusCode);
    }

    [Fact]
    public async Task CreateMediaPoll_IsADraftWithReadyMedia()
    {
        var harness = new PollHarness();
        var session = await harness.CreateSessionAsync("image", "image/jpeg", 1);
        harness.Storage.Put(session.ObjectKey, Jpeg, "image/jpeg");
        await harness.Sessions.CompleteAsync(
            session.SessionId,
            MediaOwner.ForUser(harness.UserId),
            new CompleteMediaUploadRequest { SelectionVersion = 1 });

        var request = QuestionRequest("image");
        request.MediaUploadSessionId = session.SessionId;
        var created = await harness.Polls.CreateAsync(request, harness.UserId);

        Assert.Equal("draft", created.Status);
        Assert.Equal("ready", created.MediaReadiness);
        Assert.NotNull(created.Media);
    }

    [Fact]
    public async Task CreatePoll_RejectsMismatchedMediaType()
    {
        var harness = new PollHarness();
        var session = await harness.CreateSessionAsync("video", "video/mp4", 2);

        var request = QuestionRequest("image");
        request.MediaUploadSessionId = session.SessionId;

        var exception = await Assert.ThrowsAsync<AppException>(() =>
            harness.Polls.CreateAsync(request, harness.UserId));

        Assert.Equal(400, exception.StatusCode);
    }

    [Fact]
    public async Task ReplacingMedia_DoesNotAttachObsoleteUpload()
    {
        var harness = new PollHarness();
        var first = await harness.CreateSessionAsync("image", "image/jpeg", 1);
        var second = await harness.CreateSessionAsync("image", "image/jpeg", 2);
        harness.Storage.Put(second.ObjectKey, Jpeg, "image/jpeg");
        await harness.Sessions.CompleteAsync(second.SessionId, MediaOwner.ForUser(harness.UserId), new CompleteMediaUploadRequest { SelectionVersion = 2 });

        var obsolete = QuestionRequest("image");
        obsolete.MediaUploadSessionId = first.SessionId;
        var rejected = await Assert.ThrowsAsync<AppException>(() => harness.Polls.CreateAsync(obsolete, harness.UserId));
        Assert.Equal(409, rejected.StatusCode);

        var current = QuestionRequest("image");
        current.MediaUploadSessionId = second.SessionId;
        var created = await harness.Polls.CreateAsync(current, harness.UserId);

        Assert.Equal("ready", created.MediaReadiness);
        Assert.Equal(second.ObjectKey, harness.PollStore.Polls.Single().Media!.ObjectKey);
    }

    [Fact]
    public async Task LateCompletion_CannotReplaceCurrentSelection()
    {
        var harness = new PollHarness();
        var first = await harness.CreateSessionAsync("image", "image/jpeg", 1);
        var second = await harness.CreateSessionAsync("image", "image/jpeg", 2);
        harness.Storage.Put(first.ObjectKey, Jpeg, "image/jpeg");
        harness.Storage.Put(second.ObjectKey, Jpeg, "image/jpeg");
        await harness.Sessions.CompleteAsync(second.SessionId, MediaOwner.ForUser(harness.UserId), new CompleteMediaUploadRequest { SelectionVersion = 2 });

        var request = QuestionRequest("image");
        request.MediaUploadSessionId = second.SessionId;
        var created = await harness.Polls.CreateAsync(request, harness.UserId);

        var late = await Assert.ThrowsAsync<AppException>(() =>
            harness.Sessions.CompleteAsync(first.SessionId, MediaOwner.ForUser(harness.UserId), new CompleteMediaUploadRequest { SelectionVersion = 1 }));

        Assert.Equal(409, late.StatusCode);
        Assert.Equal(second.ObjectKey, harness.PollStore.Polls.Single(poll => poll.Id == created.Id).Media!.ObjectKey);
    }

    [Fact]
    public async Task CompleteUpload_IsIdempotent()
    {
        var harness = new PollHarness();
        var session = await harness.CreateSessionAsync("image", "image/jpeg", 1);
        harness.Storage.Put(session.ObjectKey, Jpeg, "image/jpeg");
        var request = new CompleteMediaUploadRequest { SelectionVersion = 1 };

        var first = await harness.Sessions.CompleteAsync(session.SessionId, MediaOwner.ForUser(harness.UserId), request);
        var second = await harness.Sessions.CompleteAsync(session.SessionId, MediaOwner.ForUser(harness.UserId), request);

        Assert.Equal("uploaded", first.Status);
        Assert.Equal(first.SessionId, second.SessionId);
        Assert.Equal("uploaded", second.Status);
        Assert.Equal(1, harness.Storage.HeadCalls);
    }

    [Fact]
    public async Task AttachUpload_RejectsAnotherUsersSession()
    {
        var owner = new PollHarness();
        var other = new PollHarness();
        var session = await owner.CreateSessionAsync("image", "image/jpeg", 1);
        owner.Storage.Put(session.ObjectKey, Jpeg, "image/jpeg");
        await owner.Sessions.CompleteAsync(session.SessionId, MediaOwner.ForUser(owner.UserId), new CompleteMediaUploadRequest { SelectionVersion = 1 });

        var request = QuestionRequest("image");
        request.MediaUploadSessionId = session.SessionId;
        var exception = await Assert.ThrowsAsync<AppException>(() => other.Polls.CreateAsync(request, other.UserId));

        Assert.Equal(404, exception.StatusCode);
    }

    [Fact]
    public async Task Reshare_OpensTheOwnersClosedPollAgain_For24Hours_AndIsAudited()
    {
        var harness = new PollHarness();
        var created = await harness.Polls.CreateAsync(QuestionRequest(), harness.UserId);
        Activate(harness, created.Id);
        var closed = await harness.Polls.ClosePollAsync(created.Id, harness.UserId);

        var reshared = await harness.Polls.ResharePollAsync(created.Id, harness.UserId);

        Assert.Equal("active", reshared.Status);
        Assert.Null(reshared.ClosedAt);
        Assert.Equal(closed.ClosedAt!.Value.AddHours(24), reshared.ExpiresAt);
        Assert.Equal(created.ShareCode, reshared.ShareCode);
        Assert.Contains(harness.Audit.Polls, e => e.EventType == AuditEvents.Poll.Reshared && e.ActorUserId == harness.UserId);
    }

    [Fact]
    public async Task Reshare_IsRefusedForAPollThatIsStillOpen()
    {
        var harness = new PollHarness();
        var created = await harness.Polls.CreateAsync(QuestionRequest(), harness.UserId);

        Activate(harness, created.Id);
        var exception = await Assert.ThrowsAsync<AppException>(() =>
            harness.Polls.ResharePollAsync(created.Id, harness.UserId));

        Assert.Equal(409, exception.StatusCode);
    }

    [Fact]
    public async Task Reshare_OnlyTheOwnerCan_AnyoneElseSeesNotFound_AndTheClosedPollStaysClosed()
    {
        var owner = new PollHarness();
        var created = await owner.Polls.CreateAsync(QuestionRequest(), owner.UserId);
        Activate(owner, created.Id);
        await owner.Polls.ClosePollAsync(created.Id, owner.UserId);

        var stranger = await Assert.ThrowsAsync<AppException>(() =>
            owner.Polls.ResharePollAsync(created.Id, Guid.NewGuid()));
        var missing = await Assert.ThrowsAsync<AppException>(() =>
            owner.Polls.ResharePollAsync(Guid.NewGuid(), owner.UserId));

        Assert.Equal(404, stranger.StatusCode);
        Assert.Equal(404, missing.StatusCode);
        Assert.Equal(CardStatus.Closed, (await owner.PollStore.GetByIdAsync(created.Id))!.Status);
    }

    [Fact]
    public async Task Publish_RejectsAlreadyActivePoll()
    {
        var harness = new PollHarness();
        var created = await harness.Polls.CreateAsync(QuestionRequest(), harness.UserId);
        Activate(harness, created.Id);

        var exception = await Assert.ThrowsAsync<AppException>(() =>
            harness.Polls.PublishAsync(created.Id, harness.UserId));

        Assert.Equal(409, exception.StatusCode);
    }

    [Fact]
    public async Task Publish_RejectsQuestionPollWithMedia()
    {
        var poll = new Poll(Guid.NewGuid(), "Which?", PollContentType.Question);
        poll.AddTextOption("A", 1);
        poll.AddTextOption("B", 2);
        var media = new PollMedia(poll.Id, PollMediaType.Image, "image-bucket", "polls/pending/file.jpg", "image/jpeg", 12, null, null);

        var exception = Assert.Throws<InvalidOperationException>(() => poll.AttachMedia(media));

        Assert.Contains("Question polls cannot have media", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Publish_RejectsIncompatibleMedia()
    {
        var harness = new PollHarness();
        var session = await harness.CreateSessionAsync("video", "video/mp4", 1);
        harness.Storage.Put(session.ObjectKey, Mp4, "video/mp4");
        await harness.Sessions.CompleteAsync(session.SessionId, MediaOwner.ForUser(harness.UserId), new CompleteMediaUploadRequest { SelectionVersion = 1 });

        var request = QuestionRequest("audio");
        request.MediaUploadSessionId = session.SessionId;
        var exception = await Assert.ThrowsAsync<AppException>(() => harness.Polls.CreateAsync(request, harness.UserId));

        Assert.Equal(400, exception.StatusCode);
    }

    [Fact]
    public async Task Delete_IsLimitedToTheCreator()
    {
        var owner = new PollHarness();
        var other = new PollHarness();
        var created = await owner.Polls.CreateAsync(QuestionRequest(), owner.UserId);

        var delete = await Assert.ThrowsAsync<AppException>(() => other.Polls.DeletePollAsync(created.Id, other.UserId));
        Assert.Equal(404, delete.StatusCode);

        await owner.Polls.DeletePollAsync(created.Id, owner.UserId);
        Assert.Empty(owner.PollStore.Polls);
    }

    [Fact]
    public async Task Delete_WorksInAnyState_ActiveClosedAndExpired()
    {
        var harness = new PollHarness();
        var active = await harness.Polls.CreateAsync(QuestionRequest(), harness.UserId);
        var closed = await harness.Polls.CreateAsync(QuestionRequest(), harness.UserId);
        Activate(harness, closed.Id);
        await harness.Polls.ClosePollAsync(closed.Id, harness.UserId);
        var expired = await harness.Polls.CreateAsync(QuestionRequest(), harness.UserId);
        typeof(Poll).GetProperty(nameof(Poll.ExpiresAt))!.SetValue(
            harness.PollStore.Polls.Single(p => p.Id == expired.Id),
            DateTime.UtcNow.AddMinutes(-5));

        await harness.Polls.DeletePollAsync(closed.Id, harness.UserId);
        await harness.Polls.DeletePollAsync(expired.Id, harness.UserId);
        await harness.Polls.DeletePollAsync(active.Id, harness.UserId);

        Assert.Empty(harness.PollStore.Polls);
    }

    [Fact]
    public async Task Vote_AllowsOneVotePerUser()
    {
        var harness = new PollHarness();
        var created = await harness.Polls.CreateAsync(QuestionRequest(), harness.UserId);
        var optionId = created.Options[0].Id;
        var voter = Guid.NewGuid();

        await harness.Votes.CastAsync(created.Id, voter, new CastVoteRequest { PollId = created.Id, PollOptionId = optionId }, CancellationToken.None);
        var duplicate = await Assert.ThrowsAsync<AppException>(() =>
            harness.Votes.CastAsync(created.Id, voter, new CastVoteRequest { PollId = created.Id, PollOptionId = optionId }, CancellationToken.None));

        Assert.Equal(409, duplicate.StatusCode);
    }

    [Fact]
    public async Task Vote_RejectsOptionFromAnotherPoll()
    {
        var harness = new PollHarness();
        var first = await harness.Polls.CreateAsync(QuestionRequest(), harness.UserId);
        var second = await harness.Polls.CreateAsync(QuestionRequest(), harness.UserId);

        var exception = await Assert.ThrowsAsync<AppException>(() =>
            harness.Votes.CastAsync(
                first.Id,
                Guid.NewGuid(),
                new CastVoteRequest { PollId = first.Id, PollOptionId = second.Options[0].Id },
                CancellationToken.None));

        Assert.Equal(400, exception.StatusCode);
    }

    [Fact]
    public async Task Vote_RequiresExactlyOneAnswer()
    {
        var harness = new PollHarness();
        var created = await harness.Polls.CreateAsync(QuestionRequest(), harness.UserId);
        var voter = Guid.NewGuid();

        await Assert.ThrowsAsync<ValidationException>(() =>
            harness.Votes.CastAsync(created.Id, voter, new CastVoteRequest { PollId = created.Id }, CancellationToken.None));
        await Assert.ThrowsAsync<ValidationException>(() =>
            harness.Votes.CastAsync(
                created.Id,
                voter,
                new CastVoteRequest
                {
                    PollId = created.Id,
                    PollOptionId = created.Options[0].Id,
                    CustomAnswer = "Both"
                },
                CancellationToken.None));
    }

    [Fact]
    public async Task Vote_AllowsReasonOnEitherAnswer()
    {
        var harness = new PollHarness();
        var created = await harness.Polls.CreateAsync(QuestionRequest(), harness.UserId);

        var optionVote = await harness.Votes.CastAsync(
            created.Id,
            Guid.NewGuid(),
            new CastVoteRequest { PollId = created.Id, PollOptionId = created.Options[0].Id, Reason = "I prefer this option." },
            CancellationToken.None);
        var customVote = await harness.Votes.CastAsync(
            created.Id,
            Guid.NewGuid(),
            new CastVoteRequest { PollId = created.Id, CustomAnswer = "Rust", Reason = "I prefer Rust for this use case." },
            CancellationToken.None);

        Assert.Equal("I prefer this option.", optionVote.Reason);
        Assert.Equal("I prefer Rust for this use case.", customVote.Reason);
        Assert.Equal("Rust", customVote.CustomAnswer);
    }

    [Fact]
    public async Task Results_AggregateOptionAndCustomVotes()
    {
        var harness = new PollHarness();
        var created = await harness.Polls.CreateAsync(QuestionRequest(), harness.UserId);

        // Below the reveal limit only the progress, question and option text come back.
        var locked = await harness.Polls.GetResultsAsync(created.Id, harness.UserId);

        Assert.False(locked.ResultsUnlocked);
        Assert.Equal(Yakku.Application.Common.OperationalSettings.Results.MinVotesToReveal, locked.MinVotes);
        Assert.Equal(0, locked.VoteProgress);
        Assert.Equal(0, locked.TotalVoteCount);
        Assert.All(locked.Options, option =>
        {
            Assert.Equal(0, option.VoteCount);
            Assert.False(string.IsNullOrEmpty(option.Text));
        });

        await harness.Votes.CastAsync(created.Id, Guid.NewGuid(), new CastVoteRequest { PollId = created.Id, PollOptionId = created.Options[0].Id, Reason = "Because" }, CancellationToken.None);
        await harness.Votes.CastAsync(created.Id, Guid.NewGuid(), new CastVoteRequest { PollId = created.Id, CustomAnswer = "Rust" }, CancellationToken.None);
        for (var i = 0; i < 3; i++)
        {
            await harness.Votes.CastAsync(created.Id, Guid.NewGuid(), new CastVoteRequest { PollId = created.Id, PollOptionId = created.Options[1].Id }, CancellationToken.None);
        }

        var results = await harness.Polls.GetResultsAsync(created.Id, harness.UserId);

        Assert.True(results.ResultsUnlocked);
        Assert.Equal(5, results.TotalVoteCount);
        Assert.Equal(1, results.CustomAnswerCount);
        Assert.Equal(1, results.TotalWhyCount);
        Assert.Equal(1, results.Options.Single(option => option.Id == created.Options[0].Id).VoteCount);
        Assert.Equal(3, results.Options.Single(option => option.Id == created.Options[1].Id).VoteCount);
    }

    [Fact]
    public async Task Results_DoNotCountTheCreatorsOwnVoteTowardsTheLimit()
    {
        var harness = new PollHarness();
        var created = await harness.Polls.CreateAsync(QuestionRequest(), harness.UserId);
        await harness.Votes.CastAsync(created.Id, harness.UserId, new CastVoteRequest { PollId = created.Id, PollOptionId = created.Options[0].Id }, CancellationToken.None);

        var results = await harness.Polls.GetResultsAsync(created.Id, harness.UserId);

        Assert.False(results.ResultsUnlocked);
        Assert.Equal(0, results.VoteProgress);

        var min = Yakku.Application.Common.OperationalSettings.Results.MinVotesToReveal;
        for (var i = 0; i < min - 1; i++)
        {
            await harness.Votes.CastAsync(created.Id, Guid.NewGuid(), new CastVoteRequest { PollId = created.Id, PollOptionId = created.Options[0].Id }, CancellationToken.None);
        }

        Assert.False((await harness.Polls.GetResultsAsync(created.Id, harness.UserId)).ResultsUnlocked);

        await harness.Votes.CastAsync(created.Id, Guid.NewGuid(), new CastVoteRequest { PollId = created.Id, PollOptionId = created.Options[0].Id }, CancellationToken.None);

        results = await harness.Polls.GetResultsAsync(created.Id, harness.UserId);

        Assert.True(results.ResultsUnlocked);
        Assert.Equal(min, results.VoteProgress);
    }

    [Fact]
    public async Task Cleanup_DoesNotDeleteReferencedMedia()
    {
        var harness = new PollHarness();
        var referenced = MediaUploadSession.ForUser(
            harness.UserId,
            null,
            PollMediaType.Image,
            "image-bucket",
            ".jpg",
            "image/jpeg",
            Jpeg.Length,
            1,
            DateTime.UtcNow.AddMinutes(-5));
        var orphan = MediaUploadSession.ForUser(
            harness.UserId,
            null,
            PollMediaType.Image,
            "image-bucket",
            ".jpg",
            "image/jpeg",
            Jpeg.Length,
            2,
            DateTime.UtcNow.AddMinutes(-5));
        await harness.SessionStore.AddAsync(referenced);
        await harness.SessionStore.AddAsync(orphan);
        harness.SessionStore.IsReferenced = (bucket, key) => key == referenced.ObjectKey;

        await harness.Cleanup.CleanupAsync();

        Assert.DoesNotContain(referenced.ObjectKey, harness.Storage.Deleted);
        Assert.Contains(orphan.ObjectKey, harness.Storage.Deleted);
    }

    [Fact]
    public async Task CompleteUpload_KeepsSessionWhenDatabaseUpdateFails()
    {
        var harness = new PollHarness();
        var session = await harness.CreateSessionAsync("image", "image/jpeg", 1);
        harness.Storage.Put(session.ObjectKey, Jpeg, "image/jpeg");
        harness.SessionStore.ThrowOnUpload = true;

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            harness.Sessions.CompleteAsync(session.SessionId, MediaOwner.ForUser(harness.UserId), new CompleteMediaUploadRequest { SelectionVersion = 1 }));

        var stored = await harness.SessionStore.GetByIdAsync(session.SessionId);
        Assert.Equal(MediaUploadStatus.Pending, stored!.Status);
        Assert.Equal(session.ObjectKey, stored.ObjectKey);

        harness.SessionStore.ThrowOnUpload = false;
        var completed = await harness.Sessions.CompleteAsync(
            session.SessionId,
            MediaOwner.ForUser(harness.UserId),
            new CompleteMediaUploadRequest { SelectionVersion = 1 });
        Assert.Equal("uploaded", completed.Status);
    }

    [Fact]
    public void MediaSignature_RejectsMismatchedBytes()
    {
        Assert.False(MediaSignature.Matches(PollMediaType.Image, "image/jpeg", Mp4));
        Assert.True(MediaSignature.Matches(PollMediaType.Video, "video/mp4", Mp4));
        Assert.True(MediaSignature.Matches(PollMediaType.Video, "video/webm", Webm));
        Assert.False(PollMediaCatalog.TryNormalize(PollMediaType.Image, "image/gif", out _));
        Assert.False(PollMediaCatalog.TryNormalize(PollMediaType.Video, "video/quicktime", out _));
        Assert.Equal(20 * 1024 * 1024, MediaUploadPolicy.Default.MaxBytes(PollMediaType.Audio));
        Assert.Equal(TimeSpan.FromSeconds(60), MediaUploadPolicy.Default.MaxDuration(PollMediaType.Video));
        Assert.Equal(TimeSpan.FromSeconds(120), MediaUploadPolicy.Default.MaxDuration(PollMediaType.Audio));
    }

    [Fact]
    public async Task GetUpload_ReturnsOwnerStatusOnly()
    {
        var owner = new PollHarness();
        var other = new PollHarness();
        var session = await owner.CreateSessionAsync("image", "image/jpeg", 1);

        var status = await owner.Sessions.GetAsync(session.SessionId, MediaOwner.ForUser(owner.UserId));
        Assert.Equal("pending", status.Status);

        var denied = await Assert.ThrowsAsync<AppException>(() =>
            other.Sessions.GetAsync(session.SessionId, MediaOwner.ForUser(other.UserId)));
        Assert.Equal(404, denied.StatusCode);
    }

    [Fact]
    public async Task GetAccess_RequiresUploadedMedia()
    {
        var harness = new PollHarness();
        var session = await harness.CreateSessionAsync("image", "image/jpeg", 1);

        var pending = await Assert.ThrowsAsync<AppException>(() =>
            harness.Sessions.GetAccessAsync(session.SessionId, MediaOwner.ForUser(harness.UserId)));
        Assert.Equal(409, pending.StatusCode);

        harness.Storage.Put(session.ObjectKey, Jpeg, "image/jpeg");
        await harness.Sessions.CompleteAsync(
            session.SessionId,
            MediaOwner.ForUser(harness.UserId),
            new CompleteMediaUploadRequest { SelectionVersion = 1 });

        var access = await harness.Sessions.GetAccessAsync(session.SessionId, MediaOwner.ForUser(harness.UserId));
        Assert.False(string.IsNullOrWhiteSpace(access.Url));
    }

    [Fact]
    public async Task CompleteVideo_RejectsExcessiveDuration()
    {
        var harness = new PollHarness();
        harness.Inspector.DurationMs = 61_000;
        var session = await harness.CreateSessionAsync("video", "video/mp4", 1);
        harness.Storage.Put(session.ObjectKey, Mp4, "video/mp4");

        var exception = await Assert.ThrowsAsync<AppException>(() =>
            harness.Sessions.CompleteAsync(
                session.SessionId,
                MediaOwner.ForUser(harness.UserId),
                new CompleteMediaUploadRequest { SelectionVersion = 1 }));

        Assert.Equal(400, exception.StatusCode);
        var stored = await harness.SessionStore.GetByIdAsync(session.SessionId);
        Assert.Equal(MediaUploadStatus.Failed, stored!.Status);
        Assert.Contains(session.ObjectKey, harness.Storage.Deleted);
    }

    [Fact]
    public async Task CompleteVideo_PersistsDuration()
    {
        var harness = new PollHarness();
        harness.Inspector.DurationMs = 12_500;
        var session = await harness.CreateSessionAsync("video", "video/mp4", 1);
        harness.Storage.Put(session.ObjectKey, Mp4, "video/mp4");

        var completed = await harness.Sessions.CompleteAsync(
            session.SessionId,
            MediaOwner.ForUser(harness.UserId),
            new CompleteMediaUploadRequest { SelectionVersion = 1 });

        Assert.Equal(12_500, completed.DurationMs);

        var request = QuestionRequest("video");
        request.MediaUploadSessionId = session.SessionId;
        var poll = await harness.Polls.CreateAsync(request, harness.UserId);
        Assert.Equal(12_500, poll.Media!.DurationMs);
    }

    [Fact]
    public async Task Update_RejectsActivePoll()
    {
        var harness = new PollHarness();
        var created = await harness.Polls.CreateAsync(QuestionRequest(), harness.UserId);

        var exception = await Assert.ThrowsAsync<AppException>(() =>
            harness.Polls.UpdateAsync(
                created.Id,
                new UpdatePollRequest { Question = "Updated question?" },
                harness.UserId));

        Assert.Equal(409, exception.StatusCode);
    }

    [Fact]
    public async Task CreateUpload_EnforcesPendingQuota()
    {
        var harness = new PollHarness(policy: new MediaUploadPolicy(
            MediaUploadPolicy.DefaultImageMaxBytes,
            MediaUploadPolicy.DefaultAudioMaxBytes,
            MediaUploadPolicy.DefaultVideoMaxBytes,
            TimeSpan.FromSeconds(60),
            TimeSpan.FromSeconds(120),
            maxPendingPerUser: 1,
            maxConcurrentIncompletePerUser: 5,
            maxStorageBytesPerUser: MediaUploadPolicy.DefaultMaxStorageBytesPerUser,
            TimeSpan.FromMinutes(15),
            TimeSpan.FromMinutes(15),
            TimeSpan.FromHours(24)));

        await harness.CreateSessionAsync("image", "image/jpeg", 1);
        var exception = await Assert.ThrowsAsync<AppException>(() =>
            harness.CreateSessionAsync("image", "image/jpeg", 2));
        Assert.Equal(409, exception.StatusCode);
    }

    [Fact]
    public async Task Cleanup_PurgesFailedSessions()
    {
        var harness = new PollHarness();
        var session = await harness.CreateSessionAsync("image", "image/jpeg", 1);
        harness.Storage.Put(session.ObjectKey, Mp4, "image/jpeg");

        await Assert.ThrowsAsync<AppException>(() =>
            harness.Sessions.CompleteAsync(
                session.SessionId,
                MediaOwner.ForUser(harness.UserId),
                new CompleteMediaUploadRequest { SelectionVersion = 1 }));

        var stored = await harness.SessionStore.GetByIdAsync(session.SessionId);
        Assert.Equal(MediaUploadStatus.Failed, stored!.Status);
        Assert.Contains(session.ObjectKey, harness.Storage.Deleted);
    }

    [Fact]
    public async Task PollAudit_RecordsCreateAndFailedStateTransition()
    {
        var harness = new PollHarness();
        var created = await harness.Polls.CreateAsync(QuestionRequest(), harness.UserId);

        var createdEntry = Assert.Single(harness.Audit.Polls);
        Assert.Equal(AuditEvents.Poll.Created, createdEntry.EventType);
        Assert.Equal(AuditOutcome.Success, createdEntry.Outcome);
        Assert.Equal(created.Id, createdEntry.PollId);
        Assert.Equal(harness.UserId, createdEntry.ActorUserId);
        Assert.Equal("draft", createdEntry.ToStatus);

        // Publishing an already active poll is an invalid state transition.
        Activate(harness, created.Id);
        await Assert.ThrowsAsync<AppException>(() => harness.Polls.PublishAsync(created.Id, harness.UserId));

        var failed = harness.Audit.Polls.Last();
        Assert.Equal(AuditEvents.Poll.OperationFailed, failed.EventType);
        Assert.Equal(AuditOutcome.Failure, failed.Outcome);
        Assert.Equal(ApiErrorCodes.Conflict, failed.ErrorCode);
        Assert.Equal(AuditEvents.Poll.Published, failed.Metadata!["attempted"]);
    }

    [Fact]
    public async Task PollAudit_RecordsPermissionFailureWithoutLeakingExistence()
    {
        var harness = new PollHarness();
        var created = await harness.Polls.CreateAsync(QuestionRequest(), harness.UserId);
        var intruder = Guid.NewGuid();

        var exception = await Assert.ThrowsAsync<AppException>(() => harness.Polls.DeletePollAsync(created.Id, intruder));

        Assert.Equal(404, exception.StatusCode);
        Assert.Single(harness.PollStore.Polls);
        var denied = Assert.Single(harness.Audit.Polls, entry => entry.EventType == AuditEvents.Poll.PermissionDenied);
        Assert.Equal(AuditOutcome.Denied, denied.Outcome);
        Assert.Equal(intruder, denied.ActorUserId);
        Assert.Equal(created.Id, denied.PollId);
    }

    [Fact]
    public async Task PollAudit_RecordsDeletion()
    {
        var harness = new PollHarness();
        var created = await harness.Polls.CreateAsync(QuestionRequest(), harness.UserId);

        await harness.Polls.DeletePollAsync(created.Id, harness.UserId);

        var deleted = Assert.Single(harness.Audit.Polls, entry => entry.EventType == AuditEvents.Poll.Deleted);
        Assert.Equal(created.Id, deleted.PollId);
        Assert.Equal(AuditOutcome.Success, deleted.Outcome);
    }

    [Fact]
    public async Task VoteAudit_RecordsOutcomesWithoutAnswerDetail()
    {
        var harness = new PollHarness();
        var created = await harness.Polls.CreateAsync(QuestionRequest(), harness.UserId);
        var voter = Guid.NewGuid();
        var request = new CastVoteRequest
        {
            PollId = created.Id,
            PollOptionId = created.Options[0].Id,
            Reason = "private reason"
        };

        await harness.Votes.CastAsync(created.Id, voter, request, CancellationToken.None);
        await Assert.ThrowsAsync<AppException>(() =>
            harness.Votes.CastAsync(created.Id, voter, request, CancellationToken.None));

        var cast = Assert.Single(harness.Audit.Polls, entry => entry.EventType == AuditEvents.Poll.VoteCast);
        Assert.Equal(voter, cast.VoterUserId);
        Assert.Null(cast.ActorUserId);
        Assert.Null(cast.Metadata);

        var rejected = Assert.Single(harness.Audit.Polls, entry => entry.EventType == AuditEvents.Poll.VoteRejected);
        Assert.Equal(ApiErrorCodes.AlreadyVoted, rejected.ErrorCode);
        Assert.Equal(AuditOutcome.Failure, rejected.Outcome);
        Assert.DoesNotContain(
            harness.Audit.Polls,
            entry => (entry.Metadata?.Values.Any(value => value?.Contains("private reason") == true)) == true);
    }

    private static void Activate(PollHarness harness, Guid pollId) =>
        harness.PollStore.Polls.Single(poll => poll.Id == pollId).MarkPublished();

    private static CreatePollRequest QuestionRequest(string contentType = "question")
    {
        return new CreatePollRequest
        {
            Question = "Which presentation is better?",
            ContentType = contentType,
            Options =
            [
                new CreatePollOptionRequest { Text = "Option A", DisplayOrder = 1 },
                new CreatePollOptionRequest { Text = "Option B", DisplayOrder = 2 }
            ]
        };
    }

    private sealed class PollHarness
    {
        private readonly List<PollVote> _votes = [];

        public IReadOnlyList<PollVote> StoredVotes => _votes;

        public PollHarness(MediaUploadPolicy? policy = null)
        {
            UserId = Guid.NewGuid();
            PollStore = new InMemoryPollRepository(_votes);
            SessionStore = new InMemorySessionRepository();
            Storage = new FakeObjectStorage();
            Inspector = new FakeMediaInspector();
            policy ??= MediaUploadPolicy.Default;
            Polls = new PollService(
                PollStore,
                SessionStore,
                Storage,
                policy,
                new CreatePollValidator(),
                new UpdatePollValidator(),
                Audit,
                new NoOpStreakService());
            Sessions = new MediaUploadSessionService(
                SessionStore,
                PollStore,
                new FakeBuckets(),
                Storage,
                policy,
                Inspector,
                new CreateMediaUploadSessionValidator(),
                new CompleteMediaUploadValidator());
            Votes = new VoteService(PollStore, new InMemoryVoteRepository(_votes), new CastVoteValidator(), Audit);
            Cleanup = new MediaUploadCleanupService(SessionStore, Storage);
        }

        public Guid UserId { get; }

        public RecordingAuditLogWriter Audit { get; } = new();

        public InMemoryPollRepository PollStore { get; }

        public InMemorySessionRepository SessionStore { get; }

        public FakeObjectStorage Storage { get; }

        public FakeMediaInspector Inspector { get; }

        public PollService Polls { get; }

        public MediaUploadSessionService Sessions { get; }

        public VoteService Votes { get; }

        public MediaUploadCleanupService Cleanup { get; }

        public Task<MediaUploadSessionResponse> CreateSessionAsync(string mediaType, string contentType, long version)
        {
            var bytes = contentType == "video/mp4" ? Mp4 : Jpeg;
            return Sessions.CreateAsync(
                new CreateMediaUploadSessionRequest
                {
                    MediaType = mediaType,
                    FileName = "advisory-name.bin",
                    ContentType = contentType,
                    FileSize = bytes.Length,
                    SelectionVersion = version
                }, MediaOwner.ForUser(UserId));
        }
    }
}
