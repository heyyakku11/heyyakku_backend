using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Yakku.API.Auth;
using Yakku.Application.CardShares.DTOs;
using Yakku.Application.CardShares.Interfaces;
using Yakku.Application.Common.Responses;

namespace Yakku.API.Controllers
{
    /// <summary>
    /// Tracks how often a user shares their own cards, and through which app. The universal share links
    /// (<c>api/v1/shares</c>) are anonymous; recording a share is not.
    /// </summary>
    [ApiController]
    [Authorize]
    [Route("api/v1/card-shares")]
    public class CardSharesController : ControllerBase
    {
        private readonly ICardShareService _service;

        public CardSharesController(ICardShareService service)
        {
            _service = service;
        }

        [HttpPost("track")]
        [EnableRateLimiting("card-share-write")]
        [EndpointSummary("Track Card Share")]
        [EndpointDescription("Records that the signed-in user shared one of their own cards (a poll, a check or their personality card) once. Send shareCode (from the card's response) and shareRoute: 0 instagram, 1 whatsapp, 2 snapchat, 3 facebook, 4 copy link. Adds 1 to that app's counter (copy link has none), makes a card that was not shared yet live, and returns the card's counters. Returns 400 for a missing or invalid shareCode or shareRoute, 401 without a Bearer JWT, 404 when the code does not exist or the card belongs to someone else.")]
        [ProducesResponseType(typeof(ApiResponse<CardShareResponse>), StatusCodes.Status200OK)]
        [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status400BadRequest)]
        [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status401Unauthorized)]
        [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status404NotFound)]
        public async Task<IActionResult> Track([FromBody] TrackCardShareRequest request, CancellationToken cancellationToken)
        {
            var result = await _service.TrackAsync(User.GetRequiredUserId(), request, cancellationToken);
            return Ok(ApiResponse.Ok(result, "Share recorded successfully"));
        }
    }
}
