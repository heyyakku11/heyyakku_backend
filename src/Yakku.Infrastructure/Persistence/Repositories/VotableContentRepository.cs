using Microsoft.EntityFrameworkCore;
using Npgsql;
using Yakku.Application.Common.Exceptions;
using Yakku.Application.Common.Responses;
using Yakku.Application.Polls;
using Yakku.Application.Sharing;
using Yakku.Application.Sharing.Interfaces;
using Yakku.Application.Votes;
using Yakku.Domain.Entities;
using Yakku.Domain.Enums;

namespace Yakku.Infrastructure.Persistence.Repositories
{
    public class VotableContentRepository : IVotableContentRepository
    {
        private const string OneVotePerPollConstraint = "IX_poll_votes_poll_id_voter_id";
        private const string OneVotePerCheckConstraint = "IX_user_check_votes_user_check_id_voter_id";
        private const string OneVotePerFunCardConstraint = "IX_user_fun_card_votes_user_fun_card_id_voter_id";

        private readonly YakkuDbContext _context;

        public VotableContentRepository(YakkuDbContext context)
        {
            _context = context;
        }

        public async Task<VotableContent?> FindByShareCodeAsync(
            string shareCode,
            CancellationToken cancellationToken = default)
        {
            var entry = await _context.ShareCodes
                .AsNoTracking()
                .FirstOrDefaultAsync(item => item.Code == shareCode, cancellationToken);
            if (entry is null)
            {
                return null;
            }

            // Personality card codes live in the same registry but are opened through the personality card endpoints.
            return entry.ContentType switch
            {
                ShareContentType.Poll => await LoadPollAsync(entry.PollId!.Value, cancellationToken),
                ShareContentType.Check => await LoadCheckAsync(entry.UserCheckId!.Value, cancellationToken),
                ShareContentType.FunCard => await LoadFunCardAsync(entry.UserFunCardId!.Value, cancellationToken),
                _ => null
            };
        }

        public async Task<PollVoteCountSnapshot> GetTallyAsync(
            VotableContent content,
            CancellationToken cancellationToken = default)
        {
            var ownerId = content.OwnerId;
            List<PollVoteCountRow> rows;
            if (content.IsPoll)
            {
                var id = content.ContentId;
                rows = await _context.PollVotes
                    .AsNoTracking()
                    // The asker's own answer is never part of the tally.
                    .Where(vote => vote.PollId == id && vote.VoterId != ownerId)
                    .GroupBy(vote => vote.PollOptionId)
                    .Select(group => new PollVoteCountRow(
                        id,
                        group.Key,
                        group.Count(),
                        group.Count(vote => vote.Reason != null),
                        group.Count()))
                    .ToListAsync(cancellationToken);
            }
            else if (content.ContentType == ShareContentType.FunCard)
            {
                var id = content.ContentId;
                rows = await _context.UserFunCardVotes
                    .AsNoTracking()
                    .Where(vote => vote.UserFunCardId == id && vote.VoterId != ownerId)
                    .GroupBy(vote => vote.FunCardOptionId)
                    .Select(group => new PollVoteCountRow(
                        id,
                        group.Key,
                        group.Count(),
                        group.Count(vote => vote.Reason != null),
                        group.Count()))
                    .ToListAsync(cancellationToken);
            }
            else
            {
                var id = content.ContentId;
                rows = await _context.UserCheckVotes
                    .AsNoTracking()
                    .Where(vote => vote.UserCheckId == id && vote.VoterId != ownerId)
                    .GroupBy(vote => vote.CheckOptionId)
                    .Select(group => new PollVoteCountRow(
                        id,
                        group.Key,
                        group.Count(),
                        group.Count(vote => vote.Reason != null),
                        group.Count()))
                    .ToListAsync(cancellationToken);
            }

            return PollVoteCountSnapshot.Combine(rows).GetValueOrDefault(content.ContentId)
                   ?? PollVoteCountSnapshot.Empty;
        }

        public async Task<MyVote?> GetVoteAsync(
            VotableContent content,
            VoterIdentity voter,
            CancellationToken cancellationToken = default)
        {
            // Matches the unique index, which is on (content, voter id): user and guest ids never collide.
            if (content.IsPoll)
            {
                return await _context.PollVotes
                    .AsNoTracking()
                    .Where(vote => vote.PollId == content.ContentId && vote.VoterId == voter.Id)
                    .Select(vote => new MyVote(vote.PollOptionId, vote.CustomAnswer, vote.Reason, vote.CreatedAt))
                    .FirstOrDefaultAsync(cancellationToken);
            }

            if (content.ContentType == ShareContentType.FunCard)            {                return await _context.UserFunCardVotes                    .AsNoTracking()                    .Where(vote => vote.UserFunCardId == content.ContentId && vote.VoterId == voter.Id)                    .Select(vote => new MyVote(vote.FunCardOptionId, vote.CustomAnswer, vote.Reason, vote.CreatedAt))                    .FirstOrDefaultAsync(cancellationToken);            }
            return await _context.UserCheckVotes
                .AsNoTracking()
                .Where(vote => vote.UserCheckId == content.ContentId && vote.VoterId == voter.Id)
                .Select(vote => new MyVote(vote.CheckOptionId, vote.CustomAnswer, vote.Reason, vote.CreatedAt))
                .FirstOrDefaultAsync(cancellationToken);
        }

        public async Task<VoteReceipt> AddVoteAsync(
            VotableContent content,
            VoterIdentity voter,
            NewVote vote,
            Func<VoteReceipt, CancellationToken, Task>? afterAdded = null,
            CancellationToken cancellationToken = default)
        {
            await using var transaction = await _context.Database.BeginTransactionAsync(cancellationToken);
            try
            {
                var receipt = content.IsPoll
                    ? await AddPollVoteAsync(content, voter, vote, cancellationToken)
                    : content.ContentType == ShareContentType.FunCard
                        ? await AddFunCardVoteAsync(content, voter, vote, cancellationToken)
                        : await AddCheckVoteAsync(content, voter, vote, cancellationToken);

                await _context.SaveChangesAsync(cancellationToken);
                if (afterAdded is not null)
                {
                    await afterAdded(receipt, cancellationToken);
                }

                await transaction.CommitAsync(cancellationToken);
                return receipt;
            }
            catch (DbUpdateException exception) when (
                IsUniqueViolation(exception, OneVotePerPollConstraint)
                || IsUniqueViolation(exception, OneVotePerCheckConstraint)
                || IsUniqueViolation(exception, OneVotePerFunCardConstraint))
            {
                await transaction.RollbackAsync(cancellationToken);
                _context.ChangeTracker.Clear();
                throw VoteExceptions.AlreadyVoted();
            }
            catch
            {
                await transaction.RollbackAsync(cancellationToken);
                _context.ChangeTracker.Clear();
                throw;
            }
        }

        private async Task<VoteReceipt> AddPollVoteAsync(
            VotableContent content,
            VoterIdentity voter,
            NewVote vote,
            CancellationToken cancellationToken)
        {
            var pollId = content.ContentId;

            // FOR SHARE blocks a concurrent close/delete (which update the row) until this vote commits, and makes
            // this vote wait for one that is already in flight, so the state read next is the committed one.
            await _context.Database.ExecuteSqlInterpolatedAsync(
                $"SELECT 1 FROM polls WHERE id = {pollId} FOR SHARE",
                cancellationToken);

            var state = await _context.Polls
                .AsNoTracking()
                .Where(poll => poll.Id == pollId)
                .Select(poll => new { poll.Status, poll.ExpiresAt })
                .FirstOrDefaultAsync(cancellationToken);

            if (state is null)
            {
                throw new AppException(404, ApiErrorCodes.NotFound, "Content not found");
            }

            if (state.Status != CardStatus.Active)
            {
                throw new AppException(400, ApiErrorCodes.ValidationError, "This poll is not accepting votes.");
            }

            if (state.ExpiresAt is not null && state.ExpiresAt <= DateTime.UtcNow)
            {
                throw new AppException(400, ApiErrorCodes.ValidationError, "This poll has expired.");
            }

            var entity = vote.OptionId is Guid optionId
                ? PollVote.ForOption(voter.Id, pollId, optionId, vote.Reason, voter.Role)
                : PollVote.ForCustomAnswer(voter.Id, pollId, vote.CustomAnswer!, vote.Reason, voter.Role);
            _context.PollVotes.Add(entity);
            return new VoteReceipt(entity.Id, entity.CreatedAt);
        }

        private async Task<VoteReceipt> AddCheckVoteAsync(
            VotableContent content,
            VoterIdentity voter,
            NewVote vote,
            CancellationToken cancellationToken)
        {
            var userCheckId = content.ContentId;
            var checkId = content.Check!.CheckId;

            // Owners close a made check by updating its row; lock it so a vote cannot slip in after.
            await _context.Database.ExecuteSqlInterpolatedAsync(
                $"SELECT 1 FROM user_checks WHERE id = {userCheckId} FOR SHARE",
                cancellationToken);
            var state = await _context.UserChecks
                .AsNoTracking()
                .Where(userCheck => userCheck.Id == userCheckId)
                .Select(userCheck => new { userCheck.ClosedAt, userCheck.ExpiresAt, userCheck.Status })
                .FirstOrDefaultAsync(cancellationToken);
            // Closed by the owner, or its time (24 hours for a made card) has run out.
            if (state is not null && (state.Status != CardStatus.Active || state.ClosedAt is not null || (state.ExpiresAt is not null && state.ExpiresAt <= DateTime.UtcNow)))
            {
                throw new AppException(400, ApiErrorCodes.ValidationError, "This check is not accepting votes.");
            }

            // Admins deactivate a check by updating its row; lock it so a vote cannot slip in after.
            await _context.Database.ExecuteSqlInterpolatedAsync(
                $"SELECT 1 FROM checks WHERE id = {checkId} FOR SHARE",
                cancellationToken);

            var active = await _context.Checks
                .AsNoTracking()
                .Where(check => check.Id == checkId)
                .Select(check => (bool?)check.IsActive)
                .FirstOrDefaultAsync(cancellationToken);

            if (active is null)
            {
                throw new AppException(404, ApiErrorCodes.NotFound, "Content not found");
            }

            if (active == false)
            {
                throw new AppException(400, ApiErrorCodes.ValidationError, "This check is not accepting votes.");
            }

            var entity = vote.OptionId is Guid optionId
                ? UserCheckVote.ForOption(userCheckId, checkId, optionId, voter.Id, vote.Reason, voter.Role)
                : UserCheckVote.ForCustomAnswer(userCheckId, checkId, vote.CustomAnswer!, voter.Id, vote.Reason, voter.Role);
            _context.UserCheckVotes.Add(entity);
            return new VoteReceipt(entity.Id, entity.CreatedAt);
        }

        private async Task<VotableContent?> LoadPollAsync(Guid pollId, CancellationToken cancellationToken)
        {
            var poll = await _context.Polls
                .AsNoTracking()
                .Include(item => item.Options)
                .Include(item => item.Media)
                .FirstOrDefaultAsync(item => item.Id == pollId, cancellationToken);
            if (poll is null)
            {
                return null;
            }

            return new VotableContent
            {
                ContentType = ShareContentType.Poll,
                ContentId = poll.Id,
                ShareCode = poll.ShareCode,
                OwnerId = poll.CreatorId,
                Question = poll.Question,
                Status = poll.Status.ToString().ToUpperInvariant(),
                IsOpen = poll.Status == CardStatus.Active,
                PubliclyReadable = poll.Status ==CardStatus.Active,
                ExpiresAt = poll.ExpiresAt,
                CreatedAt = poll.CreatedAt,
                Options = poll.Options  
                    .OrderBy(option => option.SortOrder)
                    .Select(option => new VotableOption(option.Id, option.Text, option.SortOrder))
                    .ToList(),
                Poll = new VotablePollDetails(poll.ContentType.ToString().ToUpperInvariant(), poll.Media)
            };
        }

        private async Task<VotableContent?> LoadCheckAsync(Guid userCheckId, CancellationToken cancellationToken)
        {
            var item = await _context.UserChecks
                .AsNoTracking()
                .Include(userCheck => userCheck.Check)
                .ThenInclude(check => check.Options)
                .FirstOrDefaultAsync(userCheck => userCheck.Id == userCheckId, cancellationToken);
            if (item is null)
            {
                return null;
            }

            return new VotableContent
            {
                ContentType = ShareContentType.Check,
                ContentId = item.Id,
                ShareCode = item.ShareCode,
                OwnerId = item.UserId,
                Question = item.Check.Question,
                Status = item.Status == CardStatus.Active ? (item.IsClosed ? "CLOSED" : item.Check.IsActive ? "ACTIVE" : "INACTIVE") : item.Status.ToString().ToUpperInvariant(),
                IsOpen = item.Check.IsActive && item.Status == CardStatus.Active && !item.IsClosed,
                ExpiresAt = item.ExpiresAt,
                PubliclyReadable = !item.IsEditable,
                CreatedAt = item.CreatedAt,
                Options = item.Check.Options
                    .OrderBy(option => option.SortOrder)
                    .Select(option => new VotableOption(option.Id, option.Text, option.SortOrder))
                    .ToList(),
                Check = new VotableCheckDetails(
                    item.Check.Id,
                    item.Check.Title,
                    item.Check.CardTheme != null ? item.Check.CardTheme.BackgroundColor : "#FFFFFF",
                    Yakku.Application.Checks.Themes.CheckThemeMapper.ToResponse(item.Check))
            };
        }

        private async Task<VoteReceipt> AddFunCardVoteAsync(
            VotableContent content,
            VoterIdentity voter,
            NewVote vote,
            CancellationToken cancellationToken)
        {
            var userFunCardId = content.ContentId;
            var funCardId = content.Check!.CheckId;

            // Owners close a made check by updating its row; lock it so a vote cannot slip in after.
            await _context.Database.ExecuteSqlInterpolatedAsync(
                $"SELECT 1 FROM user_fun_cards WHERE id = {userFunCardId} FOR SHARE",
                cancellationToken);
            var state = await _context.UserFunCards
                .AsNoTracking()
                .Where(userFunCard => userFunCard.Id == userFunCardId)
                .Select(userFunCard => new { userFunCard.ClosedAt, userFunCard.ExpiresAt, userFunCard.Status })
                .FirstOrDefaultAsync(cancellationToken);
            // Closed by the owner, or its time (24 hours for a made card) has run out.
            if (state is not null && (state.Status != CardStatus.Active || state.ClosedAt is not null || (state.ExpiresAt is not null && state.ExpiresAt <= DateTime.UtcNow)))
            {
                throw new AppException(400, ApiErrorCodes.ValidationError, "This card is not accepting votes.");
            }

            // Admins deactivate a fun card by updating its row; lock it so a vote cannot slip in after.
            await _context.Database.ExecuteSqlInterpolatedAsync(
                $"SELECT 1 FROM fun_cards WHERE id = {funCardId} FOR SHARE",
                cancellationToken);

            var active = await _context.FunCards
                .AsNoTracking()
                .Where(funCard => funCard.Id == funCardId)
                .Select(funCard => (bool?)funCard.IsActive)
                .FirstOrDefaultAsync(cancellationToken);

            if (active is null)
            {
                throw new AppException(404, ApiErrorCodes.NotFound, "Content not found");
            }

            if (active == false)
            {
                throw new AppException(400, ApiErrorCodes.ValidationError, "This card is not accepting votes.");
            }

            var entity = vote.OptionId is Guid optionId
                ? UserFunCardVote.ForOption(userFunCardId, funCardId, optionId, voter.Id, vote.Reason, voter.Role)
                : UserFunCardVote.ForCustomAnswer(userFunCardId, funCardId, vote.CustomAnswer!, voter.Id, vote.Reason, voter.Role);
            _context.UserFunCardVotes.Add(entity);
            return new VoteReceipt(entity.Id, entity.CreatedAt);
        }

        private async Task<VotableContent?> LoadFunCardAsync(Guid userFunCardId, CancellationToken cancellationToken)
        {
            var item = await _context.UserFunCards
                .AsNoTracking()
                .Include(userFunCard => userFunCard.FunCard)
                .ThenInclude(check => check.Options)
                .FirstOrDefaultAsync(userFunCard => userFunCard.Id == userFunCardId, cancellationToken);
            if (item is null)
            {
                return null;
            }

            return new VotableContent
            {
                ContentType = ShareContentType.FunCard,
                ContentId = item.Id,
                ShareCode = item.ShareCode,
                OwnerId = item.UserId,
                Question = item.FunCard.Question,
                Status = item.Status == CardStatus.Active ? (item.IsClosed ? "CLOSED" : item.FunCard.IsActive ? "ACTIVE" : "INACTIVE") : item.Status.ToString().ToUpperInvariant(),
                IsOpen = item.FunCard.IsActive && item.Status == CardStatus.Active && !item.IsClosed,
                ExpiresAt = item.ExpiresAt,
                PubliclyReadable = item.Status != CardStatus.Draft,
                CreatedAt = item.CreatedAt,
                Options = item.FunCard.Options
                    .OrderBy(option => option.SortOrder)
                    .Select(option => new VotableOption(option.Id, option.Text, option.SortOrder))
                    .ToList(),
                Check = new VotableCheckDetails(
                    item.FunCard.Id,
                    item.FunCard.Title,
                    item.FunCard.CardTheme != null ? item.FunCard.CardTheme.BackgroundColor : "#FFFFFF",
                    Yakku.Application.Checks.Themes.CheckThemeMapper.ToResponse(item.FunCard))
            };
        }

        private static bool IsUniqueViolation(DbUpdateException exception, string constraintName)
        {
            return exception.InnerException is PostgresException postgres &&
                   postgres.SqlState == PostgresErrorCodes.UniqueViolation &&
                   string.Equals(postgres.ConstraintName, constraintName, StringComparison.Ordinal);
        }
    }
}
