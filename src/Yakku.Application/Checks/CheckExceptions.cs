using Yakku.Application.Common.Exceptions;
using Yakku.Application.Common.Responses;

namespace Yakku.Application.Checks
{
    public static class CheckExceptions
    {
        public static AppException NotFound()
        {
            return new AppException(404, ApiErrorCodes.NotFound, "Check not found");
        }

        public static AppException AlreadyClosed()
        {
            return new AppException(409, ApiErrorCodes.Conflict, "Check is already closed.");
        }

        public static AppException NotEditable()
        {
            return new AppException(409, ApiErrorCodes.Conflict, "This card has been shared, so its answer can no longer be changed.");
        }

        public static AppException NotClosed()
        {
            return new AppException(409, ApiErrorCodes.Conflict, "Only a closed card can be reshared.");
        }

        public static AppException AlreadyUsed()
        {
            return new AppException(
                409,
                ApiErrorCodes.AlreadyUsed,
                "You have already used this check.");
        }
    }
}
