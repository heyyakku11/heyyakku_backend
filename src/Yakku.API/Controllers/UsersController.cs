using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Yakku.API.Auth;
using Yakku.Application.Common.Responses;
using Yakku.Application.Streaks.DTOs;
using Yakku.Application.Streaks.Interfaces;
using Yakku.Application.Users.DTOs;
using Yakku.Application.Users.Interfaces;

namespace Yakku.API.Controllers
{
    [Authorize]
    [ApiController]
    [Route("api/v1/users")]
    public class UsersController : ControllerBase
    {
        private readonly IUserService _userService;
        private readonly IAccountDeletionService _accountDeletionService;
        private readonly IStreakService _streakService;
        private readonly IAnonymousNameService _anonymousNameService;
        private readonly IUserPermissionService _permissionService;

        public UsersController(
            IUserService userService,
            IAccountDeletionService accountDeletionService,
            IStreakService streakService,
            IAnonymousNameService anonymousNameService,
            IUserPermissionService permissionService)
        {
            _anonymousNameService = anonymousNameService;
            _permissionService = permissionService;
            _accountDeletionService = accountDeletionService;
            _streakService = streakService;
            _userService = userService;
        }

        [HttpGet()]
        [EndpointSummary("Get Current User")]
        [EndpointDescription("Returns the signed-in user's profile.")]
        [ProducesResponseType(typeof(ApiResponse<UserProfileResponse>), StatusCodes.Status200OK)]
        [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status401Unauthorized)]
        [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status404NotFound)]
        public async Task<IActionResult> GetMe(CancellationToken cancellationToken)
        {
            var user = await _userService.GetMeAsync(User.GetRequiredUserId(), cancellationToken);
            return user is null
                ? NotFound(ApiResponse.NotFound<UserProfileResponse>("User not found"))
                : Ok(ApiResponse.Ok(user, "User retrieved successfully"));
        }

        [HttpGet("permissions")]
        [EndpointSummary("Get My Permissions")]
        [EndpointDescription("Returns what the signed-in user allows: allowAskBack (people they answer may ask them back; on by default), pushNotification (off by default), sms (on by default) and whatsapp (off by default). Every user has these, created with the account.")]
        [ProducesResponseType(typeof(ApiResponse<UserPermissionsResponse>), StatusCodes.Status200OK)]
        [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status401Unauthorized)]
        [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status404NotFound)]
        public async Task<IActionResult> GetPermissions(CancellationToken cancellationToken)
        {
            var permissions = await _permissionService.GetAsync(User.GetRequiredUserId(), cancellationToken);
            return Ok(ApiResponse.Ok(permissions, "Permissions retrieved successfully"));
        }

        [HttpPatch("permissions")]
        [EndpointSummary("Update My Permissions")]
        [EndpointDescription("Changes only the permissions that are sent (allowAskBack, pushNotification, sms, whatsapp) and returns all of them. At least one is required; omitted ones keep their value.")]
        [ProducesResponseType(typeof(ApiResponse<UserPermissionsResponse>), StatusCodes.Status200OK)]
        [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status400BadRequest)]
        [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status401Unauthorized)]
        [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status404NotFound)]
        public async Task<IActionResult> UpdatePermissions(
            [FromBody] UpdateUserPermissionsRequest request,
            CancellationToken cancellationToken)
        {
            var permissions = await _permissionService.UpdateAsync(User.GetRequiredUserId(), request, cancellationToken);
            return Ok(ApiResponse.Ok(permissions, "Permissions updated successfully"));
        }

        [HttpPost("me/anonymous-name")]
        [EnableRateLimiting("anonymous-name-regenerate")]
        [EndpointSummary("Generate A New Anonymous Name")]
        [EndpointDescription("Generates a random, unique anonymous name and keeps it as the signed-in user's pending name for 5 minutes. The profile is NOT changed until the user calls PUT on this route. Calling again replaces the pending name. There is no request body. Limited to 10 calls per minute per user.")]
        [ProducesResponseType(typeof(ApiResponse<AnonymousNameResponse>), StatusCodes.Status200OK)]
        [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status401Unauthorized)]
        [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status429TooManyRequests)]
        [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status503ServiceUnavailable)]
        public async Task<IActionResult> GenerateAnonymousName(CancellationToken cancellationToken)
        {
            var result = await _anonymousNameService.GenerateAsync(User.GetRequiredUserId(), cancellationToken);
            return Ok(ApiResponse.Ok(result, "Anonymous name generated. Save it to use it."));
        }

        [HttpPut("me/anonymous-name")]
        [EnableRateLimiting("anonymous-name-regenerate")]
        [EndpointSummary("Save The Generated Anonymous Name")]
        [EndpointDescription("Saves the name last generated with POST on this route as the signed-in user's anonymous name. Returns 404 when nothing is pending (never generated, or the 5 minutes passed) and 409 when the name was taken in the meantime. There is no request body.")]
        [ProducesResponseType(typeof(ApiResponse<AnonymousNameResponse>), StatusCodes.Status200OK)]
        [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status401Unauthorized)]
        [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status404NotFound)]
        [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status409Conflict)]
        [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status429TooManyRequests)]
        public async Task<IActionResult> SaveAnonymousName(CancellationToken cancellationToken)
        {
            var result = await _anonymousNameService.SaveAsync(User.GetRequiredUserId(), cancellationToken);
            return Ok(ApiResponse.Ok(result, "Anonymous name updated successfully"));
        }

        [HttpGet("streak")]
        [EndpointSummary("Get My Streak")]
        [EndpointDescription("Returns the signed-in user's daily-activity streak. Streak days are UTC calendar days earned by creating a poll or answering. currentStreak is zero once a whole day has been missed; longestStreak is never reduced.")]
        [ProducesResponseType(typeof(ApiResponse<StreakResponse>), StatusCodes.Status200OK)]
        [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status401Unauthorized)]
        public async Task<IActionResult> GetStreak(CancellationToken cancellationToken)
        {
            var streak = await _streakService.GetAsync(User.GetRequiredUserId(), cancellationToken);
            return Ok(ApiResponse.Ok(streak, "Streak retrieved successfully"));
        }

        [HttpGet("streak/history")]
        [EndpointSummary("Get My Streak History")]
        [EndpointDescription("Lists the UTC dates on which the signed-in user earned a streak day, within from..to (inclusive, at most 366 days; defaults to the last 30 days).")]
        [ProducesResponseType(typeof(ApiResponse<StreakHistoryResponse>), StatusCodes.Status200OK)]
        [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status400BadRequest)]
        [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status401Unauthorized)]
        public async Task<IActionResult> GetStreakHistory(
            [FromQuery] DateOnly? from,
            [FromQuery] DateOnly? to,
            CancellationToken cancellationToken)
        {
            var history = await _streakService.GetHistoryAsync(
                User.GetRequiredUserId(), from, to, cancellationToken);
            return Ok(ApiResponse.Ok(history, "Streak history retrieved successfully"));
        }

        /// <summary>
        /// Schedules the account for permanent deletion and signs the user out everywhere. Logging in again
        /// before the returned date cancels the deletion.
        /// </summary>
        [HttpDelete("me")]
        [EndpointSummary("Delete My Account")]
        [EndpointDescription("Schedules the signed-in user's account for permanent deletion and signs them out everywhere.")]
        [ProducesResponseType(typeof(ApiResponse<AccountDeletionResponse>), StatusCodes.Status200OK)]
        [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status401Unauthorized)]
        [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status404NotFound)]
        public async Task<IActionResult> DeleteMe(CancellationToken cancellationToken)
        {
            var result = await _accountDeletionService.RequestDeletionAsync(
                User.GetRequiredUserId(),
                cancellationToken);

            return Ok(ApiResponse.Ok(result, "Account scheduled for deletion"));
        }
    }
}
