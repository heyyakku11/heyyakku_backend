using Microsoft.EntityFrameworkCore;
using Yakku.Application.Common;
using Yakku.Application.Reasons.DTOs;
using Yakku.Application.Reasons.Interfaces;
using Yakku.Domain.Entities;
using Yakku.Domain.Enums;

namespace Yakku.Infrastructure.Persistence.Repositories
{
    public class ReasonRepository : IReasonRepository
    {
        private readonly YakkuDbContext _context;

        public ReasonRepository(YakkuDbContext context)
        {
            _context = context;
        }

        public async Task<ReasonListResponse?> GetPollOptionReasonsAsync(
            Guid pollId,
            Guid ownerId,
            Guid optionId,
            CancellationToken cancellationToken = default)
        {
            var owned = await _context.Polls
                .AsNoTracking()
                .AnyAsync(poll => poll.Id == pollId && poll.CreatorId == ownerId, cancellationToken);
            if (!owned)
            {
                return null;
            }

            var onPoll = await _context.PollOptions
                .AsNoTracking()
                .AnyAsync(option => option.Id == optionId && option.PollId == pollId, cancellationToken);
            if (!onPoll)
            {
                return null;
            }

            // Like the counts, reasons only show once enough other people have answered.
            var otherVotes = await _context.PollVotes
                .AsNoTracking()
                .CountAsync(vote => vote.PollId == pollId && vote.VoterId != ownerId, cancellationToken);
            if (otherVotes < OperationalSettings.Results.MinVotesToReveal)
            {
                return new ReasonListResponse();
            }

            // A reason an admin blocked has no text left on its vote, so it drops out here and is only counted.
            var rows = await _context.PollVotes
                .AsNoTracking()
                .Where(vote => vote.PollId == pollId && vote.VoterId != ownerId && vote.PollOptionId == optionId && vote.Reason != null)
                .OrderByDescending(vote => vote.VoterRole == VoterRole.User)
                .ThenByDescending(vote => vote.CreatedAt)
                .ThenByDescending(vote => vote.Id)
                .Select(vote => new
                {
                    vote.Id,
                    Text = vote.Reason!,
                    vote.CreatedAt,
                    CanAskBack = vote.VoterRole == VoterRole.User,
                    Report = _context.ReasonReports
                        .Where(report => report.VoteId == vote.Id)
                        .Select(report => (ReasonReportStatus?)report.Status)
                        .FirstOrDefault()
                })
                .ToListAsync(cancellationToken);

            var lockState = await GetLockStateAsync(ownerId, ShareContentType.Poll, pollId, cancellationToken);
            return ToList(
                ToReasons(rows.Select(row => (row.Id, row.Text, row.CreatedAt, row.CanAskBack, row.Report)), lockState),
                await BlockedCountAsync(ShareContentType.Poll, pollId, optionId, cancellationToken));
        }

        public async Task<ReasonListResponse?> GetCheckOptionReasonsAsync(
            Guid userCheckId,
            Guid ownerId,
            Guid optionId,
            CancellationToken cancellationToken = default)
        {
            var owned = await _context.UserChecks
                .AsNoTracking()
                .Where(item => item.Id == userCheckId && item.UserId == ownerId)
                .Select(item => (Guid?)item.CheckId)
                .FirstOrDefaultAsync(cancellationToken);
            if (owned is null)
            {
                return null;
            }

            var onCheck = await _context.CheckOptions
                .AsNoTracking()
                .AnyAsync(option => option.Id == optionId && option.CheckId == owned.Value, cancellationToken);
            if (!onCheck)
            {
                return null;
            }

            var otherVotes = await _context.UserCheckVotes
                .AsNoTracking()
                .CountAsync(vote => vote.UserCheckId == userCheckId && vote.VoterId != ownerId, cancellationToken);
            if (otherVotes < OperationalSettings.Results.MinVotesToReveal)
            {
                return new ReasonListResponse();
            }

            var rows = await _context.UserCheckVotes
                .AsNoTracking()
                .Where(vote => vote.UserCheckId == userCheckId && vote.VoterId != ownerId && vote.CheckOptionId == optionId && vote.Reason != null)
                .OrderByDescending(vote => vote.VoterRole == VoterRole.User)
                .ThenByDescending(vote => vote.CreatedAt)
                .ThenByDescending(vote => vote.Id)
                .Select(vote => new
                {
                    vote.Id,
                    Text = vote.Reason!,
                    vote.CreatedAt,
                    CanAskBack = vote.VoterRole == VoterRole.User,
                    Report = _context.ReasonReports
                        .Where(report => report.VoteId == vote.Id)
                        .Select(report => (ReasonReportStatus?)report.Status)
                        .FirstOrDefault()
                })
                .ToListAsync(cancellationToken);

            var lockState = await GetLockStateAsync(ownerId, ShareContentType.Check, userCheckId, cancellationToken);
            return ToList(
                ToReasons(rows.Select(row => (row.Id, row.Text, row.CreatedAt, row.CanAskBack, row.Report)), lockState),
                await BlockedCountAsync(ShareContentType.Check, userCheckId, optionId, cancellationToken));
        }

        public async Task<CustomAnswerListResponse?> GetPollCustomAnswersAsync(
            Guid pollId,
            Guid ownerId,
            CancellationToken cancellationToken = default)
        {
            var owned = await _context.Polls
                .AsNoTracking()
                .AnyAsync(poll => poll.Id == pollId && poll.CreatorId == ownerId, cancellationToken);
            if (!owned)
            {
                return null;
            }

            var otherVotes = await _context.PollVotes
                .AsNoTracking()
                .CountAsync(vote => vote.PollId == pollId && vote.VoterId != ownerId, cancellationToken);
            if (otherVotes < OperationalSettings.Results.MinVotesToReveal)
            {
                return new CustomAnswerListResponse();
            }

            var rows = await _context.PollVotes
                .AsNoTracking()
                .Where(vote => vote.PollId == pollId && vote.VoterId != ownerId && vote.CustomAnswer != null)
                .OrderByDescending(vote => vote.VoterRole == VoterRole.User)
                .ThenByDescending(vote => vote.CreatedAt)
                .ThenByDescending(vote => vote.Id)
                .Select(vote => new CustomAnswerRow(
                    vote.Id,
                    vote.CustomAnswer!,
                    vote.Reason,
                    vote.CreatedAt,
                    vote.VoterRole == VoterRole.User,
                    _context.ReasonReports
                        .Where(report => report.VoteId == vote.Id)
                        .Select(report => (ReasonReportStatus?)report.Status)
                        .FirstOrDefault()))
                .ToListAsync(cancellationToken);

            var lockState = await GetLockStateAsync(ownerId, ShareContentType.Poll, pollId, cancellationToken);
            var items = ToCustomAnswers(rows, lockState);
            return new CustomAnswerListResponse
            {
                Items = items,
                HiddenCount = items.Count(item => item.IsHidden),
                BlockedCount = await BlockedCountAsync(ShareContentType.Poll, pollId, null, cancellationToken)
            };
        }

        public async Task<CustomAnswerListResponse?> GetCheckCustomAnswersAsync(
            Guid userCheckId,
            Guid ownerId,
            CancellationToken cancellationToken = default)
        {
            var owned = await _context.UserChecks
                .AsNoTracking()
                .AnyAsync(item => item.Id == userCheckId && item.UserId == ownerId, cancellationToken);
            if (!owned)
            {
                return null;
            }

            var otherVotes = await _context.UserCheckVotes
                .AsNoTracking()
                .CountAsync(vote => vote.UserCheckId == userCheckId && vote.VoterId != ownerId, cancellationToken);
            if (otherVotes < OperationalSettings.Results.MinVotesToReveal)
            {
                return new CustomAnswerListResponse();
            }

            var rows = await _context.UserCheckVotes
                .AsNoTracking()
                .Where(vote => vote.UserCheckId == userCheckId && vote.VoterId != ownerId && vote.CustomAnswer != null)
                .OrderByDescending(vote => vote.VoterRole == VoterRole.User)
                .ThenByDescending(vote => vote.CreatedAt)
                .ThenByDescending(vote => vote.Id)
                .Select(vote => new CustomAnswerRow(
                    vote.Id,
                    vote.CustomAnswer!,
                    vote.Reason,
                    vote.CreatedAt,
                    vote.VoterRole == VoterRole.User,
                    _context.ReasonReports
                        .Where(report => report.VoteId == vote.Id)
                        .Select(report => (ReasonReportStatus?)report.Status)
                        .FirstOrDefault()))
                .ToListAsync(cancellationToken);

            var lockState = await GetLockStateAsync(ownerId, ShareContentType.Check, userCheckId, cancellationToken);
            var items = ToCustomAnswers(rows, lockState);
            return new CustomAnswerListResponse
            {
                Items = items,
                HiddenCount = items.Count(item => item.IsHidden),
                BlockedCount = await BlockedCountAsync(ShareContentType.Check, userCheckId, null, cancellationToken)
            };
        }

        public async Task<ReasonReportResponse?> ReportPollReasonAsync(
            Guid pollId,
            Guid ownerId,
            Guid voteId,
            string reporterReason,
            bool block,
            CancellationToken cancellationToken = default)
        {
            var vote = await _context.PollVotes
                .AsNoTracking()
                .Where(item => item.Id == voteId && item.PollId == pollId && item.Poll.CreatorId == ownerId)
                .Select(item => new { item.PollOptionId, item.Reason, item.VoterId })
                .FirstOrDefaultAsync(cancellationToken);
            if (vote is null)
            {
                return null;
            }

            var report = await FindOrLogReportAsync(
                ownerId, ShareContentType.Poll, pollId, voteId, vote.PollOptionId, vote.Reason, reporterReason, cancellationToken);
            if (report is null)
            {
                return null;
            }

            if (block)
            {
                await BlockVoterAsync(ownerId, vote.VoterId, cancellationToken);
            }

            var reasonVotes = _context.PollVotes
                .AsNoTracking()
                .Where(item => item.PollId == pollId && item.VoterId != ownerId && item.Reason != null);
            return new ReasonReportResponse
            {
                ReasonId = voteId,
                OptionId = vote.PollOptionId,
                Status = StateOf(report.Status),
                OptionWhyCount = await reasonVotes.CountAsync(item => item.PollOptionId == vote.PollOptionId, cancellationToken),
                TotalWhyCount = await reasonVotes.CountAsync(cancellationToken)
            };
        }

        public async Task<ReasonReportResponse?> ReportCheckReasonAsync(
            Guid userCheckId,
            Guid ownerId,
            Guid voteId,
            string reporterReason,
            bool block,
            CancellationToken cancellationToken = default)
        {
            var vote = await _context.UserCheckVotes
                .AsNoTracking()
                .Where(item => item.Id == voteId && item.UserCheckId == userCheckId && item.UserCheck.UserId == ownerId)
                .Select(item => new { item.CheckOptionId, item.Reason, item.VoterId })
                .FirstOrDefaultAsync(cancellationToken);
            if (vote is null)
            {
                return null;
            }

            var report = await FindOrLogReportAsync(
                ownerId, ShareContentType.Check, userCheckId, voteId, vote.CheckOptionId, vote.Reason, reporterReason, cancellationToken);
            if (report is null)
            {
                return null;
            }

            if (block)
            {
                await BlockVoterAsync(ownerId, vote.VoterId, cancellationToken);
            }

            var reasonVotes = _context.UserCheckVotes
                .AsNoTracking()
                .Where(item => item.UserCheckId == userCheckId && item.VoterId != ownerId && item.Reason != null);
            return new ReasonReportResponse
            {
                ReasonId = voteId,
                OptionId = vote.CheckOptionId,
                Status = StateOf(report.Status),
                OptionWhyCount = await reasonVotes.CountAsync(item => item.CheckOptionId == vote.CheckOptionId, cancellationToken),
                TotalWhyCount = await reasonVotes.CountAsync(cancellationToken)
            };
        }




        public async Task<ReasonListResponse?> GetFunCardOptionReasonsAsync(
            Guid userFunCardId,
            Guid ownerId,
            Guid optionId,
            CancellationToken cancellationToken = default)
        {
            var owned = await _context.UserFunCards
                .AsNoTracking()
                .Where(item => item.Id == userFunCardId && item.UserId == ownerId)
                .Select(item => (Guid?)item.FunCardId)
                .FirstOrDefaultAsync(cancellationToken);
            if (owned is null)
            {
                return null;
            }

            var onCard = await _context.FunCardOptions
                .AsNoTracking()
                .AnyAsync(option => option.Id == optionId && option.FunCardId == owned.Value, cancellationToken);
            if (!onCard)
            {
                return null;
            }

            var otherVotes = await _context.UserFunCardVotes
                .AsNoTracking()
                .CountAsync(vote => vote.UserFunCardId == userFunCardId && vote.VoterId != ownerId, cancellationToken);
            if (otherVotes < OperationalSettings.Results.MinVotesToReveal)
            {
                return new ReasonListResponse();
            }

            var rows = await _context.UserFunCardVotes
                .AsNoTracking()
                .Where(vote => vote.UserFunCardId == userFunCardId && vote.VoterId != ownerId && vote.FunCardOptionId == optionId && vote.Reason != null)
                .OrderByDescending(vote => vote.VoterRole == VoterRole.User)
                .ThenByDescending(vote => vote.CreatedAt)
                .ThenByDescending(vote => vote.Id)
                .Select(vote => new
                {
                    vote.Id,
                    Text = vote.Reason!,
                    vote.CreatedAt,
                    CanAskBack = vote.VoterRole == VoterRole.User,
                    Report = _context.ReasonReports
                        .Where(report => report.VoteId == vote.Id)
                        .Select(report => (ReasonReportStatus?)report.Status)
                        .FirstOrDefault()
                })
                .ToListAsync(cancellationToken);

            var lockState = await GetLockStateAsync(ownerId, ShareContentType.FunCard, userFunCardId, cancellationToken);
            return ToList(
                ToReasons(rows.Select(row => (row.Id, row.Text, row.CreatedAt, row.CanAskBack, row.Report)), lockState),
                await BlockedCountAsync(ShareContentType.FunCard, userFunCardId, optionId, cancellationToken));
        }

        public async Task<CustomAnswerListResponse?> GetFunCardCustomAnswersAsync(
            Guid userFunCardId,
            Guid ownerId,
            CancellationToken cancellationToken = default)
        {
            var owned = await _context.UserFunCards
                .AsNoTracking()
                .AnyAsync(item => item.Id == userFunCardId && item.UserId == ownerId, cancellationToken);
            if (!owned)
            {
                return null;
            }

            var otherVotes = await _context.UserFunCardVotes
                .AsNoTracking()
                .CountAsync(vote => vote.UserFunCardId == userFunCardId && vote.VoterId != ownerId, cancellationToken);
            if (otherVotes < OperationalSettings.Results.MinVotesToReveal)
            {
                return new CustomAnswerListResponse();
            }

            var rows = await _context.UserFunCardVotes
                .AsNoTracking()
                .Where(vote => vote.UserFunCardId == userFunCardId && vote.VoterId != ownerId && vote.CustomAnswer != null)
                .OrderByDescending(vote => vote.VoterRole == VoterRole.User)
                .ThenByDescending(vote => vote.CreatedAt)
                .ThenByDescending(vote => vote.Id)
                .Select(vote => new CustomAnswerRow(
                    vote.Id,
                    vote.CustomAnswer!,
                    vote.Reason,
                    vote.CreatedAt,
                    vote.VoterRole == VoterRole.User,
                    _context.ReasonReports
                        .Where(report => report.VoteId == vote.Id)
                        .Select(report => (ReasonReportStatus?)report.Status)
                        .FirstOrDefault()))
                .ToListAsync(cancellationToken);

            var lockState = await GetLockStateAsync(ownerId, ShareContentType.FunCard, userFunCardId, cancellationToken);
            var items = ToCustomAnswers(rows, lockState);
            return new CustomAnswerListResponse
            {
                Items = items,
                HiddenCount = items.Count(item => item.IsHidden),
                BlockedCount = await BlockedCountAsync(ShareContentType.FunCard, userFunCardId, null, cancellationToken)
            };
        }

        public async Task<ReasonReportResponse?> ReportFunCardReasonAsync(
            Guid userFunCardId,
            Guid ownerId,
            Guid voteId,
            string reporterReason,
            bool block,
            CancellationToken cancellationToken = default)
        {
            var vote = await _context.UserFunCardVotes
                .AsNoTracking()
                .Where(item => item.Id == voteId && item.UserFunCardId == userFunCardId && item.UserFunCard.UserId == ownerId)
                .Select(item => new { item.FunCardOptionId, item.Reason, item.VoterId })
                .FirstOrDefaultAsync(cancellationToken);
            if (vote is null)
            {
                return null;
            }

            var report = await FindOrLogReportAsync(
                ownerId, ShareContentType.FunCard, userFunCardId, voteId, vote.FunCardOptionId, vote.Reason, reporterReason, cancellationToken);
            if (report is null)
            {
                return null;
            }

            if (block)
            {
                await BlockVoterAsync(ownerId, vote.VoterId, cancellationToken);
            }

            var reasonVotes = _context.UserFunCardVotes
                .AsNoTracking()
                .Where(item => item.UserFunCardId == userFunCardId && item.VoterId != ownerId && item.Reason != null);
            return new ReasonReportResponse
            {
                ReasonId = voteId,
                OptionId = vote.FunCardOptionId,
                Status = StateOf(report.Status),
                OptionWhyCount = await reasonVotes.CountAsync(item => item.FunCardOptionId == vote.FunCardOptionId, cancellationToken),
                TotalWhyCount = await reasonVotes.CountAsync(cancellationToken)
            };
        }

        /// <summary>
        /// The report for a vote, logging a pending one the first time. The reason stays on the vote: only an admin's
        /// approval removes it. Null when there is nothing to report (no reason text) or an admin already blocked it.
        /// </summary>
        private async Task<ReasonReport?> FindOrLogReportAsync(
            Guid ownerId,
            ShareContentType contentType,
            Guid contentId,
            Guid voteId,
            Guid? optionId,
            string? reasonText,
            string reporterReason,
            CancellationToken cancellationToken)
        {
            var existing = await _context.ReasonReports.FirstOrDefaultAsync(item => item.VoteId == voteId, cancellationToken);
            if (existing is not null)
            {
                // Reporting again is a no-op. A blocked reason is gone, so it is no longer found.
                return existing.Status == ReasonReportStatus.Approved ? null : existing;
            }

            if (string.IsNullOrWhiteSpace(reasonText))
            {
                return null;
            }

            var report = ReasonReport.Create(ownerId, contentType, contentId, voteId, optionId, reasonText, reporterReason);
            _context.ReasonReports.Add(report);
            await _context.SaveChangesAsync(cancellationToken);
            return report;
        }

        /// <summary>Blocks whoever cast the vote, once. The owner's own vote is never blocked.</summary>
        private async Task BlockVoterAsync(Guid ownerId, Guid voterId, CancellationToken cancellationToken)
        {
            if (voterId == ownerId
                || await _context.UserBlocks.AnyAsync(
                    item => item.BlockerUserId == ownerId && item.BlockedUserId == voterId,
                    cancellationToken))
            {
                return;
            }

            _context.UserBlocks.Add(UserBlock.Create(ownerId, voterId, null, DateTime.UtcNow));
            await _context.SaveChangesAsync(cancellationToken);
        }

        /// <summary>Reasons an admin blocked for one option, or for the custom answers when <paramref name="optionId"/> is null.</summary>
        private Task<int> BlockedCountAsync(
            ShareContentType contentType,
            Guid contentId,
            Guid? optionId,
            CancellationToken cancellationToken)
        {
            return _context.ReasonReports
                .AsNoTracking()
                .CountAsync(
                    report => report.ContentType == contentType
                        && report.ContentId == contentId
                        && report.OptionId == optionId
                        && report.Status == ReasonReportStatus.Approved,
                    cancellationToken);
        }

        /// <summary>What decides whether asking back on a reason needs an unlock.</summary>
        private sealed record LockState(
            bool CardOpen,
            bool FreeAskAvailable,
            HashSet<Guid> ConversationVoteIds,
            bool Revealed);

        /// <summary>
        /// The card is open when it was unlocked on its own, unlocked through a plan that is still running, or the
        /// owner's active plan has no ticket limit (asking back unlocks it). Otherwise only a reason that already has
        /// a conversation, or the readable top reason while the owner still has their one free ask back (per user,
        /// not per card), can be asked back.
        /// </summary>
        private async Task<LockState> GetLockStateAsync(
            Guid ownerId,
            ShareContentType contentType,
            Guid contentId,
            CancellationToken cancellationToken)
        {
            var now = DateTime.UtcNow;
            var unlockSource = await _context.CardUnlocks
                .AsNoTracking()
                .Where(item => item.OwnerUserId == ownerId && item.ContentType == contentType && item.ContentId == contentId)
                .Select(item => (CardUnlockSource?)item.Source)
                .FirstOrDefaultAsync(cancellationToken);
            var plan = await _context.UserPlans
                .AsNoTracking()
                .Where(userPlan => userPlan.UserId == ownerId)
                .Select(userPlan => new { userPlan.PlanCode, userPlan.PlanExpiresAt, userPlan.Plan.UnlockTickets })
                .FirstOrDefaultAsync(cancellationToken);
            var planActive = plan is not null
                && plan.PlanCode != Plan.FreeCode
                && (plan.PlanExpiresAt == null || plan.PlanExpiresAt > now);

            var open = unlockSource == CardUnlockSource.Purchase
                || (unlockSource == CardUnlockSource.Plan && planActive)
                || (planActive && plan!.UnlockTickets == null);

            var voteIds = await _context.AskBackConversations
                .AsNoTracking()
                .Where(item => item.ContentType == contentType && item.ContentId == contentId)
                .Select(item => item.VoteId)
                .ToListAsync(cancellationToken);

            // Reading every reason needs this card unlocked, whatever plan the owner is on. Same rule as
            // CardAccess.ReasonsRevealed: a plan that has ended hides them again (only the free top reason stays).
            var revealed = unlockSource == CardUnlockSource.Purchase
                || (unlockSource == CardUnlockSource.Plan && planActive);
            var freeAskAvailable = await _context.Users
                .AsNoTracking()
                .AnyAsync(user => user.Id == ownerId && user.FreeAskConsumedAt == null, cancellationToken);

            return new LockState(open, freeAskAvailable, voteIds.ToHashSet(), revealed);
        }

        private static bool IsLocked(bool canAskBack, bool isTop, Guid voteId, LockState state)
        {
            if (!canAskBack || state.CardOpen || state.ConversationVoteIds.Contains(voteId))
            {
                return false;
            }

            return !(isTop && state.FreeAskAvailable);
        }

        /// <summary>
        /// Rows come registered users first, then guests, each group newest first, so the first registered user's
        /// reason is the option's top reason. When the card is
        /// not revealed, only that top reason (or, when every reason is a guest's, the newest one) keeps its text;
        /// the others are hidden: their text is not sent at all.
        /// </summary>
        private static List<ReasonResponse> ToReasons(
            IEnumerable<(Guid Id, string Text, DateTime CreatedAt, bool CanAskBack, ReasonReportStatus? Report)> rows,
            LockState state)
        {
            var list = rows.ToList();
            Guid? freeId = null;
            foreach (var row in list)
            {
                if (row.CanAskBack)
                {
                    freeId = row.Id;
                    break;
                }
            }

            if (freeId is null && list.Count > 0)
            {
                freeId = list[0].Id;
            }

            var items = new List<ReasonResponse>();
            var topSeen = false;
            foreach (var row in list)
            {
                var isTop = row.CanAskBack && !topSeen;
                topSeen |= row.CanAskBack;
                var hidden = !state.Revealed && row.Id != freeId;
                items.Add(new ReasonResponse
                {
                    Id = row.Id,
                    Text = hidden ? string.Empty : row.Text,
                    CreatedAt = row.CreatedAt,
                    CanAskBack = row.CanAskBack,
                    AskBackLocked = IsLocked(row.CanAskBack, isTop, row.Id, state),
                    IsHidden = hidden,
                    ReportStatus = StateOf(row.Report)
                });
            }

            return items;
        }

        private static ReasonListResponse ToList(List<ReasonResponse> items, int blockedCount)
        {
            return new ReasonListResponse
            {
                Items = items,
                HiddenCount = items.Count(item => item.IsHidden),
                BlockedCount = blockedCount
            };
        }

        /// <summary>
        /// Rows come registered users first, then guests, each group newest first. When the card is not revealed, only one custom answer keeps its text and reason:
        /// the first registered user's answer that has a reason, else the first registered user's, else the newest.
        /// The others are hidden: neither the answer nor the reason is sent.
        /// </summary>
        private static List<CustomAnswerResponse> ToCustomAnswers(List<CustomAnswerRow> rows, LockState state)
        {
            var free = rows.FirstOrDefault(row => row.CanAskBack && row.Reason is not null)
                ?? rows.FirstOrDefault(row => row.CanAskBack)
                ?? rows.FirstOrDefault();

            return rows
                .Select(row => ToCustomAnswer(
                    row,
                    state,
                    hidden: !state.Revealed && !ReferenceEquals(row, free),
                    isFree: ReferenceEquals(row, free)))
                .ToList();
        }

        /// <param name="isFree">
        /// The one custom answer left open on the free plan. Only it, and only with a reason to ask about, can use the
        /// user's free ask back.
        /// </param>
        private static CustomAnswerResponse ToCustomAnswer(CustomAnswerRow row, LockState state, bool hidden, bool isFree)
        {
            return new CustomAnswerResponse
            {
                Id = row.Id,
                Answer = hidden ? string.Empty : row.Answer,
                Reason = hidden ? null : row.Reason,
                CreatedAt = row.CreatedAt,
                CanAskBack = row.CanAskBack,
                AskBackLocked = IsLocked(row.CanAskBack, isFree && row.Reason is not null, row.Id, state),
                IsHidden = hidden,
                ReasonReportStatus = row.Reason is null ? ReasonReportState.None : StateOf(row.Report)
            };
        }

        private sealed record CustomAnswerRow(
            Guid Id,
            string Answer,
            string? Reason,
            DateTime CreatedAt,
            bool CanAskBack,
            ReasonReportStatus? Report);

        private static string StateOf(ReasonReportStatus? status)
        {
            return status switch
            {
                ReasonReportStatus.Pending => ReasonReportState.Pending,
                ReasonReportStatus.Rejected => ReasonReportState.Rejected,
                _ => ReasonReportState.None
            };
        }

        private static string StateOf(ReasonReportStatus status)
        {
            return StateOf((ReasonReportStatus?)status);
        }
    }
}
