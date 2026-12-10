using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Yakku.API.Auth;
using Yakku.API.Guests;
using Yakku.API.Media;
using Yakku.API.Middleware;
using Yakku.Application.Audit;
using Yakku.Application.Auth.DTOs;
using Yakku.Application.Auth.Interfaces;
using Yakku.Application.Common.Exceptions;
using Yakku.Application.Common.Responses;
using Yakku.Application.Guests;
using Yakku.Application.Guests.Interfaces;

namespace Yakku.API.Controllers
{
    [ApiController]
    [Route("api/v1/auth")]
    public class AuthController : ControllerBase
    {
        private readonly IAuthService _authService;
        private readonly ISessionService _sessionService;
        private readonly IGuestMediaClaimService _guestMediaClaim;
        private readonly GuestCookieService _guestCookies;
        private readonly ILogger<AuthController> _logger;

        public AuthController(
            IAuthService authService,
            ISessionService sessionService,
            IGuestMediaClaimService guestMediaClaim,
            GuestCookieService guestCookies,
            ILogger<AuthController> logger)
        {
            _authService = authService;
            _sessionService = sessionService;
            _guestMediaClaim = guestMediaClaim;
            _guestCookies = guestCookies;
            _logger = logger;
        }

        [EnableRateLimiting("otp-send")]
        [HttpPost("send")]
        [EndpointSummary("Send OTP for User Authentication")]
        [EndpointDescription("Queues an OTP SMS for login or registration (Indian mobile numbers only). When SMS is enabled the API returns after the message is handed to the in-process delivery worker; MSG91 acceptance is recorded asynchronously. Returns 400 inside the resend cooldown or for a non-deliverable number, 429 when the number or the caller has asked too often, and 503 when the OTP could not be queued. The OTP is never returned.")]
        [ProducesResponseType(typeof(ApiResponse<RequestOtpResponse>), StatusCodes.Status200OK)]
        [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status400BadRequest)]
        [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status429TooManyRequests)]
        [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status503ServiceUnavailable)]
        public async Task<IActionResult> RequestOtp(
            [FromBody] RequestOtpRequest request,
            CancellationToken cancellationToken)
        {
            try
            {
                var result = await _authService.RequestOtpAsync(request, cancellationToken);
                return Ok(ApiResponse.Ok(result, "OTP sent successfully"));
            }
            catch (AppException ex)
            {
                return ApiExceptionResults.From(HttpContext, ex);
            }
        }

        [EnableRateLimiting("otp-verify")]
        [Yakku.API.Diagnostics.AuthPerfPhases]
        [HttpPost("verify")]
        [EndpointSummary("Verify OTP and Authenticate User")]
        [EndpointDescription("Verifies OTP, registers new users, and returns access/refresh tokens. isNewUser is true when this verify created the account. notifyToCommunity is true when the user already asked to be notified when the community goes live (always false for a new account).")]
        [ProducesResponseType(typeof(ApiResponse<VerifyOtpResponse>), StatusCodes.Status200OK)]
        [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status400BadRequest)]
        [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status404NotFound)]
        [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status409Conflict)]
        public async Task<IActionResult> VerifyOtp(
            [FromBody] VerifyOtpRequest request,
            CancellationToken cancellationToken)
        {
            try
            {
                var result = await _authService.VerifyOtpAsync(request, cancellationToken);

                await ClaimGuestAsync(result.UserId, cancellationToken);

                var message = result.IsNewUser
                    ? "Registration successful"
                    : "Login successful";

                return Ok(ApiResponse.Ok(result, message));
            }
            catch (AppException ex)
            {
                return ApiExceptionResults.From(HttpContext, ex);
            }
        }

        [HttpPost("refresh")]
        [EndpointSummary("Refresh Access Token Using Refresh Token")]
        [EndpointDescription("Exchanges a valid refresh token for a new access/refresh pair.")]
        [ProducesResponseType(typeof(ApiResponse<TokenResponse>), StatusCodes.Status200OK)]
        [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status401Unauthorized)]
        public async Task<IActionResult> Refresh(
            [FromBody] RefreshTokenRequest request,
            CancellationToken cancellationToken)
        {
            try
            {
                var result = await _sessionService.RefreshAsync(request.RefreshToken, cancellationToken);
                return Ok(ApiResponse.Ok(result, "Token refreshed successfully"));
            }
            catch (AppException ex)
            {
                return ApiExceptionResults.From(HttpContext, ex);
            }
        }

        [HttpPost("logout")]
        [EndpointSummary("Logout Current Session and Revoke Refresh Token")]
        [EndpointDescription("Revokes the given refresh token and ends that session.")]
        [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status200OK)]
        [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status401Unauthorized)]
        public async Task<IActionResult> Logout(
            [FromBody] RefreshTokenRequest request,
            CancellationToken cancellationToken)
        {
            try
            {
                await _sessionService.RevokeAsync(request.RefreshToken, cancellationToken);
                return Ok(ApiResponse.Ok<object?>(null, "Logged out successfully"));
            }
            catch (AppException ex)
            {
                return ApiExceptionResults.From(HttpContext, ex);
            }
        }

        [Authorize]
        [HttpPost("logout-all")]
        [EndpointSummary("Revoke All Active Sessions for the Authenticated User")]
        [EndpointDescription("Requires auth. Revokes every active session for the current user.")]
        [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status200OK)]
        [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status401Unauthorized)]
        public async Task<IActionResult> LogoutAll(CancellationToken cancellationToken)
        {
            try
            {
                await _sessionService.RevokeAllAsync(User.GetRequiredUserId(), cancellationToken);
                return Ok(ApiResponse.Ok<object?>(null, "Logged out from all sessions successfully"));
            }
            catch (AppException ex)
            {
                return ApiExceptionResults.From(HttpContext, ex);
            }
        }

        /// <summary>
        /// Moves guest data to the freshly authenticated user. Strictly optional: it can never fail the sign-in,
        /// because the OTP is already consumed and the user already exists by the time this runs.
        /// </summary>
        private async Task ClaimGuestAsync(Guid userId, CancellationToken cancellationToken)
        {
            await Yakku.Application.Diagnostics.AuthPerf.MeasureAsync("GuestClaim", () =>
                GuestClaimHandler.ClaimAsync(
                    HttpContext,
                    _guestMediaClaim,
                    _guestCookies,
                    _logger,
                    userId,
                    nameof(AuthController),
                    cancellationToken));
        }
    }
}
