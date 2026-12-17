using Yakku.Application.Common.Exceptions;
using Yakku.Application.Common.Responses;

namespace Yakku.Application.Personality
{
    public static class PersonalityExceptions
    {
        public static AppException CardNotFound() =>
            new(404, ApiErrorCodes.NotFound, "Personality card not found");

        public static AppException InvalidTraits() =>
            new(400, ApiErrorCodes.ValidationError, "One or more traits are invalid or no longer available.", "traitIds");

        public static AppException SelfAssessmentAlreadySubmitted() =>
            new(409, ApiErrorCodes.Conflict, "You have already submitted your self-assessment.");

        public static AppException CannotVoteOnOwnCard() =>
            new(403, ApiErrorCodes.Forbidden, "You cannot answer your own personality card.");

        public static AppException AlreadyVoted() =>
            new(409, ApiErrorCodes.AlreadyVoted, "You have already answered this personality card.");

        public static AppException NotCollectingVotes() =>
            new(409, ApiErrorCodes.Conflict, "This personality card is not accepting answers.");

        public static AppException ResultsNotAvailable() =>
            new(409, ApiErrorCodes.Conflict, "Results are available once the card has received all its answers.");

        public static AppException CommunitySharingChoiceRequired() =>
            new(400, ApiErrorCodes.ValidationError, "Say whether to share your card in the community.", "shareToCommunity");

        public static AppException CommunitySharingNotAvailable() =>
            new(409, ApiErrorCodes.Conflict, "You can choose to share your card in the community once it has received all its answers.");

        public static AppException OnlyOwnerCanSeeResults() =>
            new(403, ApiErrorCodes.Forbidden, "Only the card owner can see the results.");
    }
}
