using FluentValidation;
using Yakku.Application.CardShares.DTOs;
using Yakku.Application.CardShares.Interfaces;
using Yakku.Application.Caching;
using Yakku.Application.Common.Exceptions;
using Yakku.Application.Common.Responses;
using Yakku.Domain.Entities;
using Yakku.Domain.Enums;

namespace Yakku.Application.CardShares.Services
{
    public class CardShareService : ICardShareService
    {
        private readonly ICardShareRepository _repository;
        private readonly IValidator<TrackCardShareRequest> _validator;
        private readonly IResponseCache _cache;

        public CardShareService(ICardShareRepository repository, IValidator<TrackCardShareRequest> validator, IResponseCache? cache = null)
        {
            _repository = repository;
            _validator = validator;
            _cache = cache ?? new NullResponseCache();
        }

        public async Task ReportAsync(
            string shareCode,
            ReportCardRequest? request,
            CancellationToken cancellationToken = default)
        {
            var reason = request?.Reason?.Trim();
            if (string.IsNullOrEmpty(reason) || reason.Length > CardReport.MaxReasonLength)
            {
                throw new AppException(
                    400,
                    ApiErrorCodes.ValidationError,
                    $"Say why you are reporting this card, in up to {CardReport.MaxReasonLength} characters.",
                    "reason");
            }

            if (!await _repository.ReportAsync(shareCode.Trim(), reason, cancellationToken))
            {
                throw new AppException(404, ApiErrorCodes.NotFound, "Card not found.", "shareCode");
            }
        }

        public async Task<CardShareResponse> TrackAsync(
            Guid userId,
            TrackCardShareRequest request,
            CancellationToken cancellationToken = default)
        {
            await _validator.ValidateAndThrowAsync(request, cancellationToken);

            // Only the owner's shares count. A code that does not exist and someone else's card are the same 404,
            // so the endpoint tells nobody which codes are real.
            var shared = await _repository.IncrementAsync(
                userId,
                request.ShareCode!.Trim(),
                (CardShareRoute)request.ShareRoute!.Value,
                cancellationToken)
                ?? throw new AppException(404, ApiErrorCodes.NotFound, "Card not found.", "shareCode");

            // The first share may have activated the card (editable -> active), so the owner's cached views are stale.
            var keys = ResponseCacheKeys.AfterShareMutation(shared.ShareCode, userId)
                .Concat(ResponseCacheKeys.AfterAskListMutation(userId))
                .ToArray();
            await _cache.RemoveManyAsync(keys, cancellationToken);

            return ToResponse(shared);
        }

        private static CardShareResponse ToResponse(CardShare share) => new()
        {
            ShareCode = share.ShareCode,
            CardType = share.CardType.ToString().ToLowerInvariant(),
            Instagram = share.Instagram,
            Whatsapp = share.Whatsapp,
            Snapchat = share.Snapchat,
            Facebook = share.Facebook,
            UpdatedAt = share.UpdatedAt
        };
    }
}
