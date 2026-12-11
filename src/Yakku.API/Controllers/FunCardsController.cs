using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Yakku.API.Auth;
using Yakku.Application.Checks.DTOs;
using Yakku.Application.Checks.Interfaces;
using Yakku.Application.Common.Responses;
using Yakku.Application.Reasons.DTOs;
using Yakku.Application.Reasons.Interfaces;

namespace Yakku.API.Controllers
{
    /// <summary>"Just for fun" cards: a system-made list with no live or expiry date that users make their own.</summary>
    [ApiController]
    [Authorize]
    [Route("api/v1/fun-cards")]
    public class FunCardsController : ControllerBase
    {
        private readonly IFunCardService _service;
        private readonly IUserFunCardService _mine;
        private readonly IReasonService _reasons;

        public FunCardsController(IFunCardService service, IUserFunCardService mine, IReasonService reasons)
        {
            _service = service;
            _mine = mine;
            _reasons = reasons;
        }

        [AllowAnonymous]
        [HttpGet]
        [EndpointSummary("List Just For Fun Cards")]
        [EndpointDescription("Returns every active just-for-fun card, oldest first, with a used flag for the caller. These cards have no live or expiry date. Public.")]
        [ProducesResponseType(typeof(ApiResponse<List<FunCardResponse>>), StatusCodes.Status200OK)]
        public async Task<IActionResult> GetAll(CancellationToken cancellationToken)
        {
            Guid? userId = User.TryGetUserId(out var id) ? id : null;
            var result = await _service.ListAsync(userId, cancellationToken);
            return Ok(ApiResponse.Ok(result, "Cards retrieved successfully"));
        }

        [AllowAnonymous]
        [HttpGet("types")]
        [EndpointSummary("List Just For Fun Card Types")]
        [EndpointDescription("Returns every fun card type with a preview of its cards the caller has not made yet (at most 4 each) and totalCount, the number of such cards in all. Use the type list endpoint for the full list of one type. Public.")]
        [ProducesResponseType(typeof(ApiResponse<List<FunCardTypeResponse>>), StatusCodes.Status200OK)]
        public async Task<IActionResult> GetTypes(CancellationToken cancellationToken)
        {
            Guid? userId = User.TryGetUserId(out var id) ? id : null;
            var result = await _service.ListTypesAsync(userId, cancellationToken);
            return Ok(ApiResponse.Ok(result, "Card types retrieved successfully"));
        }

        [AllowAnonymous]
        [HttpGet("types/{typeId:guid}/cards")]
        [EndpointSummary("List All Cards Of A Fun Card Type")]
        [EndpointDescription("Returns every active card of one fun card type that the caller has not made yet (the see-all list). Public.")]
        [ProducesResponseType(typeof(ApiResponse<List<FunCardResponse>>), StatusCodes.Status200OK)]
        public async Task<IActionResult> GetTypeCards(Guid typeId, CancellationToken cancellationToken)
        {
            Guid? userId = User.TryGetUserId(out var id) ? id : null;
            var result = await _service.ListByTypeAsync(userId, typeId, cancellationToken);
            return Ok(ApiResponse.Ok(result, "Cards retrieved successfully"));
        }

        [HttpPost("make")]
        [EndpointSummary("Make a Just For Fun Card")]
        [EndpointDescription("Turns a just-for-fun card into the caller's own shareable card, once per card. The body carries the caller's own answer: exactly one of checkOptionId or customAnswer, plus an optional reason. The response is the same made-card shape as POST /checks/make. Requires sign-in.")]
        [ProducesResponseType(typeof(ApiResponse<UserCheckResponse>), StatusCodes.Status201Created)]
        [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status400BadRequest)]
        [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status401Unauthorized)]
        [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status404NotFound)]
        [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status409Conflict)]
        public async Task<IActionResult> Make([FromBody] MakeCheckRequest request, CancellationToken cancellationToken)
        {
            var result = await _service.MakeAsync(User.GetRequiredUserId(), request, cancellationToken);
            return StatusCode(StatusCodes.Status201Created, ApiResponse.Ok(result, "Card created successfully"));
        }

        [HttpGet("mine")]
        [EndpointSummary("List My Fun Cards")]
        [EndpointDescription("Cursor page of fun cards the signed-in user has made (summary fields), newest first.")]
        [ProducesResponseType(typeof(ApiResponse<List<UserCheckResponse>>), StatusCodes.Status200OK)]
        public async Task<IActionResult> GetMine([FromQuery] string? cursor, CancellationToken cancellationToken)
        {
            var result = await _mine.GetMineAsync(User.GetRequiredUserId(), cursor, cancellationToken);
            return Ok(ApiResponse.Ok(result.Items, "Your fun cards retrieved successfully", result.Meta));
        }

        [HttpGet("mine/{id:guid}")]
        [EndpointSummary("Get My Fun Card")]
        [EndpointDescription("One made fun card the signed-in user owns, with options and tallies when results are unlocked. 404 when it does not exist or is not yours.")]
        [ProducesResponseType(typeof(ApiResponse<UserCheckResponse>), StatusCodes.Status200OK)]
        [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status404NotFound)]
        public async Task<IActionResult> GetMineById(Guid id, CancellationToken cancellationToken)
        {
            var result = await _mine.GetMineByIdAsync(id, User.GetRequiredUserId(), cancellationToken);
            return Ok(ApiResponse.Ok(result, "Card retrieved successfully"));
        }

        [HttpPut("mine/{id:guid}/answer")]
        [HttpPatch("mine/{id:guid}")]
        [HttpPatch("mine/{id:guid}/answer")]
        [EndpointSummary("Edit My Fun Card Answer")]
        [EndpointDescription("Changes the owner's own answer while the card is still editable (draft). Once the owner has shared it the card is active and the answer is locked (409).")]
        [ProducesResponseType(typeof(ApiResponse<UserCheckResponse>), StatusCodes.Status200OK)]
        [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status404NotFound)]
        [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status409Conflict)]
        public async Task<IActionResult> EditMyAnswer(Guid id, [FromBody] CastCheckVoteRequest request, CancellationToken cancellationToken)
        {
            var result = await _mine.EditMyAnswerAsync(id, User.GetRequiredUserId(), request, cancellationToken);
            return Ok(ApiResponse.Ok(result, "Answer updated successfully"));
        }

        [HttpPost("mine/{id:guid}/reshare")]
        [EndpointSummary("Reshare My Fun Card")]
        [ProducesResponseType(typeof(ApiResponse<UserCheckResponse>), StatusCodes.Status200OK)]
        [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status409Conflict)]
        public async Task<IActionResult> ReshareMine(Guid id, CancellationToken cancellationToken)
        {
            var result = await _mine.ReshareMineAsync(id, User.GetRequiredUserId(), cancellationToken);
            return Ok(ApiResponse.Ok(result, "Card reshared successfully"));
        }

        [HttpPost("mine/{id:guid}/close")]
        [EndpointSummary("Close My Fun Card")]
        [ProducesResponseType(typeof(ApiResponse<UserCheckResponse>), StatusCodes.Status200OK)]
        [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status409Conflict)]
        public async Task<IActionResult> CloseMine(Guid id, CancellationToken cancellationToken)
        {
            var result = await _mine.CloseMineAsync(id, User.GetRequiredUserId(), cancellationToken);
            return Ok(ApiResponse.Ok(result, "Card closed successfully"));
        }

        [HttpDelete("mine/{id:guid}")]
        [EndpointSummary("Delete My Fun Card")]
        [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status200OK)]
        public async Task<IActionResult> DeleteMine(Guid id, CancellationToken cancellationToken)
        {
            await _mine.DeleteMineAsync(id, User.GetRequiredUserId(), cancellationToken);
            return Ok(ApiResponse.Ok<object?>(null, "Card deleted successfully"));
        }

        [HttpGet("mine/{id:guid}/options/{optionId:guid}/reasons")]
        [EndpointSummary("List Reasons For A Fun Card Option")]
        [EndpointDescription("Same as the check option reasons endpoint, for a made fun card the signed-in user owns. 404 when it is not yours or the option is not on it.")]
        [ProducesResponseType(typeof(ApiResponse<ReasonListResponse>), StatusCodes.Status200OK)]
        [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status404NotFound)]
        public async Task<IActionResult> GetOptionReasons(Guid id, Guid optionId, CancellationToken cancellationToken)
        {
            var reasons = await _reasons.GetFunCardOptionReasonsAsync(id, User.GetRequiredUserId(), optionId, cancellationToken);
            return Ok(ApiResponse.Ok(reasons, "Reasons retrieved successfully"));
        }

        [HttpGet("mine/{id:guid}/custom-answers")]
        [EndpointSummary("List Fun Card Custom Answers")]
        [EndpointDescription("Same as the check custom answers endpoint, for a made fun card the signed-in user owns.")]
        [ProducesResponseType(typeof(ApiResponse<CustomAnswerListResponse>), StatusCodes.Status200OK)]
        [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status404NotFound)]
        public async Task<IActionResult> GetCustomAnswers(Guid id, CancellationToken cancellationToken)
        {
            var answers = await _reasons.GetFunCardCustomAnswersAsync(id, User.GetRequiredUserId(), cancellationToken);
            return Ok(ApiResponse.Ok(answers, "Custom answers retrieved successfully"));
        }

        [HttpPost("mine/{id:guid}/reasons/{reasonId:guid}/report")]
        [EndpointSummary("Report A Fun Card Reason")]
        [EndpointDescription("Same as the check reason report endpoint, for a made fun card the signed-in user owns.")]
        [ProducesResponseType(typeof(ApiResponse<ReasonReportResponse>), StatusCodes.Status200OK)]
        [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status404NotFound)]
        public async Task<IActionResult> ReportReason(Guid id, Guid reasonId, [FromBody] ReportReasonRequest? request, CancellationToken cancellationToken)
        {
            var result = await _reasons.ReportFunCardReasonAsync(id, User.GetRequiredUserId(), reasonId, request, cancellationToken);
            return Ok(ApiResponse.Ok(result, "Reason reported"));
        }
    }
}
