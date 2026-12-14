using Yakku.Application.Common.Exceptions;
using Yakku.API.Middleware;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Yakku.API.Media;
using Yakku.Application.CardShares.DTOs;
using Yakku.Application.CardShares.Interfaces;
using Yakku.Application.Common.Responses;
using Yakku.Application.Sharing.DTOs;
using Yakku.Application.Sharing.Interfaces;

namespace Yakku.API.Controllers
{
    /// <summary>
    /// Universal share links. A share code resolves to a poll or a made check; both come back in one shape.
    /// </summary>
    [AllowAnonymous]
    [ApiController]
    [Route("api/v1/shares")]
    public class SharesController : ControllerBase
    {
        private readonly ISharedContentService _sharedContent;
        private readonly MediaCallerResolver _callerResolver;

        private readonly ICardShareService _cardShares;

        public SharesController(
            ISharedContentService sharedContent,
            MediaCallerResolver callerResolver,
            ICardShareService cardShares)
        {
            _cardShares = cardShares;
            _sharedContent = sharedContent;
            _callerResolver = callerResolver;
        }

        [HttpGet("{shareCode}/result")]
        [EndpointSummary("Get Shared Result")]
        [EndpointDescription("The shareable result of a card, for the result link. Percentages only (no counts, names or reasons). Options are sent only once the card has ended with enough answers (resultsAvailable); while it is live, isLive is true and the link should send people to answer instead. Works for closed and expired cards. Anonymous.")]
        [ProducesResponseType(typeof(ApiResponse<SharedResultResponse>), StatusCodes.Status200OK)]
        [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status404NotFound)]
        public async Task<IActionResult> GetResult(string shareCode, CancellationToken cancellationToken)
        {
            try
            {
                var result = await _sharedContent.GetResultAsync(shareCode, cancellationToken);
                return Ok(ApiResponse.Ok(result, "Result retrieved successfully"));
            }
            catch (AppException ex)
            {
                return ApiExceptionResults.From(HttpContext, ex);
            }
        }

        [HttpPost("{shareCode}/report")]
        [EnableRateLimiting("card-share-write")]
        [EndpointSummary("Report Shared Card")]
        [EndpointDescription("Reports a poll, check or fun card for moderation. The body must give a reason (up to 120 characters). Anonymous. Returns 400 for a missing or too long reason, and 404 when the code does not exist or is a personality card.")]
        [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status200OK)]
        [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status400BadRequest)]
        [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status404NotFound)]
        public async Task<IActionResult> Report(
            string shareCode,
            [FromBody] ReportCardRequest? request,
            CancellationToken cancellationToken)
        {
            await _cardShares.ReportAsync(shareCode, request, cancellationToken);
            return Ok(ApiResponse.Ok<object?>(null, "Report sent"));
        }

        [HttpGet("{shareCode}")]
        [EndpointSummary("Get Shared Content")]
        [EndpointDescription("Resolves a share code to a poll or a check (contentType POLL or CHECK). Returns the question, options, the caller's answering state and the permitted statistics. Anonymous callers are allowed; send a Bearer JWT or an X-Guest-Token to get hasVoted/myVote. Counts and percentages are included only when resultsVisible is true.")]
        [ProducesResponseType(typeof(ApiResponse<SharedContentResponse>), StatusCodes.Status200OK)]
        [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status404NotFound)]
        public async Task<IActionResult> Get(string shareCode, CancellationToken cancellationToken)
        {
            try
            {
                var viewer = await _callerResolver.TryResolveVoterAsync(HttpContext, cancellationToken);
                var result = await _sharedContent.GetAsync(shareCode, viewer, cancellationToken);
                return Ok(ApiResponse.Ok(result, "Content retrieved successfully"));
            }
            catch (AppException ex)
            {
                return ApiExceptionResults.From(HttpContext, ex);
            }
        }
    }
}
