using Microsoft.Extensions.Options;
using Yakku.Application.Auth.Interfaces;
using Yakku.Application.Caching;
using Yakku.Application.Checks.Interfaces;
using Yakku.Application.Common.Exceptions;
using Yakku.Application.Common.Responses;
using Yakku.Application.Configuration;
using Yakku.Application.Entitlements;
using Yakku.Application.Polls;
using Yakku.Application.Polls.Interfaces;
using Yakku.Application.Polls.Mapper;
using Yakku.Application.Users.DTOs;
using Yakku.Application.Users.Interfaces;
using Yakku.Application.Users.Mapper;
using Yakku.Application.Streaks.Interfaces;
using Yakku.Application.Votes.Interfaces;

namespace Yakku.Application.Users.Services
{
    public class UserService : IUserService
    {
        private readonly IUserRepository _userRepository;
        private readonly IPollRepository _pollRepository;
        private readonly ICheckRepository _checkRepository;
        private readonly IUserFunCardRepository _funCardRepository;
        private readonly IVoteRepository _voteRepository;
        private readonly IUserStatsRepository _stats;
        private readonly IStreakService _streaks;
        private readonly IEntitlementRepository _entitlements;
        private readonly IResponseCache _cache;
        private readonly ResponseCacheOptions _cacheOptions;
        private readonly TimeProvider _time;

        public UserService(
            IUserRepository userRepository,
            IPollRepository pollRepository,
            ICheckRepository checkRepository,
            IUserFunCardRepository funCardRepository,
            IVoteRepository voteRepository,
            IUserStatsRepository stats,
            IStreakService streaks,
            IEntitlementRepository entitlements,
            TimeProvider time,
            IResponseCache? cache = null,
            IOptions<ResponseCacheOptions>? cacheOptions = null)
        {
            _userRepository = userRepository;
            _pollRepository = pollRepository;
            _checkRepository = checkRepository;
            _funCardRepository = funCardRepository;
            _voteRepository = voteRepository;
            _stats = stats;
            _streaks = streaks;
            _entitlements = entitlements;
            _time = time;
            _cache = cache ?? new NullResponseCache();
            _cacheOptions = cacheOptions?.Value ?? new ResponseCacheOptions();
        }

        public async Task<UserProfileResponse?> GetMeAsync(
            Guid userId,
            CancellationToken cancellationToken = default)
        {
            return await _cache.GetOrSetAsync(
                ResponseCacheKeys.UsersMe(userId),
                _cacheOptions.UsersMeSoft,
                _cacheOptions.UsersMeHard,
                async ct =>
                {
                    var user = await _userRepository.GetByIdAsync(userId, ct);
                    return user is null ? null : await BuildProfileAsync(user, ct);
                },
                cancellationToken);
        }

        private async Task<UserProfileResponse> BuildProfileAsync(
            Yakku.Domain.Entities.User user,
            CancellationToken cancellationToken)
        {
            var response = user.ToProfileResponse();
            var counts = await _stats.GetActivityCountsAsync(user.Id, cancellationToken);
            var streak = await _streaks.GetAsync(user.Id, cancellationToken);
            response.Stats = new UserStatsDetails
            {
                CardsMade = counts.CardsMade,
                VotesCast = counts.VotesCast,
                Streak = new UserStreakSummary
                {
                    CurrentStreak = streak.CurrentStreak,
                    LongestStreak = streak.LongestStreak
                }
            };

            var now = _time.GetUtcNow().UtcDateTime;
            var planState = await _entitlements.GetUserPlanAsync(user.Id, now, cancellationToken);
            if (planState is not null)
            {
                response.Account.CurrentPlan.UnlockTickets = planState.Plan.UnlockTickets;
                response.Account.CurrentPlan.CardsUnlocked = await _entitlements.CountPlanUnlocksAsync(
                    user.Id,
                    planState.EntitlementId,
                    planState.ActivatedAt ?? DateTime.MinValue,
                    cancellationToken);
            }

            return response;
        }

        public Task<UserPollsPage> GetAskedPollsAsync(
            Guid userId,
            string? cursor,
            CancellationToken cancellationToken = default)
        {
            return _cache.GetOrSetAsync(
                ResponseCacheKeys.AsksAsked(userId, cursor),
                _cacheOptions.ListSoft,
                _cacheOptions.ListHard,
                ct => LoadAskedPollsAsync(userId, cursor, ct),
                cancellationToken);
        }

        private async Task<UserPollsPage> LoadAskedPollsAsync(
            Guid userId,
            string? cursor,
            CancellationToken cancellationToken)
        {
            // "My asks" is one list of everything the user made: polls and checks, newest first. Both sources use
            // the same (created-at, id) order and cursor, so each is read one page deep and merged.
            var decoded = PollCursor.TryDecode(cursor);
            var take = PollCursor.PageSize + 1;
            var polls = await _pollRepository.GetCreatedByUserAsync(
                userId,
                decoded?.CreatedAt,
                decoded?.Id,
                take,
                cancellationToken);
            var checks = await _checkRepository.GetUserChecksPageAsync(
                userId,
                decoded?.CreatedAt,
                decoded?.Id,
                take,
                cancellationToken);

            var funCards = await _funCardRepository.GetUserFunCardsPageAsync(
                userId,
                decoded?.CreatedAt,
                decoded?.Id,
                take,
                cancellationToken);

            var merged = polls
                .Select(poll => (poll.CreatedAt, poll.Id, Poll: poll, Check: (Yakku.Domain.Entities.UserCheck?)null, Fun: (Yakku.Domain.Entities.UserFunCard?)null))
                .Concat(checks.Select(check => (check.CreatedAt, check.Id, Poll: (Yakku.Domain.Entities.Poll?)null, Check: (Yakku.Domain.Entities.UserCheck?)check, Fun: (Yakku.Domain.Entities.UserFunCard?)null)))
                .Concat(funCards.Select(card => (card.CreatedAt, card.Id, Poll: (Yakku.Domain.Entities.Poll?)null, Check: (Yakku.Domain.Entities.UserCheck?)null, Fun: (Yakku.Domain.Entities.UserFunCard?)card)))
                .OrderByDescending(entry => entry.CreatedAt)
                .ThenByDescending(entry => entry.Id)
                .Take(take)
                .ToList();

            var hasMore = merged.Count > PollCursor.PageSize;
            var page = merged.Take(PollCursor.PageSize).ToList();
            var pollIds = page.Where(entry => entry.Poll is not null).Select(entry => entry.Id).ToArray();
            var checkIds = page.Where(entry => entry.Check is not null).Select(entry => entry.Id).ToArray();
            var pollCounts = await _pollRepository.GetVoteSummariesAsync(pollIds, cancellationToken);
            var checkCounts = await _checkRepository.GetVoteCountsAsync(checkIds, cancellationToken);
            var funIds = page.Where(entry => entry.Fun is not null).Select(entry => entry.Id).ToArray();
            var funCounts = await _funCardRepository.GetVoteCountsAsync(funIds, cancellationToken);
            var items = page
                .Select(entry => entry.Poll is { } poll
                    ? poll.ToUserPollResponse(pollCounts.GetValueOrDefault(poll.Id) ?? PollVoteCountSnapshot.Empty)
                    : entry.Fun is { } fun
                        ? fun.ToUserAskResponse(funCounts.GetValueOrDefault(fun.Id) ?? PollVoteCountSnapshot.Empty)
                        : entry.Check!.ToUserAskResponse(
                        checkCounts.GetValueOrDefault(entry.Check!.Id) ?? PollVoteCountSnapshot.Empty))
                .ToList();

            string? nextCursor = null;
            if (hasMore)
            {
                var last = page[^1];
                nextCursor = PollCursor.Encode(last.CreatedAt, last.Id);
            }

            return new UserPollsPage
            {
                Items = items,
                Meta = PaginationMeta.ForCursor(PollCursor.PageSize, nextCursor, hasMore)
            };
        }

        public async Task<UserPollsPage> GetAnsweredPollsAsync(
            Guid userId,
            string? cursor,
            CancellationToken cancellationToken = default)
        {
            var decoded = PollCursor.TryDecode(cursor);
            var take = PollCursor.PageSize + 1;
            var entries = await _pollRepository.GetAnsweredByUserAsync(
                userId,
                decoded?.CreatedAt,
                decoded?.Id,
                take,
                cancellationToken);

            var hasMore = entries.Count > PollCursor.PageSize;
            var page = entries.Take(PollCursor.PageSize).ToList();
            var counts = await _pollRepository.GetVoteSummariesAsync(
                page.Select(entry => entry.Poll.Id).ToArray(),
                cancellationToken);
            var items = page
                .Select(entry => entry.Poll.ToUserPollResponse(
                    counts.GetValueOrDefault(entry.Poll.Id) ?? PollVoteCountSnapshot.Empty))
                .ToList();

            string? nextCursor = null;
            if (hasMore)
            {
                var last = page[^1];
                nextCursor = PollCursor.Encode(last.VotedAt, last.Poll.Id);
            }

            return new UserPollsPage
            {
                Items = items,
                Meta = PaginationMeta.ForCursor(PollCursor.PageSize, nextCursor, hasMore)
            };
        }

        public async Task<UserPollDetailResponse> GetOwnedPollDetailsAsync(
            Guid userId,
            Guid pollId,
            CancellationToken cancellationToken = default)
        {
            var poll = await _pollRepository.GetByIdAndCreatorAsync(pollId, userId, cancellationToken);
            if (poll is null)
            {
                throw new AppException(
                    404,
                    ApiErrorCodes.NotFound,
                    "Poll not found");
            }

            var creatorVote = await _voteRepository.GetByUserAndPollAsync(
                userId,
                pollId,
                cancellationToken);
            var counts = await _pollRepository.GetVoteCountsAsync([poll.Id], cancellationToken);

            return poll.ToUserPollDetailResponse(
                creatorVote,
                counts.GetValueOrDefault(poll.Id) ?? PollVoteCountSnapshot.Empty);
        }
    }
}
