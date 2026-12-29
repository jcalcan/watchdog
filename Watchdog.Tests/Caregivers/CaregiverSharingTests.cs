using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Watchdog.Core.Domain;
using Watchdog.Tests.Accounts;

namespace Watchdog.Tests.Caregivers;

/// <summary>
/// Caregiver sharing: owner invite (hashed, email-bound, single-use, expiring),
/// caregiver own sign-in with no Ring account, view-only enforcement, owner
/// permission toggles, immediate revoke, and audit rows.
/// </summary>
public class CaregiverSharingTests
{
    private const string Owner = "owner@example.com";
    private const string Caregiver = "daughter@example.com";

    private static HttpClient NewClient(IdentityTestFactory f) =>
        f.CreateClient(new Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactoryClientOptions
        {
            HandleCookies = true,
            AllowAutoRedirect = false,
        });

    private sealed record SignedIn(HttpClient Client, string Csrf);

    private static async Task<SignedIn> SignInAsync(
        IdentityTestFactory factory, string email, string? inviteCode = null)
    {
        var client = NewClient(factory);
        Assert.Equal(HttpStatusCode.Accepted, (await client.PostAsJsonAsync(
            "/auth/request-link", new { email, inviteCode })).StatusCode);
        var code = factory.Email.LastCodeFor(email);
        Assert.NotNull(code);
        var verify = await client.PostAsJsonAsync("/auth/verify-code", new { email, code });
        Assert.Equal(HttpStatusCode.OK, verify.StatusCode);
        var csrf = verify.Headers.GetValues("Set-Cookie")
            .First(c => c.StartsWith("wd_csrf=", StringComparison.Ordinal))
            .Split(';')[0]["wd_csrf=".Length..];
        return new SignedIn(client, Uri.UnescapeDataString(csrf));
    }

    private static HttpRequestMessage Send(HttpMethod method, string path, string csrf, object? body = null)
    {
        var request = new HttpRequestMessage(method, path);
        request.Headers.Add("X-CSRF-Token", csrf);
        if (body is not null) request.Content = JsonContent.Create(body);
        return request;
    }

    private sealed record CreatedInvite(Guid Id, string Email, string InvitePath, string InviteCode, bool EmailSent, string? EmailWarning);
    private sealed record Me(Guid UserId, Guid HouseholdId, string Role, Permissions Permissions);
    private sealed record Permissions(bool CanViewAlerts, bool CanViewHealth, bool CanViewVault, bool CanReceiveAlerts);

    private static async Task<CreatedInvite> InviteAsync(
        SignedIn owner, string email, object? permissions = null)
    {
        var response = await owner.Client.SendAsync(Send(HttpMethod.Post, "/api/caregivers/invites", owner.Csrf,
            new { email, permissions = permissions ?? new { canViewAlerts = true, canViewHealth = true, canViewVault = false, canReceiveAlerts = false } }));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<CreatedInvite>())!;
    }

    [Fact]
    public async Task Caregiver_accepts_invite_view_only_and_owner_revokes_immediately()
    {
        // Invite-only signup on: caregiver invite alone must let her in.
        using var factory = new IdentityTestFactory(betaInviteOnly: true, betaAdminEmails: Owner);
        var owner = await SignInAsync(factory, Owner);
        var ownerMe = await owner.Client.GetFromJsonAsync<Me>("/auth/me");

        var invite = await InviteAsync(owner, Caregiver);
        Assert.StartsWith("/caregiver?code=care_", invite.InvitePath);
        Assert.True(invite.EmailSent);
        Assert.Null(invite.EmailWarning);
        var sentInvite = Assert.Single(factory.Email.CaregiverInvites);
        Assert.Equal(Caregiver, sentInvite.Email);
        Assert.Equal(Owner, sentInvite.Inviter);
        Assert.Contains(invite.InvitePath, sentInvite.Url);

        // Stored hashed only.
        var row = await factory.WithDbAsync(db => db.CaregiverInvites.SingleAsync());
        Assert.NotEqual(invite.InviteCode, row.CodeHash);
        Assert.Equal(64, row.CodeHash.Length);

        // Wrong email cannot use the code (neutral, no email sent).
        var wrong = NewClient(factory);
        await wrong.PostAsJsonAsync("/auth/request-link",
            new { email = "stranger@example.com", inviteCode = invite.InviteCode });
        Assert.Null(factory.Email.LastCodeFor("stranger@example.com"));

        // Caregiver signs in with own account, lands in shared household.
        var caregiver = await SignInAsync(factory, Caregiver, invite.InviteCode);
        var me = await caregiver.Client.GetFromJsonAsync<Me>("/auth/me");
        Assert.Equal("caregiver", me!.Role);
        Assert.Equal(ownerMe!.HouseholdId, me.HouseholdId);
        Assert.True(me.Permissions.CanViewAlerts);
        Assert.False(me.Permissions.CanViewVault);

        // View allowed, Vault not shared, mutations blocked.
        Assert.Equal(HttpStatusCode.OK, (await caregiver.Client.GetAsync("/api/caregivers/households")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await caregiver.Client.GetAsync("/api/devices")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await caregiver.Client.GetAsync("/api/vault/incidents")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await caregiver.Client.SendAsync(
            Send(HttpMethod.Post, "/api/notifications/snoozes", caregiver.Csrf, new { minutes = 60 }))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await caregiver.Client.SendAsync(
            Send(HttpMethod.Put, "/api/notifications", caregiver.Csrf, new { }))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await caregiver.Client.SendAsync(
            Send(HttpMethod.Post, "/api/devices/refresh", caregiver.Csrf))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await caregiver.Client.SendAsync(
            Send(HttpMethod.Post, "/auth/ring/unlink", caregiver.Csrf))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await caregiver.Client.SendAsync(
            Send(HttpMethod.Post, "/api/vault/media/purge", caregiver.Csrf, new { confirmation = "DELETE MEDIA" }))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await caregiver.Client.SendAsync(
            Send(HttpMethod.Post, "/api/account/delete", caregiver.Csrf, new { }))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await caregiver.Client.GetAsync("/api/caregivers")).StatusCode);

        // Single use: code cannot create a second acceptance.
        var reuse = NewClient(factory);
        await reuse.PostAsJsonAsync("/auth/request-link",
            new { email = Caregiver, inviteCode = invite.InviteCode });
        // Existing account gets a normal sign-in email, but invite stays spent.
        var accepted = await factory.WithDbAsync(db => db.CaregiverInvites.SingleAsync());
        Assert.NotNull(accepted.AcceptedAt);

        // Owner grants Vault, takes effect without caregiver re-sign-in.
        var memberId = await factory.WithDbAsync(db => db.HouseholdMembers
            .Where(m => m.Role == HouseholdRole.Caregiver).Select(m => m.Id).SingleAsync());
        var put = await owner.Client.SendAsync(Send(HttpMethod.Put,
            $"/api/caregivers/{memberId}/permissions", owner.Csrf,
            new { canViewAlerts = true, canViewHealth = true, canViewVault = true, canReceiveAlerts = true }));
        Assert.Equal(HttpStatusCode.OK, put.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await caregiver.Client.GetAsync("/api/vault/incidents")).StatusCode);

        // Owner revokes: caregiver session dies immediately. Assert on
        // /api/caregivers/households, not /auth/me: this test already made 10 auth-policy
        // requests in the fixed window, so /auth/me would 429 before 401.
        var revoke = await owner.Client.SendAsync(Send(HttpMethod.Post,
            $"/api/caregivers/{memberId}/revoke", owner.Csrf));
        Assert.Equal(HttpStatusCode.OK, revoke.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await caregiver.Client.GetAsync("/api/caregivers/households")).StatusCode);

        // Audit trail covers invite, accept, permissions, revoke.
        var actions = await factory.WithDbAsync(db => db.CaregiverAudits
            .Select(a => a.Action).ToListAsync());
        Assert.Contains("invite_created", actions);
        Assert.Contains("invite_accepted", actions);
        Assert.Contains("permissions_changed", actions);
        Assert.Contains("access_revoked", actions);
    }

    [Fact]
    public async Task Invite_email_failure_keeps_invite_and_reports_warning()
    {
        using var factory = new IdentityTestFactory(betaInviteOnly: true, betaAdminEmails: Owner);
        var owner = await SignInAsync(factory, Owner);
        factory.Email.FailCaregiverInviteSends = true;

        var invite = await InviteAsync(owner, Caregiver);
        Assert.False(invite.EmailSent);
        Assert.NotNull(invite.EmailWarning);
        Assert.Empty(factory.Email.CaregiverInvites);
        Assert.Single(await factory.WithDbAsync(db => db.CaregiverInvites.ToListAsync()));

        // Manual backup link still works.
        factory.Email.FailCaregiverInviteSends = false;
        var caregiver = await SignInAsync(factory, Caregiver, invite.InviteCode);
        var me = await caregiver.Client.GetFromJsonAsync<Me>("/auth/me");
        Assert.Equal("caregiver", me!.Role);
    }

    [Fact]
    public async Task Revoked_or_expired_invite_cannot_be_accepted()
    {
        using var factory = new IdentityTestFactory(betaInviteOnly: true, betaAdminEmails: Owner);
        var owner = await SignInAsync(factory, Owner);

        var invite = await InviteAsync(owner, Caregiver);
        var revoke = await owner.Client.SendAsync(Send(HttpMethod.Post,
            $"/api/caregivers/invites/{invite.Id}/revoke", owner.Csrf));
        Assert.Equal(HttpStatusCode.OK, revoke.StatusCode);

        var client = NewClient(factory);
        await client.PostAsJsonAsync("/auth/request-link",
            new { email = Caregiver, inviteCode = invite.InviteCode });
        Assert.Null(factory.Email.LastCodeFor(Caregiver));

        // Expired invite behaves the same.
        var second = await InviteAsync(owner, "son@example.com");
        await factory.WithDbAsync(async db =>
        {
            var row = await db.CaregiverInvites.SingleAsync(i => i.Id == second.Id);
            row.ExpiresAt = factory.Clock.UtcNow.AddMinutes(-1);
            await db.SaveChangesAsync();
            return 0;
        });
        await client.PostAsJsonAsync("/auth/request-link",
            new { email = "son@example.com", inviteCode = second.InviteCode });
        Assert.Null(factory.Email.LastCodeFor("son@example.com"));
    }

    [Fact]
    public async Task Caregiver_can_switch_back_to_own_household()
    {
        using var factory = new IdentityTestFactory(betaInviteOnly: true, betaAdminEmails: Owner);
        var owner = await SignInAsync(factory, Owner);
        var invite = await InviteAsync(owner, Caregiver);
        var caregiver = await SignInAsync(factory, Caregiver, invite.InviteCode);

        var households = await caregiver.Client.GetFromJsonAsync<List<HouseholdRow>>("/api/caregivers/households");
        Assert.Equal(2, households!.Count);
        var own = households.Single(h => h.Role == "owner");
        var shared = households.Single(h => h.Role == "caregiver");
        Assert.True(shared.Current);

        var switched = await caregiver.Client.SendAsync(Send(HttpMethod.Post,
            "/api/caregivers/switch", caregiver.Csrf, new { householdId = own.HouseholdId }));
        Assert.Equal(HttpStatusCode.OK, switched.StatusCode);
        var csrf = switched.Headers.GetValues("Set-Cookie")
            .First(c => c.StartsWith("wd_csrf=", StringComparison.Ordinal))
            .Split(';')[0]["wd_csrf=".Length..];
        var me = await caregiver.Client.GetFromJsonAsync<Me>("/auth/me");
        Assert.Equal("owner", me!.Role);
        Assert.Equal(own.HouseholdId, me.HouseholdId);
        _ = csrf;
    }

    private sealed record HouseholdRow(Guid HouseholdId, string Role, string OwnerEmail, bool Current);
}
