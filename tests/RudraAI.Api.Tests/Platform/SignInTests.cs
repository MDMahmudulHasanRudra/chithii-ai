using System.Net;
using System.Security.Claims;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using RudraAI.Api.Auth;
using RudraAI.Api.Entities;
using RudraAI.Api.Services;

namespace RudraAI.Api.Tests.Platform;

public class SignInTests
{
    [Fact]
    public void Ten_failed_sign_ins_block_that_name_for_the_rest_of_five_minutes()
    {
        var time = new FakeTime();
        var guard = NewGuard(time);
        for (var i = 0; i < LoginGuard.MaxFailures; i++)
            Assert.Null(guard.Begin(Request(), "admin"));

        time.Now += TimeSpan.FromMinutes(1);
        Assert.Equal(TimeSpan.FromMinutes(4), guard.Begin(Request(), "Admin"));
        Assert.Null(guard.Begin(Request(), "someone"));

        // Trying again while blocked must not make the wait longer.
        time.Now += TimeSpan.FromMinutes(4);
        Assert.Null(guard.Begin(Request(), "admin"));
    }

    [Fact]
    public void Failures_of_others_do_not_lock_out_a_browser_that_signed_in_before()
    {
        var guard = NewGuard();

        // Everybody has the address of the frontend container.
        var admin = Request();
        Assert.Null(guard.Begin(admin, "admin"));
        guard.Succeeded(admin, "admin");
        var cookie = admin.Response.Headers.SetCookie.ToString().Split(';')[0];
        Assert.StartsWith(LoginGuard.DeviceCookie + "=", cookie);

        for (var i = 0; i < LoginGuard.MaxFailures; i++)
            Assert.Null(guard.Begin(Request(), "admin"));

        Assert.NotNull(guard.Begin(Request(), "admin"));
        Assert.NotNull(guard.Begin(Request(LoginGuard.DeviceCookie + "=forged"), "admin"));
        Assert.Null(guard.Begin(Request(cookie), "admin"));

        // The cookie is no free pass: it has its own limit, and only for its own user name.
        for (var i = 1; i < LoginGuard.MaxFailures; i++)
            Assert.Null(guard.Begin(Request(cookie), "admin"));
        Assert.NotNull(guard.Begin(Request(cookie), "admin"));
        for (var i = 0; i < LoginGuard.MaxFailures; i++)
            Assert.Null(guard.Begin(Request(), "other"));
        Assert.NotNull(guard.Begin(Request(cookie), "other"));
    }

    [Fact]
    public void A_successful_sign_in_clears_the_count()
    {
        var guard = NewGuard();
        for (var i = 0; i < LoginGuard.MaxFailures; i++)
            Assert.Null(guard.Begin(Request(), "admin"));

        guard.Succeeded(Request(), "admin");

        Assert.Null(guard.Begin(Request(), "admin"));
    }

    [Fact]
    public void Addresses_of_one_ipv6_network_count_as_one()
    {
        Assert.Equal(LoginGuard.Address(IPAddress.Parse("2001:db8:1:2::1")), LoginGuard.Address(IPAddress.Parse("2001:db8:1:2:ffff::9")));
        Assert.NotEqual(LoginGuard.Address(IPAddress.Parse("2001:db8:1:2::1")), LoginGuard.Address(IPAddress.Parse("2001:db8:1:3::1")));
        Assert.Equal("10.0.0.1", LoginGuard.Address(IPAddress.Parse("::ffff:10.0.0.1")));
    }

    [Fact]
    public void Changing_the_password_role_or_active_flag_ends_existing_sessions()
    {
        var user = new User { Username = "admin", PasswordHash = PasswordHasher.Hash("old password"), Role = UserRole.Admin };
        var session = ConsoleSession.CreatePrincipal(user);

        Assert.True(ConsoleSession.IsCurrent(session, user));
        Assert.True(session.IsInRole("Admin"));
        Assert.False(ConsoleSession.IsCurrent(session, null));
        Assert.False(ConsoleSession.IsCurrent(new ClaimsPrincipal(new ClaimsIdentity()), user));

        user.IsActive = false;
        Assert.False(ConsoleSession.IsCurrent(session, user));
        user.IsActive = true;

        user.Role = UserRole.User;
        Assert.False(ConsoleSession.IsCurrent(session, user));
        user.Role = UserRole.Admin;

        user.PasswordHash = PasswordHasher.Hash("new password");
        Assert.False(ConsoleSession.IsCurrent(session, user));
        Assert.True(ConsoleSession.IsCurrent(ConsoleSession.CreatePrincipal(user), user));
    }

    [Fact]
    public void An_unknown_user_costs_the_same_hash_work_as_a_real_one()
    {
        var real = PasswordHasher.Hash("whatever").Split('$');
        var unknown = PasswordHasher.UnknownUserHash.Split('$');

        Assert.Equal(real[..2], unknown[..2]);
        Assert.Equal(real[3].Length, unknown[3].Length);
        Assert.False(PasswordHasher.Verify("", PasswordHasher.UnknownUserHash));
    }

    private static LoginGuard NewGuard(FakeTime? time = null) => new(
        new WindowCounter(new MemoryCache(new MemoryCacheOptions()), time ?? new FakeTime()),
        new EphemeralDataProtectionProvider(),
        new ConfigurationBuilder().Build());

    private static HttpContext Request(string? cookie = null)
    {
        var context = new DefaultHttpContext();
        context.Connection.RemoteIpAddress = IPAddress.Parse("172.18.0.4");
        if (cookie is not null)
            context.Request.Headers.Cookie = cookie;
        return context;
    }
}
