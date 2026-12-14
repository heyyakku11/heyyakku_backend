using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Yakku.API.Auth;
using Yakku.Application.Common.Responses;
using Yakku.Application.Personality.DTOs;
using Yakku.Application.Personality.Interfaces;

namespace Yakku.API.Controllers
{
    [ApiController]
    [Authorize]
    [Route("api/v1")]
    public class PersonalityController : ControllerBase
    {
        private readonly IPersonalityService _service;
        private readonly Yakku.API.Media.MediaCallerResolver _callerResolver;

        public PersonalityController(IPersonalityService service, Yakku.API.Media.MediaCallerResolver callerResolver)
        {
            _service = service;
            _callerResolver = callerResolver;
        }

        [AllowAnonymous]
        [HttpGet("personality/traits")]
        [EndpointSummary("List Personality Traits")]
        [EndpointDescription("Returns the active predefined personality traits, in display order. Public: no sign-in needed.")]
        [ProducesResponseType(typeof(ApiResponse<List<PersonalityTraitResponse>>), StatusCodes.Status200OK)]
        public async Task<IActionResult> GetTraits(CancellationToken cancellationToken)
        {
            var result = await _service.GetTraitsAsync(cancellationToken);
            return Ok(ApiResponse.Ok(result, "Personality traits retrieved successfully"));
        }

        [ServiceFilter(typeof(LiveSessionFilter))]
        [HttpGet("personality-cards/me")]
        [EndpointSummary("Get My Personality Card")]
        [EndpointDescription("Returns the signed-in user's card: status, self-selected traits, answer progress and completion time.")]
        [ProducesResponseType(typeof(ApiResponse<PersonalityCardResponse>), StatusCodes.Status200OK)]
        public async Task<IActionResult> GetMine(CancellationToken cancellationToken)
        {
            var result = await _service.GetMyCardAsync(User.GetRequiredUserId(), cancellationToken);
            return Ok(ApiResponse.Ok(result, "Personality card retrieved successfully"));
        }

        [ServiceFilter(typeof(LiveSessionFilter))]
        [HttpPost("personality-cards/me/self-assessment")]
        [EndpointSummary("Submit Self-Assessment")]
        [EndpointDescription("Picks exactly 3 distinct active traits to describe yourself. Allowed once, while the card is a draft; the card then starts collecting answers. Returns only the share code and the new status; read the picks with GET /personality-cards/me.")]
        [ProducesResponseType(typeof(ApiResponse<PersonalitySelfAssessmentResponse>), StatusCodes.Status200OK)]
        [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status400BadRequest)]
        [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status409Conflict)]
        public async Task<IActionResult> SubmitSelfAssessment(
            [FromBody] SubmitTraitsRequest request,
            CancellationToken cancellationToken)
        {
            var result = await _service.SubmitSelfAssessmentAsync(User.GetRequiredUserId(), request, cancellationToken);
            return Ok(ApiResponse.Ok(result, "Self-assessment submitted successfully"));
        }

        [ServiceFilter(typeof(LiveSessionFilter))]
        [HttpPut("personality-cards/me/community-sharing")]
        [EndpointSummary("Share Personality Card In Community")]
        [EndpointDescription("Turns sharing your card in the community on or off. On by default, and only changeable once the card is completed (409 before that). What is shared is the final result: the traits the crowd picked most, not your own guess. Returns the saved choice and those final traits.")]
        [ProducesResponseType(typeof(ApiResponse<PersonalityCommunitySharingResponse>), StatusCodes.Status200OK)]
        [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status400BadRequest)]
        [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status409Conflict)]
        public async Task<IActionResult> SetCommunitySharing(
            [FromBody] UpdateCommunitySharingRequest? request,
            CancellationToken cancellationToken)
        {
            var result = await _service.SetCommunitySharingAsync(User.GetRequiredUserId(), request, cancellationToken);
            return Ok(ApiResponse.Ok(result, "Community sharing updated successfully"));
        }

        [AllowAnonymous]
        [HttpGet("personality-cards/{shareCode}")]
        [EndpointSummary("Get A Shared Personality Card")]
        [EndpointDescription("Opens a card by its share code, as an answerer sees it. Open to signed-in users and guests (send a Bearer JWT or an X-Guest-Token); an anonymous caller sees the card but has not answered. Cards still in draft are not found. The owner's own picks and any answerer details are never included.")]
        [ProducesResponseType(typeof(ApiResponse<SharedPersonalityCardResponse>), StatusCodes.Status200OK)]
        [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status404NotFound)]
        public async Task<IActionResult> GetShared(string shareCode, CancellationToken cancellationToken)
        {
            var viewer = await _callerResolver.TryResolveVoterAsync(HttpContext, cancellationToken);
            var result = await _service.GetSharedCardAsync(shareCode, viewer, cancellationToken);
            return Ok(ApiResponse.Ok(result, "Personality card retrieved successfully"));
        }

        [AllowAnonymous]
        [HttpPost("personality-cards/{shareCode}/votes")]
        [EndpointSummary("Answer A Personality Card")]
        [EndpointDescription("Picks exactly 3 distinct active traits that describe the card's owner. Signed-in users and guests (X-Guest-Token) can answer. One answer per answerer per card, never on your own card, and only while the card is collecting answers. The answer that reaches the threshold completes the card.")]
        [ProducesResponseType(typeof(ApiResponse<PersonalityVoteResponse>), StatusCodes.Status201Created)]
        [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status400BadRequest)]
        [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status403Forbidden)]
        [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status404NotFound)]
        [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status409Conflict)]
        public async Task<IActionResult> Vote(
            string shareCode,
            [FromBody] SubmitTraitsRequest request,
            CancellationToken cancellationToken)
        {
            var voter = await _callerResolver.ResolveVoterAsync(HttpContext, cancellationToken);
            var result = await _service.VoteAsync(shareCode, voter, request, cancellationToken);
            return StatusCode(StatusCodes.Status201Created, ApiResponse.Ok(result, "Answer submitted successfully"));
        }

        [ServiceFilter(typeof(LiveSessionFilter))]
        [HttpGet("personality-cards/{shareCode}/results")]
        [EndpointSummary("Get Personality Results")]
        [EndpointDescription("You vs the crowd: your 3 traits, the crowd's top 3, and what they share. Owner only, and only once the card is completed (409 before that). No answerer is ever identified.")]
        [ProducesResponseType(typeof(ApiResponse<PersonalityResultsResponse>), StatusCodes.Status200OK)]
        [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status403Forbidden)]
        [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status404NotFound)]
        [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status409Conflict)]
        public async Task<IActionResult> GetResults(string shareCode, CancellationToken cancellationToken)
        {
            var result = await _service.GetResultsAsync(shareCode, User.GetRequiredUserId(), cancellationToken);
            return Ok(ApiResponse.Ok(result, "Personality results retrieved successfully"));
        }
    }
}
