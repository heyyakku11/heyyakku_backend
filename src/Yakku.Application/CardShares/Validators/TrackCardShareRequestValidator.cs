using FluentValidation;
using Yakku.Application.CardShares.DTOs;
using Yakku.Domain.Entities;
using Yakku.Domain.Enums;

namespace Yakku.Application.CardShares.Validators
{
    public class TrackCardShareRequestValidator : AbstractValidator<TrackCardShareRequest>
    {
        public TrackCardShareRequestValidator()
        {
            RuleFor(x => x.ShareCode)
                .Must(value => !string.IsNullOrWhiteSpace(value))
                .WithMessage("Share code is required.")
                .Must(value => value is null || value.Trim().Length <= ShareCodeGenerator.MaxLength)
                .WithMessage("Share code is not valid.");

            RuleFor(x => x.ShareRoute)
                .Must(value => value is { } route && Enum.IsDefined(typeof(CardShareRoute), route))
                .WithMessage("Share route must be 0 (instagram), 1 (whatsapp), 2 (snapchat), 3 (facebook) or 4 (copy link).");
        }
    }
}
