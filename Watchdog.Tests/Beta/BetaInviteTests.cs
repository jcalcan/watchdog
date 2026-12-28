using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Watchdog.Tests.Accounts;

namespace Watchdog.Tests.Beta;

/// <summary>
/// Beta invite flow: admin allowlist, hashed single-use email-bound invites,
/// cap, revoke, invite-only sign-in gate (existing accounts unaffected), and
/// household-scoped feedback with admin list/export.
/// </summary>
public class BetaInviteTests
{
    private const string Admin = "owner@example.com";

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

    private static HttpRequestMessage Post(string path, string csrf, object? body = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, path);
        request.Headers.Add("X-CSRF-Token", csrf);
        if (body is not null) request.Content = JsonContent.Create(body);
        return request;
    }

    private sealed record CreatedInvite(Guid Id, string Email, string InvitePath, string InviteCode);
    private sealed record InviteList(int MaxInvites, int SlotsUsed, List<InviteRow> Invites);
    private sealed record InviteRow(Guid Id, string Email, string Status);

    private static async Task<CreatedInvite> CreateInviteAsync(SignedIn admin, string email)
    {
        var response = await admin.Client.SendAsync(
            Post("/api/beta/admin/invites", admin.Csrf, new { email }));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<CreatedInvite>())!;
    }

    [Fact]
    public async Task Invite_only_blocks_new_email_without_invite_but_admin_and_existing_sign_in()
    {
        using var factory = new IdentityTestFactory(betaInviteOnly: true, betaAdminEmails: Admin);

        // New email, no invite: neutral 202, but no email is sent.
        var stranger = NewClient(factory);
        Assert.Equal(HttpStatusCode.Accepted, (await stranger.PostAsJsonAsync(
            "/auth/request-link", new { email = "stranger@example.com" })).StatusCode);
        Assert.Null(factory.Email.LastCodeFor("stranger@example.com"));

        // Admin signs in without an invite (owner account unaffected).
        var admin = await SignInAsync(factory, Admin);
        var status = await admin.Client.GetFromJsonAsync<BetaStatus>("/api/beta/status");
        Assert.True(status!.IsAdmin);
        Assert.True(status.InviteOnly);

        // Existing account signs in again with no invite code.
        await SignInAsync(factory, Admin);
    }

    [Fact]
    public async Task Ring_reviewer_domain_bypasses_invite_only_without_admin_rights()
    {
        using var factory = new IdentityTestFactory(betaInviteOnly: true, betaAdminEmails: Admin);

        var reviewer = await SignInAsync(factory, "reviewer@certagent.developer.ring.com");
        var status = await reviewer.Client.GetFromJsonAsync<BetaStatus>("/api/beta/status");
        Assert.False(status!.IsAdmin);
        Assert.True(status.InviteOnly);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await reviewer.Client.GetAsync("/api/beta/admin/invites")).StatusCode);

        // Lookalike domains do not bypass.
        var lookalike = NewClient(factory);
        await lookalike.PostAsJsonAsync("/auth/request-link",
            new { email = "reviewer@certagent.developer.ring.com.evil.example" });
        Assert.Null(factory.Email.LastCodeFor("reviewer@certagent.developer.ring.com.evil.example"));
    }

    private sealed record BetaStatus(bool IsAdmin, bool InviteOnly, int MaxInvites);

    [Fact]
    public async Task Invite_is_email_bound_single_use_and_stored_hashed()
    {
        using var factory = new IdentityTestFactory(betaInviteOnly: true, betaAdminEmails: Admin);
        var admin = await SignInAsync(factory, Admin);
        var invite = await CreateInviteAsync(admin, "tester@example.com");
        Assert.StartsWith("/beta?code=", invite.InvitePath);

        // Stored hashed: raw code nowhere in the row.
        var row = await factory.WithDbAsync(db => db.BetaInvites.SingleAsync());
        Assert.NotEqual(invite.InviteCode, row.CodeHash);
        Assert.Equal(64, row.CodeHash.Length);

        // Wrong email with the right code: no sign-in email.
        var wrong = NewClient(factory);
        await wrong.PostAsJsonAsync("/auth/request-link",
            new { email = "other@example.com", inviteCode = invite.InviteCode });
        Assert.Null(factory.Email.LastCodeFor("other@example.com"));

        // Right email redeems at first sign-in.
        var tester = await SignInAsync(factory, "tester@example.com", invite.InviteCode);
        var redeemed = await factory.WithDbAsync(db => db.BetaInvites.SingleAsync());
        Assert.NotNull(redeemed.RedeemedAt);
        Assert.NotNull(redeemed.RedeemedHouseholdId);

        // Tester is not an admin.
        var status = await tester.Client.GetFromJsonAsync<BetaStatus>("/api/beta/status");
        Assert.False(status!.IsAdmin);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await tester.Client.GetAsync("/api/beta/admin/invites")).StatusCode);

        // Spent code cannot create another account.
        var reuse = NewClient(factory);
        await reuse.PostAsJsonAsync("/auth/request-link",
            new { email = "second@example.com", inviteCode = invite.InviteCode });
        Assert.Null(factory.Email.LastCodeFor("second@example.com"));

        // But the redeemed tester signs in again freely.
        await SignInAsync(factory, "tester@example.com");
    }

    [Fact]
    public async Task Cap_duplicate_and_revoke_freeing_a_slot()
    {
        using var factory = new IdentityTestFactory(
            betaInviteOnly: true, betaAdminEmails: Admin, betaMaxInvites: 2);
        var admin = await SignInAsync(factory, Admin);

        var first = await CreateInviteAsync(admin, "a@example.com");
        // Duplicate active invite for same email conflicts.
        Assert.Equal(HttpStatusCode.Conflict, (await admin.Client.SendAsync(
            Post("/api/beta/admin/invites", admin.Csrf, new { email = "a@example.com" }))).StatusCode);

        await CreateInviteAsync(admin, "b@example.com");
        // Cap reached.
        Assert.Equal(HttpStatusCode.Conflict, (await admin.Client.SendAsync(
            Post("/api/beta/admin/invites", admin.Csrf, new { email = "c@example.com" }))).StatusCode);

        var list = await admin.Client.GetFromJsonAsync<InviteList>("/api/beta/admin/invites");
        Assert.Equal(2, list!.SlotsUsed);
        Assert.Equal(2, list.MaxInvites);

        // Revoke frees a slot; revoked code no longer signs anyone in.
        Assert.Equal(HttpStatusCode.OK, (await admin.Client.SendAsync(
            Post($"/api/beta/admin/invites/{first.Id}/revoke", admin.Csrf))).StatusCode);
        var blocked = NewClient(factory);
        await blocked.PostAsJsonAsync("/auth/request-link",
            new { email = "a@example.com", inviteCode = first.InviteCode });
        Assert.Null(factory.Email.LastCodeFor("a@example.com"));

        await CreateInviteAsync(admin, "c@example.com");
    }

    [Fact]
    public async Task Feedback_is_household_scoped_and_admin_can_list_and_export()
    {
        using var factory = new IdentityTestFactory(betaInviteOnly: true, betaAdminEmails: Admin);
        var admin = await SignInAsync(factory, Admin);
        var invite = await CreateInviteAsync(admin, "tester@example.com");
        var tester = await SignInAsync(factory, "tester@example.com", invite.InviteCode);

        Assert.Equal(HttpStatusCode.OK, (await tester.Client.SendAsync(Post(
            "/api/beta/feedback", tester.Csrf,
            new { rating = 4, category = "confusing", message = "Share screen was unclear." }))).StatusCode);
        // Invalid feedback rejected.
        Assert.Equal(HttpStatusCode.BadRequest, (await tester.Client.SendAsync(Post(
            "/api/beta/feedback", tester.Csrf,
            new { rating = 9, category = "bug", message = "x" }))).StatusCode);
        // No CSRF, no submit.
        Assert.Equal(HttpStatusCode.Forbidden, (await tester.Client.PostAsJsonAsync(
            "/api/beta/feedback", new { rating = 5, category = "praise", message = "hi" })).StatusCode);

        var rows = await admin.Client.GetFromJsonAsync<List<FeedbackRow>>("/api/beta/admin/feedback");
        Assert.Single(rows!);
        Assert.Equal("tester@example.com", rows![0].Email);
        Assert.Equal(4, rows[0].Rating);

        var csv = await admin.Client.GetStringAsync("/api/beta/admin/feedback/export");
        Assert.Contains("tester@example.com", csv);
        Assert.Contains("Share screen was unclear.", csv);

        // Non-admin cannot read feedback.
        Assert.Equal(HttpStatusCode.Forbidden,
            (await tester.Client.GetAsync("/api/beta/admin/feedback")).StatusCode);
    }

    private sealed record FeedbackRow(Guid Id, string Email, int Rating, string Category, string Message);
}
