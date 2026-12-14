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
    [ApiController]
    [Authorize]
    [Route("api/v1/checks")]
    public class ChecksController : ControllerBase
    {
        private readonly ICheckService _checkService;
        private readonly IReasonService _reasonService;

        public ChecksController(ICheckService checkService, IReasonService reasonService)
        {
            _checkService = checkService;
            _reasonService = reasonService;
        }

        /// <summary>Active checks for the current week (Monday to Sunday), with the caller's used flag. Public.</summary>
        [AllowAnonymous]
        [HttpGet]
        [EndpointSummary("List Current Checks")]
        [EndpointDescription("Returns the active checks for the current week (Monday to Sunday), with a used flag for the caller. Public.")]
        [ProducesResponseType(typeof(ApiResponse<List<CheckResponse>>), StatusCodes.Status200OK)]
        public async Task<IActionResult> GetAll(CancellationToken cancellationToken)
        {
            var result = await _checkService.GetChecksAsync(CurrentUserId(), cancellationToken);
            return Ok(ApiResponse.Ok(result, "Checks retrieved successfully"));
        }

        /// <summary>
        /// Makes a live check (current or past week) into the caller's own shareable check, once per check.
        /// The body carries the caller's own answer: exactly one of checkOptionId or customAnswer, plus an optional reason.
        /// A bearer token is required.
        /// </summary>
        [HttpPost("make")]
        [EndpointSummary("Make a Check")]
        [EndpointDescription("Turns a live check into the caller's own shareable check, once per check. The card stays open for 24 hours (see expiresAt) unless the owner closes it sooner, and can be reshared after it closes. Requires sign-in.")]
        [ProducesResponseType(typeof(ApiResponse<UserCheckResponse>), StatusCodes.Status201Created)]
        [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status400BadRequest)]
        [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status401Unauthorized)]
        [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status404NotFound)]
        [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status409Conflict)]
        public async Task<IActionResult> Make(
            [FromBody] MakeCheckRequest request,
            CancellationToken cancellationToken)
        {
            var result = await _checkService.MakeAsync(User.GetRequiredUserId(), request, cancellationToken: cancellationToken);
            return StatusCode(StatusCodes.Status201Created, ApiResponse.Ok(result, "Check created successfully"));
        }

        /// <summary>The caller's made checks, kept separate from their polls (cursor page, newest first).</summary>
        [HttpGet("mine")]
        [EndpointSummary("List My Checks")]
        [EndpointDescription("Returns a cursor page of checks the signed-in user has made (summary fields). Pass cursor for the next page.")]
        [ProducesResponseType(typeof(ApiResponse<List<UserCheckResponse>>), StatusCodes.Status200OK)]
        public async Task<IActionResult> GetMine(
            [FromQuery] string? cursor,
            CancellationToken cancellationToken)
        {
            var result = await _checkService.GetMineAsync(User.GetRequiredUserId(), cursor, cancellationToken);
            return Ok(ApiResponse.Ok(result.Items, "Your checks retrieved successfully", result.Meta));
        }

        /// <summary>One made check the caller owns, with options and tallies when results are unlocked.</summary>
        [HttpGet("mine/{id:guid}")]
        [EndpointSummary("Get My Check")]
        [EndpointDescription("Returns one made check the signed-in user owns, including options and answer tallies when results are unlocked. The mine list is summary-only (empty options); use this for the results screen. Returns 404 when it does not exist or is not yours.")]
        [ProducesResponseType(typeof(ApiResponse<UserCheckResponse>), StatusCodes.Status200OK)]
        [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status401Unauthorized)]
        [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status404NotFound)]
        public async Task<IActionResult> GetMineById(Guid id, CancellationToken cancellationToken)
        {
            var result = await _checkService.GetMineByIdAsync(id, User.GetRequiredUserId(), cancellationToken);
            return Ok(ApiResponse.Ok(result, "Check retrieved successfully"));
        }

        /// <summary>Changes the owner's own answer while the card is still a draft.</summary>
        [HttpPut("mine/{id:guid}/answer")]
        [HttpPatch("mine/{id:guid}")]
        [HttpPatch("mine/{id:guid}/answer")]
        [EndpointSummary("Edit My Answer")]
        [EndpointDescription("Changes the signed-in owner's own answer (checkOptionId or customAnswer, plus an optional reason) while the card is still editable: draft. Once the owner has shared the card it becomes active and the answer is locked (409). Returns 404 when it does not exist or is not yours.")]
        [ProducesResponseType(typeof(ApiResponse<UserCheckResponse>), StatusCodes.Status200OK)]
        [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status400BadRequest)]
        [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status404NotFound)]
        [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status409Conflict)]
        public async Task<IActionResult> EditMyAnswer(Guid id, [FromBody] CastCheckVoteRequest request, CancellationToken cancellationToken)
        {
            var result = await _checkService.EditMyAnswerAsync(id, User.GetRequiredUserId(), request, cancellationToken);
            return Ok(ApiResponse.Ok(result, "Answer updated successfully"));
        }

        /// <summary>Opens one of the caller's closed made cards again.</summary>
        [HttpPost("mine/{id:guid}/reshare")]
        [EndpointSummary("Reshare My Card")]
        [EndpointDescription("Opens a closed made card the signed-in user owns again so it takes answers and can be shared once more. closedAt is cleared. The card gets a new expiry of its close time plus 24 hours (counted from now when its time already ran out). Returns 404 when it does not exist or is not yours, and 409 when it is not closed.")]
        [ProducesResponseType(typeof(ApiResponse<UserCheckResponse>), StatusCodes.Status200OK)]
        [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status401Unauthorized)]
        [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status404NotFound)]
        [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status409Conflict)]
        public async Task<IActionResult> ReshareMine(Guid id, CancellationToken cancellationToken)
        {
            var result = await _checkService.ReshareMineAsync(id, User.GetRequiredUserId(), cancellationToken);
            return Ok(ApiResponse.Ok(result, "Card reshared successfully"));
        }

        /// <summary>Closes one of the caller's made checks so it stops taking answers.</summary>
        [HttpPost("mine/{id:guid}/close")]
        [EndpointSummary("Close My Check")]
        [EndpointDescription("Closes a made check the signed-in user owns so it stops accepting answers. Existing answers are kept. Returns 404 when it does not exist or is not yours, and 409 when it is already closed.")]
        [ProducesResponseType(typeof(ApiResponse<UserCheckResponse>), StatusCodes.Status200OK)]
        [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status404NotFound)]
        [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status409Conflict)]
        public async Task<IActionResult> CloseMine(Guid id, CancellationToken cancellationToken)
        {
            var result = await _checkService.CloseMineAsync(id, User.GetRequiredUserId(), cancellationToken);
            return Ok(ApiResponse.Ok(result, "Check closed successfully"));
        }

        /// <summary>Permanently deletes one of the caller's made checks with its answers.</summary>
        [HttpDelete("mine/{id:guid}")]
        [EndpointSummary("Delete My Check")]
        [EndpointDescription("Permanently deletes a made check the signed-in user owns, together with its answers. Returns 404 when it does not exist or is not yours.")]
        [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status200OK)]
        [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status404NotFound)]
        public async Task<IActionResult> DeleteMine(Guid id, CancellationToken cancellationToken)
        {
            await _checkService.DeleteMineAsync(id, User.GetRequiredUserId(), cancellationToken);
            return Ok(ApiResponse.Ok<object?>(null, "Check deleted successfully"));
        }

        /// <summary>The reasons voters gave for one option of the caller's made check.</summary>
        [HttpGet("mine/{id:guid}/options/{optionId:guid}/reasons")]
        [EndpointSummary("List Reasons For A Check Option")]
        [EndpointDescription("Lists the reasons answerers gave for one option of a made check the signed-in user owns: registered users' reasons first, then guests', each group newest first. Anonymous: no author is returned. Empty until the results are unlocked. On the free plan only the option's top reason is readable: the others come back with isHidden true and empty text (hiddenCount says how many) until the card is bought or a paid plan is active. Data is { items, hiddenCount, blockedCount }: blockedCount is how many reasons an admin blocked after a report (their text is never sent), and a reason reported but not yet decided stays in items with reportStatus pending (or rejected once an admin dismissed it). Returns 404 when the check is not yours or the option is not on it.")]
        [ProducesResponseType(typeof(ApiResponse<ReasonListResponse>), StatusCodes.Status200OK)]
        [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status404NotFound)]
        public async Task<IActionResult> GetOptionReasons(Guid id, Guid optionId, CancellationToken cancellationToken)
        {
            var reasons = await _reasonService.GetCheckOptionReasonsAsync(
                id,
                User.GetRequiredUserId(),
                optionId,
                cancellationToken);

            return Ok(ApiResponse.Ok(reasons, "Reasons retrieved successfully"));
        }

        /// <summary>The custom answers voters wrote in on the caller's made check, with their reasons.</summary>
        [HttpGet("mine/{id:guid}/custom-answers")]
        [EndpointSummary("List Check Custom Answers")]
        [EndpointDescription("Lists the custom answers (\"their own options\") answerers wrote in on a made check the signed-in user owns: registered users' answers first, then guests', each group newest first, each with the reason the answerer gave, if any. Anonymous: no author is returned. The asker's own answer is never included. Empty until the results are unlocked. Data is { items, blockedCount }: blockedCount is how many reasons an admin blocked after a report (their text is never sent), and a reason reported but not yet decided stays in items with reportStatus pending (or rejected once an admin dismissed it). Returns 404 when the check is not yours.")]
        [ProducesResponseType(typeof(ApiResponse<CustomAnswerListResponse>), StatusCodes.Status200OK)]
        [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status404NotFound)]
        public async Task<IActionResult> GetCustomAnswers(Guid id, CancellationToken cancellationToken)
        {
            var answers = await _reasonService.GetCheckCustomAnswersAsync(id, User.GetRequiredUserId(), cancellationToken);
            return Ok(ApiResponse.Ok(answers, "Custom answers retrieved successfully"));
        }

        /// <summary>Reports a reason on the caller's made check as abuse: it is flagged until an admin decides.</summary>
        [HttpPost("mine/{id:guid}/reasons/{reasonId:guid}/report")]
        [EndpointSummary("Report A Check Reason")]
        [EndpointDescription("Reports a reason on a made check the signed-in user owns as abuse, whether it came from a user or a guest. The body must give a reason (free text the client chooses, up to 120 characters) saying why it is reported; the backend defines no list of reasons. The report is pending: the reason stays visible and counted, flagged as reported (reportStatus pending), until an admin decides. If an admin approves it the reason is removed and only counted in blockedCount; if an admin rejects it the reason stays and cannot be reported again. Reporting the same reason again changes nothing. Returns the report status and the reason counts (optionWhyCount, totalWhyCount). Returns 400 for a missing or too long reason, and 404 when the check is not yours or the reason does not exist (or was already blocked).")]
        [ProducesResponseType(typeof(ApiResponse<ReasonReportResponse>), StatusCodes.Status200OK)]
        [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status400BadRequest)]
        [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status404NotFound)]
        public async Task<IActionResult> ReportReason(
            Guid id,
            Guid reasonId,
            [FromBody] ReportReasonRequest? request,
            CancellationToken cancellationToken)
        {
            var result = await _reasonService.ReportCheckReasonAsync(id, User.GetRequiredUserId(), reasonId, request, cancellationToken);
            return Ok(ApiResponse.Ok(result, "Reason reported"));
        }

        /// <summary>The signed-in user's id, or null for anonymous callers on the public routes.</summary>
        private Guid? CurrentUserId()
        {
            return User.TryGetUserId(out var userId) ? userId : null;
        }
    }
}
