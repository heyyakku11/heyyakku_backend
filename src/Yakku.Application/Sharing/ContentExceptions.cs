using Yakku.Application.Common.Exceptions;
using Yakku.Application.Common.Responses;

namespace Yakku.Application.Sharing
{
    public static class ContentExceptions
    {
        /// <summary>A share code or card id that points at nothing this caller may see.</summary>
        public static AppException NotFound() =>
            new(404, ApiErrorCodes.NotFound, "This content doesn't exist or is no longer available.");
    }
}
