using FluentValidation;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Yakku.API.Auth;
using Yakku.API.Middleware;
using Yakku.Application.Common.Exceptions;
using Yakku.Application.Common.Responses;
using Yakku.Application.Polls.DTOs;
using Yakku.Application.Polls.Interfaces;
using Yakku.Application.Reasons.DTOs;
using Yakku.Application.Reasons.Interfaces;
using Yakku.Application.Users.DTOs;
using Yakku.Application.Users.Interfaces;

namespace Yakku.API.Controllers
{
    /// <summary>
    /// Everything a signed-in user does with their polls: create, list (asked, answered, saved), open, close,
    /// delete and save. Voting and public share links live under <c>/api/v1/votes</c> and <c>/api/v1/shares</c>.
    /// </summary>
    [ApiController]
    [Authorize]
    [Route("api/v1/polls")]
    public class PollsController : ControllerBase
    {
        private readonly IPollService _pollService;
        private readonly IUserService _userService;
        private readonly IReasonService _reasonService;

        public PollsController(
            IPollService pollService,
            IUserService userService,
            IReasonService reasonService)
        {
            _reasonService = reasonService;
            _pollService = pollService;
            _userService = userService;
        }

        [HttpPost]
        [EndpointSummary("Create Poll")]
        [EndpointDescription("Creates an active poll owned by the signed-in user. Send a question, 2 to 3 options and a content type (question, image, video or audio). Image, video and audio polls require a completed media upload (mediaUploadSessionId). The response includes the poll's shareCode for the universal share link. Returns 201. Send an optional Idempotency-Key header (1 to 128 chars: letters, digits and . _ - : /; use a new unique value per create attempt and reuse it when retrying): repeating the same key with the same body returns the original poll (also 201) without creating another, and reusing the key with a different body returns 409.")]
        [ProducesResponseType(typeof(ApiResponse<PollResponse>), StatusCodes.Status201Created)]
        [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status400BadRequest)]
        [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status401Unauthorized)]
        [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status409Conflict)]
        public async Task<IActionResult> Create(
            [FromBody] CreatePollRequest request,
            [FromHeader(Name = "Idempotency-Key")] string? idempotencyKey,
            CancellationToken cancellationToken)
        {
            try
            {
                var result = await _pollService.CreateAsync(
                    request,
                    User.GetRequiredUserId(),
                    idempotencyKey,
                    cancellationToken);
                return StatusCode(
                    StatusCodes.Status201Created,
                    ApiResponse.Ok(result, "Poll created successfully"));
            }
            catch (ValidationException ex)
            {
                return ApiExceptionResults.From(HttpContext, ex);
            }
            catch (AppException ex)
            {
                return ApiExceptionResults.From(HttpContext, ex);
            }
        }

        [HttpGet("asked")]
        [EndpointSummary("List My Asks")]
        [EndpointDescription("Lists everything the signed-in user made, polls and checks together, newest first. Each item has a kind (poll or check); for a check, pollId is the made-check id and check carries its title and colour. Uses cursor pagination: pass the cursor from the previous response's meta to get the next page.")]
        [ProducesResponseType(typeof(ApiResponse<List<UserPollResponse>>), StatusCodes.Status200OK)]
        [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status401Unauthorized)]
        public async Task<IActionResult> GetAsked(
            [FromQuery] string? cursor,
            CancellationToken cancellationToken)
        {
            var result = await _userService.GetAskedPollsAsync(
                User.GetRequiredUserId(),
                cursor,
                cancellationToken);

            return Ok(ApiResponse.Ok(result.Items, "Polls retrieved successfully", result.Meta));
        }

        [HttpGet("answered")]
        [EndpointSummary("List Polls I Answered")]
        [EndpointDescription("Lists the polls the signed-in user has answered, most recently answered first. Uses cursor pagination: pass the cursor from the previous response's meta to get the next page.")]
        [ProducesResponseType(typeof(ApiResponse<List<UserPollResponse>>), StatusCodes.Status200OK)]
        [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status401Unauthorized)]
        public async Task<IActionResult> GetAnswered(
            [FromQuery] string? cursor,
            CancellationToken cancellationToken)
        {
            var result = await _userService.GetAnsweredPollsAsync(
                User.GetRequiredUserId(),
                cursor,
                cancellationToken);

            return Ok(ApiResponse.Ok(result.Items, "Polls retrieved successfully", result.Meta));
        }

        [HttpGet("{id:guid}")]
        [EndpointSummary("Get My Poll")]
        [EndpointDescription("Returns the details and results of a poll the signed-in user owns, including how their own answer compares with the crowd. Returns 404 when the poll does not exist or belongs to someone else. Other people open a poll through its share link: GET /api/v1/shares/{shareCode}.")]
        [ProducesResponseType(typeof(ApiResponse<UserPollDetailResponse>), StatusCodes.Status200OK)]
        [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status401Unauthorized)]
        [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status404NotFound)]
        public async Task<IActionResult> GetById(Guid id, CancellationToken cancellationToken)
        {
            var poll = await _userService.GetOwnedPollDetailsAsync(
                User.GetRequiredUserId(),
                id,
                cancellationToken);

            return Ok(ApiResponse.Ok(poll, "Poll retrieved successfully"));
        }

        [HttpPatch("{id:guid}")]
        [EndpointSummary("Edit Poll")]
        [EndpointDescription("Edits a poll the signed-in user owns while it has not been shared yet (status draft). Any of question, options (2 to 3), expiresAt and mediaUploadSessionId may be sent; omitted fields keep their value, and mediaUploadSessionId null removes the media. Once the owner shares the poll it becomes active and can no longer be edited (409). Returns 404 when the poll does not exist or is not yours.")]
        [ProducesResponseType(typeof(ApiResponse<PollResponse>), StatusCodes.Status200OK)]
        [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status400BadRequest)]
        [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status401Unauthorized)]
        [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status404NotFound)]
        [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status409Conflict)]
        public async Task<IActionResult> Edit(Guid id, [FromBody] UpdatePollRequest request, CancellationToken cancellationToken)
        {
            try
            {
                var poll = await _pollService.UpdateAsync(id, request, User.GetRequiredUserId(), cancellationToken);
                return Ok(ApiResponse.Ok(poll, "Poll updated successfully"));
            }
            catch (ValidationException ex)
            {
                return ApiExceptionResults.From(HttpContext, ex);
            }
            catch (AppException ex)
            {
                return ApiExceptionResults.From(HttpContext, ex);
            }
        }

        [HttpPatch("{id:guid}/my-answer")]
        [EndpointSummary("Edit My Answer On My Poll")]
        [EndpointDescription("Sets or changes the owner's own answer to their poll (exactly one of pollOptionId or customAnswer, plus an optional reason) while the poll has not been shared yet. After the owner shares it the poll is active and the answer is locked (409). Returns 404 when the poll does not exist or is not yours.")]
        [ProducesResponseType(typeof(ApiResponse<PollResponse>), StatusCodes.Status200OK)]
        [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status400BadRequest)]
        [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status404NotFound)]
        [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status409Conflict)]
        public async Task<IActionResult> EditMyAnswer(Guid id, [FromBody] Yakku.Application.Votes.DTOs.CastVoteRequest request, CancellationToken cancellationToken)
        {
            try
            {
                var poll = await _pollService.EditMyAnswerAsync(id, User.GetRequiredUserId(), request, cancellationToken);
                return Ok(ApiResponse.Ok(poll, "Answer updated successfully"));
            }
            catch (ValidationException ex)
            {
                return ApiExceptionResults.From(HttpContext, ex);
            }
            catch (AppException ex)
            {
                return ApiExceptionResults.From(HttpContext, ex);
            }
        }

        [HttpPost("{id:guid}/close")]
        [EndpointSummary("Close Poll")]
        [EndpointDescription("Closes a poll the signed-in user owns so it stops accepting answers. Existing answers are kept and results stay available. Returns 404 when the poll does not exist or is not yours, and 409 when it cannot be closed (for example it is not active).")]
        [ProducesResponseType(typeof(ApiResponse<PollResponse>), StatusCodes.Status200OK)]
        [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status401Unauthorized)]
        [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status404NotFound)]
        [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status409Conflict)]
        public async Task<IActionResult> Close(Guid id, CancellationToken cancellationToken)
        {
            var poll = await _pollService.ClosePollAsync(
                id,
                User.GetRequiredUserId(),
                cancellationToken);

            return Ok(ApiResponse.Ok(poll, "Poll closed successfully"));
        }

        [HttpPost("{id:guid}/reshare")]
        [EndpointSummary("Reshare Closed Poll")]
        [EndpointDescription("Opens a closed poll the signed-in user owns again. Its status goes back to active, closedAt is cleared, and the expiry becomes the close time plus 24 hours (counted from now when the poll only ran out of time). The same share link works. Only the owner can do this, and only for a closed poll. Returns 404 when the poll does not exist or is not yours, and 409 when it is not closed.")]
        [ProducesResponseType(typeof(ApiResponse<PollResponse>), StatusCodes.Status200OK)]
        [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status401Unauthorized)]
        [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status404NotFound)]
        [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status409Conflict)]
        public async Task<IActionResult> Reshare(Guid id, CancellationToken cancellationToken)
        {
            var poll = await _pollService.ResharePollAsync(
                id,
                User.GetRequiredUserId(),
                cancellationToken);

            return Ok(ApiResponse.Ok(poll, "Poll reshared successfully"));
        }

        [HttpDelete("{id:guid}")]
        [EndpointSummary("Delete Poll")]
        [EndpointDescription("Permanently deletes a poll the signed-in user owns, together with its options, answers and uploaded media. The poll can be in any state (draft, active, closed or expired). Returns 404 when the poll does not exist or is not yours.")]
        [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status200OK)]
        [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status401Unauthorized)]
        [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status404NotFound)]
        [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status409Conflict)]
        public async Task<IActionResult> Delete(Guid id, CancellationToken cancellationToken)
        {
            await _pollService.DeletePollAsync(
                id,
                User.GetRequiredUserId(),
                cancellationToken);

            return Ok(ApiResponse.Ok<object?>(null, "Poll deleted successfully"));
        }

        [HttpGet("{id:guid}/options/{optionId:guid}/reasons")]
        [EndpointSummary("List Reasons For An Option")]
        [EndpointDescription("Lists the reasons answerers gave for one option of a poll the signed-in user owns: registered users' reasons first, then guests', each group newest first. Anonymous: no author is returned. Empty until the results are unlocked. On the free plan only the option's top reason is readable: the others come back with isHidden true and empty text (hiddenCount says how many) until the card is bought or a paid plan is active. Data is { items, hiddenCount, blockedCount }: blockedCount is how many reasons an admin blocked after a report (their text is never sent), and a reason reported but not yet decided stays in items with reportStatus pending (or rejected once an admin dismissed it). Returns 404 when the poll is not yours or the option is not on it.")]
        [ProducesResponseType(typeof(ApiResponse<ReasonListResponse>), StatusCodes.Status200OK)]
        [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status404NotFound)]
        public async Task<IActionResult> GetOptionReasons(Guid id, Guid optionId, CancellationToken cancellationToken)
        {
            var reasons = await _reasonService.GetPollOptionReasonsAsync(
                id,
                User.GetRequiredUserId(),
                optionId,
                cancellationToken);

            return Ok(ApiResponse.Ok(reasons, "Reasons retrieved successfully"));
        }

        [HttpGet("{id:guid}/custom-answers")]
        [EndpointSummary("List Custom Answers")]
        [EndpointDescription("Lists the custom answers (\"their own options\") answerers wrote in on a poll the signed-in user owns: registered users' answers first, then guests', each group newest first, each with the reason the answerer gave, if any. Anonymous: no author is returned. The asker's own answer is never included. Empty until the results are unlocked. Data is { items, blockedCount }: blockedCount is how many reasons an admin blocked after a report (their text is never sent), and a reason reported but not yet decided stays in items with reportStatus pending (or rejected once an admin dismissed it). Returns 404 when the poll is not yours.")]
        [ProducesResponseType(typeof(ApiResponse<CustomAnswerListResponse>), StatusCodes.Status200OK)]
        [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status404NotFound)]
        public async Task<IActionResult> GetCustomAnswers(Guid id, CancellationToken cancellationToken)
        {
            var answers = await _reasonService.GetPollCustomAnswersAsync(id, User.GetRequiredUserId(), cancellationToken);
            return Ok(ApiResponse.Ok(answers, "Custom answers retrieved successfully"));
        }

        [HttpPost("{id:guid}/reasons/{reasonId:guid}/report")]
        [EndpointSummary("Report A Reason")]
        [EndpointDescription("Reports a reason on a poll the signed-in user owns as abuse, whether it came from a user or a guest. The body must give a reason (free text the client chooses, up to 120 characters) saying why it is reported; the backend defines no list of reasons. The report is pending: the reason stays visible and counted, flagged as reported (reportStatus pending), until an admin decides. If an admin approves it the reason is removed and only counted in blockedCount; if an admin rejects it the reason stays and cannot be reported again. Reporting the same reason again changes nothing. Returns the report status and the reason counts (optionWhyCount, totalWhyCount). Returns 400 for a missing or too long reason, and 404 when the poll is not yours or the reason does not exist (or was already blocked).")]
        [ProducesResponseType(typeof(ApiResponse<ReasonReportResponse>), StatusCodes.Status200OK)]
        [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status400BadRequest)]
        [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status404NotFound)]
        public async Task<IActionResult> ReportReason(
            Guid id,
            Guid reasonId,
            [FromBody] ReportReasonRequest? request,
            CancellationToken cancellationToken)
        {
            var result = await _reasonService.ReportPollReasonAsync(id, User.GetRequiredUserId(), reasonId, request, cancellationToken);
            return Ok(ApiResponse.Ok(result, "Reason reported"));
        }
    }
}
