using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using RudraAI.Api.Auth;
using RudraAI.Api.Data;
using RudraAI.Api.Entities;
using RudraAI.Api.Services;

namespace RudraAI.Api.Controllers;

public sealed record LoginRequest(string Username, string Password);
public sealed record ChangePasswordRequest(string CurrentPassword, string NewPassword);

[ApiController]
[Route("api/auth")]
public class AuthController(RudraDbContext db, LoginGuard guard) : ControllerBase
{
    [HttpPost("login")]
    [AllowAnonymous]
    public async Task<IActionResult> Login([FromBody] LoginRequest request, CancellationToken ct)
    {
        if (guard.Begin(HttpContext, request.Username) is { } wait)
        {
            var minutes = (int)Math.Ceiling(wait.TotalMinutes);
            Response.Headers.RetryAfter = WindowCounter.Seconds(wait).ToString();
            return StatusCode(StatusCodes.Status429TooManyRequests, new
            {
                message = $"Too many failed sign-ins. Try again in {minutes} minute{(minutes == 1 ? "" : "s")}."
            });
        }

        // Always one hash check, so the response time does not reveal which user names exist.
        var user = await db.Users.FirstOrDefaultAsync(u => u.Username == request.Username, ct);
        var passwordOk = PasswordHasher.Verify(request.Password, user?.PasswordHash ?? PasswordHasher.UnknownUserHash);
        if (user is null || !user.IsActive || !passwordOk)
            return Unauthorized(new { message = "Invalid username or password." });

        user.LastLoginAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(ct);

        guard.Succeeded(HttpContext, request.Username);
        await SignInAsync(user);

        return Ok(new { user.Id, user.Username, role = user.Role.ToString() });
    }

    [HttpPost("logout")]
    [Authorize]
    public async Task<IActionResult> Logout()
    {
        await HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
        return Ok(new { ok = true });
    }

    [HttpGet("me")]
    [Authorize]
    public async Task<IActionResult> Me(CancellationToken ct)
    {
        var id = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (!Guid.TryParse(id, out var userId))
            return Unauthorized();

        var user = await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == userId, ct);
        if (user is null)
            return Unauthorized();

        return Ok(new { user.Id, user.Username, role = user.Role.ToString() });
    }

    [HttpPost("password")]
    [Authorize]
    public async Task<IActionResult> ChangePassword([FromBody] ChangePasswordRequest request, CancellationToken ct)
    {
        var id = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (!Guid.TryParse(id, out var userId))
            return Unauthorized();

        var user = await db.Users.FirstOrDefaultAsync(u => u.Id == userId, ct);
        if (user is null)
            return Unauthorized();

        if (!PasswordHasher.Verify(request.CurrentPassword, user.PasswordHash))
            return BadRequest(new { message = "Current password is incorrect." });

        if (request.NewPassword.Length < PasswordHasher.MinimumLength)
            return BadRequest(new { message = $"New password must be at least {PasswordHasher.MinimumLength} characters." });

        user.PasswordHash = PasswordHasher.Hash(request.NewPassword);
        await db.SaveChangesAsync(ct);

        // The new hash ends every session; this one gets a fresh cookie.
        await SignInAsync(user);

        return Ok(new { message = "Password updated." });
    }

    private Task SignInAsync(User user) => HttpContext.SignInAsync(
        CookieAuthenticationDefaults.AuthenticationScheme,
        ConsoleSession.CreatePrincipal(user),
        new AuthenticationProperties { IsPersistent = true, ExpiresUtc = DateTimeOffset.UtcNow.AddDays(7) });
}
