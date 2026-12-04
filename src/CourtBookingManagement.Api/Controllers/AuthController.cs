using System.Text;
using CourtBookingManagement.Infrastructure.Auth;
using Microsoft.AspNetCore.RateLimiting;
using CourtBookingManagement.Application.Auth.DTOs;
using CourtBookingManagement.Application.Auth.Interfaces;
using CourtBookingManagement.Api.Common.Responses;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace CourtBookingManagement.Api.Controllers;

[ApiController]
[Route("api/auth")]
public sealed class AuthController(IAuthService authService, ICurrentUserService currentUserService, EmailPasswordRecovery recovery) : ApiControllerBase
{
    [HttpPost("register")]
    public async Task<IActionResult> Register([FromBody] RegisterRequest request, CancellationToken cancellationToken)
    {
        var result = await authService.RegisterAsync(request, cancellationToken);
        return FromResult(result);
    }

    [HttpPost("login/email")]
    public async Task<IActionResult> Login([FromBody] LoginRequest request, CancellationToken cancellationToken)
    {
        var ticket = await recovery.AuthenticateAsync(request.Email, request.Password, cancellationToken);
        if (ticket is not null) return Success(new { recoveryToken = ticket });
        var result = await authService.LoginAsync(request, cancellationToken);
        return FromResult(result);
    }

    [AllowAnonymous]
    [HttpPost("login/phonenumber")]
    public async Task<IActionResult> LoginByPhoneNumber([FromBody] LoginByPhoneNumberRequest request, CancellationToken cancellationToken)
    {
        var result = await authService.LoginByPhoneNumberAsync(request, cancellationToken);
        return FromResult(result);
    }

    [AllowAnonymous]
    [EnableRateLimiting("password-recovery")]
    [HttpPost("forgot-password")]
    public async Task<IActionResult> ForgotPassword(PasswordRecoveryRequest request, CancellationToken ct)
    {
        if (!EmailPasswordRecovery.IsValidEmail(request.Email)) return BadRequest();
        if (!recovery.IsConfigured) return StatusCode(503);
        await recovery.RequestAsync(request.Email, ct);
        return Success();
    }

    [AllowAnonymous]
    [EnableRateLimiting("password-recovery")]
    [HttpPost("reset-password")]
    public async Task<IActionResult> ResetPassword(CompletePasswordRecoveryRequest request, CancellationToken ct)
    {
        if (request.NewPassword.Length < 8 || string.IsNullOrWhiteSpace(request.NewPassword)
            || Encoding.UTF8.GetByteCount(request.NewPassword) > 72 || request.NewPassword != request.ConfirmPassword
            || request.NewPassword == request.CurrentPassword)
            return BadRequest();

        return await recovery.CompleteAsync(request.RecoveryToken, request.CurrentPassword, request.NewPassword, ct)
            ? Success() : BadRequest();
    }

    [Authorize]
    [EnableRateLimiting("password-recovery")]
    [HttpPost("change-password")]
    public async Task<IActionResult> ChangePassword(ChangePasswordRequest request, CancellationToken cancellationToken)
    {
        if (currentUserService.UserId is not Guid userId) return Unauthorized();

        return FromResult(await authService.ChangePasswordAsync(userId, request.CurrentPassword,
            request.NewPassword, request.ConfirmPassword, cancellationToken));
    }

    [HttpPost("refresh-token")]
    public async Task<IActionResult> RefreshToken([FromBody] RefreshTokenRequest request, CancellationToken cancellationToken)
    {
        var result = await authService.RefreshTokenAsync(request, cancellationToken);
        return FromResult(result);
    }

    [Authorize]
    [HttpPost("logout")]
    public async Task<IActionResult> Logout([FromBody] RefreshTokenRequest request, CancellationToken cancellationToken)
    {
        var result = await authService.LogoutAsync(request.RefreshToken, currentUserService.UserId, cancellationToken);
        return FromResult(result);
    }

    [Authorize]
    [HttpPost("logout-all-devices")]
    public async Task<IActionResult> LogoutAllDevices(CancellationToken cancellationToken)
    {
        var userId = currentUserService.UserId ?? Guid.Empty;
        if (userId == Guid.Empty)
        {
            return Error(new Domain.Abstractions.Error("Auth.Unauthorized", "Authentication is required."));
        }

        var result = await authService.LogoutAllDevicesAsync(userId, cancellationToken);
        return FromResult(result);
    }

    [Authorize]
    [HttpGet("me")]
    public async Task<IActionResult> Me(CancellationToken cancellationToken)
    {
        var userId = currentUserService.UserId;
        if (userId is null)
        {
            return Error(new Domain.Abstractions.Error("Auth.Unauthorized", "Authentication is required."));
        }

        var result = await authService.GetCurrentUserAsync(userId.Value, cancellationToken);
        return FromResult(result);
    }
}

public sealed record PasswordRecoveryRequest(string Email);
public sealed record CompletePasswordRecoveryRequest(
    string RecoveryToken, string CurrentPassword, string NewPassword, string ConfirmPassword);

public sealed record ChangePasswordRequest(string CurrentPassword, string NewPassword, string ConfirmPassword);
