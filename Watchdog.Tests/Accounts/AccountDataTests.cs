using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Watchdog.Core.Accounts;
using Watchdog.Core.Domain;
using Watchdog.Infrastructure.Persistence;

namespace Watchdog.Tests.Accounts;

/// <summary>
/// Account export + self-service deletion: safe-fields-only ZIP, CSRF,
/// typed DELETE + emailed code, transactional completeness, session
/// invalidation, and cross-household isolation.
/// </summary>
public class AccountDataTests
{
    private static HttpClient NewClient(IdentityTestFactory f) =>
        f.CreateClient(new Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactoryClientOptions
        {
            HandleCookies = true,
            AllowAutoRedirect = false,
        });

    private sealed record SignedIn(HttpClient Client, string Csrf, Guid HouseholdId, Guid UserId);

    private static async Task<SignedIn> SignInAsync(IdentityTestFactory factory, string email)
    {
        var client = NewClient(factory);
        Assert.Equal(HttpStatusCode.Accepted,
            (await client.PostAsJsonAsync("/auth/request-link", new { email })).StatusCode);
        var code = factory.Email.LastCodeFor(email)!;
        var verify = await client.PostAsJsonAsync("/auth/verify-code", new { email, code });
        Assert.Equal(HttpStatusCode.OK, verify.StatusCode);
        var csrf = verify.Headers.GetValues("Set-Cookie")
            .First(c => c.StartsWith("wd_csrf=", StringComparison.Ordinal))
            .Split(';')[0]["wd_csrf=".Length..];
        var me = await client.GetFromJsonAsync<MeResponse>("/auth/me");
        return new SignedIn(client, Uri.UnescapeDataString(csrf), me!.HouseholdId, me.UserId);
    }

    private sealed record MeResponse(Guid UserId, Guid HouseholdId);

    private static HttpRequestMessage Post(string path, string csrf, object? body = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, path);
        request.Headers.Add("X-CSRF-Token", csrf);
        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }
        return request;
    }

    /// <summary>Seeds one household with a device, alert, media, push, and secrets.</summary>
    private static async Task SeedHouseholdAsync(
        IdentityTestFactory factory, Guid householdId, Guid userId,
        string deviceName, string secretMarker)
    {
        await factory.WithDbAsync(async db =>
        {
            var now = factory.Clock.UtcNow;
            var device = new Device
            {
                Id = Guid.NewGuid(), HouseholdId = householdId,
                RingDeviceId = $"ring-device-{secretMarker}", Name = deviceName,
                Kind = "camera", PowerType = PowerType.LinePowered,
                LastOnlineState = true, LastSeenAt = now,
            };
            var webhook = new WebhookEvent
            {
                Id = Guid.NewGuid(), ProviderEventId = $"provider-{secretMarker}",
                EventType = "motion_detected", DeviceId = device.Id,
                HouseholdId = householdId, ReceivedAt = now, EventTimeUtc = now,
                SubType = "human", RawPayloadHash = $"payload-hash-{secretMarker}",
                ProcessedAt = now,
            };
            var groupId = Guid.NewGuid();
            var alert = new Alert
            {
                Id = Guid.NewGuid(), HouseholdId = householdId, DeviceId = device.Id,
                WebhookEventId = webhook.Id, Score = 0.9, GroupId = groupId,
                CreatedAt = now,
            };
            db.Devices.Add(device);
            db.WebhookEvents.Add(webhook);
            db.WebhookOutbox.Add(new WebhookOutbox
            {
                Id = Guid.NewGuid(), WebhookEventId = webhook.Id,
                CreatedAt = now, ProcessedAt = now,
            });
            db.Alerts.Add(alert);
            db.HealthSamples.Add(new HealthSample
            {
                Id = Guid.NewGuid(), DeviceId = device.Id, SampledAt = now,
                OnlineState = true, SignalStrength = "good",
                Source = HealthSampleSource.Poll,
            });
            db.IncidentMedia.Add(new IncidentMedia
            {
                Id = Guid.NewGuid(), HouseholdId = householdId, GroupId = groupId,
                AlertId = alert.Id, DeviceId = device.Id, Kind = MediaKind.Snapshot,
                Status = IncidentMediaStatus.Ready, EventType = "motion_detected",
                EventAt = now, RequestedStartAt = now, ContentType = "image/jpeg",
                FileName = "snapshot.jpg", SizeBytes = 4, Sha256 = "abc",
                Data = new byte[] { 1, 2, 3, 4 },
                NextAttemptAt = now, DeadlineAt = now, CreatedAt = now,
                UpdatedAt = now, FetchedAt = now,
            });
            db.RingAccountLinks.Add(new RingAccountLink
            {
                Id = Guid.NewGuid(), HouseholdId = householdId,
                RingAccountId = $"ring-account-{secretMarker}",
                EncryptedAccessToken = $"access-token-{secretMarker}",
                EncryptedRefreshToken = $"refresh-token-{secretMarker}",
                TokenExpiresAt = now.AddHours(4), LinkedAt = now,
                ClaimStatus = ClaimStatus.Claimed,
            });
            db.PushSubscriptions.Add(new PushSubscription
            {
                Id = Guid.NewGuid(), HouseholdId = householdId, UserId = userId,
                Endpoint = $"https://push.example/{secretMarker}",
                P256dh = $"p256dh-{secretMarker}", Auth = $"auth-{secretMarker}",
                CreatedAt = now, UpdatedAt = now,
            });
            db.NotificationPreferences.Add(new NotificationPreference
            {
                HouseholdId = householdId, UpdatedAt = now,
            });
            db.NotificationSnoozes.Add(new NotificationSnooze
            {
                Id = Guid.NewGuid(), HouseholdId = householdId, DeviceId = null,
                StartsAt = now, EndsAt = now.AddMinutes(30), CreatedAt = now,
            });
            await db.SaveChangesAsync();
            return true;
        });
    }

    [Fact]
    public async Task Export_requires_session_and_csrf()
    {
        using var factory = new IdentityTestFactory();
        var anon = NewClient(factory);
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await anon.PostAsync("/api/account/export", null)).StatusCode);

        var user = await SignInAsync(factory, "csrf@example.com");
        // Signed in but no CSRF header.
        Assert.Equal(HttpStatusCode.Forbidden,
            (await user.Client.PostAsync("/api/account/export", null)).StatusCode);
    }

    [Fact]
    public async Task Export_zip_has_safe_contents_media_and_no_secrets_or_other_household()
    {
        using var factory = new IdentityTestFactory();
        var a = await SignInAsync(factory, "export-a@example.com");
        var b = await SignInAsync(factory, "export-b@example.com");
        await SeedHouseholdAsync(factory, a.HouseholdId, a.UserId, "Front Cam", "aaa-secret");
        await SeedHouseholdAsync(factory, b.HouseholdId, b.UserId, "Other House Cam", "bbb-secret");

        var response = await a.Client.SendAsync(Post("/api/account/export", a.Csrf));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("application/zip", response.Content.Headers.ContentType?.MediaType);

        using var zip = new ZipArchive(
            new MemoryStream(await response.Content.ReadAsByteArrayAsync()));
        var names = zip.Entries.Select(e => e.FullName).ToList();
        Assert.Contains("manifest.json", names);
        Assert.Contains("account.json", names);
        Assert.Contains("devices.json", names);
        Assert.Contains("alerts.json", names);
        Assert.Contains("incidents.json", names);
        Assert.Contains("health-samples.json", names);
        Assert.Contains(names, n => n.StartsWith("vault-media/", StringComparison.Ordinal)
            && n.EndsWith("snapshot.jpg", StringComparison.Ordinal));

        var text = new StringBuilder();
        foreach (var entry in zip.Entries.Where(e => e.FullName.EndsWith(".json")))
        {
            using var reader = new StreamReader(entry.Open());
            text.Append(await reader.ReadToEndAsync());
        }
        var all = text.ToString();
        Assert.Contains("export-a@example.com", all);
        Assert.Contains("Front Cam", all);
        Assert.Contains("motion_detected", all);
        // No secrets, no Ring identifiers, no other household.
        Assert.DoesNotContain("aaa-secret", all);
        Assert.DoesNotContain("bbb-secret", all);
        Assert.DoesNotContain("Other House Cam", all);
        Assert.DoesNotContain("export-b@example.com", all);

        var media = zip.Entries.Single(e =>
            e.FullName.StartsWith("vault-media/", StringComparison.Ordinal));
        using var mediaStream = new MemoryStream();
        await media.Open().CopyToAsync(mediaStream);
        Assert.Equal(new byte[] { 1, 2, 3, 4 }, mediaStream.ToArray());
    }

    [Fact]
    public async Task Delete_rejects_incomplete_confirmation_and_wrong_code()
    {
        using var factory = new IdentityTestFactory();
        var user = await SignInAsync(factory, "keep@example.com");
        await SeedHouseholdAsync(factory, user.HouseholdId, user.UserId, "Keep Cam", "keep");

        var requestCode = await user.Client.SendAsync(
            Post("/api/account/delete/request-code", user.Csrf));
        Assert.Equal(HttpStatusCode.Accepted, requestCode.StatusCode);
        var code = factory.Email.LastDeletionCodeFor("keep@example.com")!;
        var wrong = ((int.Parse(code) + 1) % 1_000_000).ToString("D6");

        var badConfirmation = await user.Client.SendAsync(Post(
            "/api/account/delete", user.Csrf, new { confirmation = "delete", code }));
        Assert.Equal(HttpStatusCode.BadRequest, badConfirmation.StatusCode);

        var badCode = await user.Client.SendAsync(Post(
            "/api/account/delete", user.Csrf,
            new { confirmation = "DELETE", code = wrong }));
        Assert.Equal(HttpStatusCode.BadRequest, badCode.StatusCode);

        // Nothing deleted; session still works.
        Assert.Equal(HttpStatusCode.OK, (await user.Client.GetAsync("/auth/me")).StatusCode);
        await factory.WithDbAsync(async db =>
        {
            Assert.Equal(1, await db.Households.CountAsync(h => h.Id == user.HouseholdId));
            Assert.Equal(1, await db.Devices.CountAsync(d => d.HouseholdId == user.HouseholdId));
            return true;
        });
    }

    [Fact]
    public async Task Delete_removes_everything_scoped_and_invalidates_session()
    {
        using var factory = new IdentityTestFactory();
        var a = await SignInAsync(factory, "gone@example.com");
        var b = await SignInAsync(factory, "stays@example.com");
        await SeedHouseholdAsync(factory, a.HouseholdId, a.UserId, "Gone Cam", "gone");
        await SeedHouseholdAsync(factory, b.HouseholdId, b.UserId, "Stays Cam", "stays");

        Assert.Equal(HttpStatusCode.Accepted, (await a.Client.SendAsync(
            Post("/api/account/delete/request-code", a.Csrf))).StatusCode);
        var code = factory.Email.LastDeletionCodeFor("gone@example.com")!;

        var deleted = await a.Client.SendAsync(Post(
            "/api/account/delete", a.Csrf, new { confirmation = "DELETE", code }));
        Assert.Equal(HttpStatusCode.OK, deleted.StatusCode);
        Assert.Contains(deleted.Headers.GetValues("Set-Cookie"),
            c => c.StartsWith("wd_session=;", StringComparison.Ordinal)
                || c.StartsWith("wd_session=; ", StringComparison.Ordinal)
                || c.Contains("expires=Thu, 01 Jan 1970", StringComparison.OrdinalIgnoreCase));

        // Session invalidated.
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await a.Client.GetAsync("/auth/me")).StatusCode);
        // Other household untouched and still signed in.
        Assert.Equal(HttpStatusCode.OK, (await b.Client.GetAsync("/auth/me")).StatusCode);

        await factory.WithDbAsync(async db =>
        {
            Assert.Equal(0, await db.Users.CountAsync(u => u.Id == a.UserId));
            Assert.Equal(0, await db.Households.CountAsync(h => h.Id == a.HouseholdId));
            Assert.Equal(0, await db.HouseholdMembers.CountAsync(m => m.HouseholdId == a.HouseholdId));
            Assert.Equal(0, await db.UserSessions.CountAsync(s => s.UserId == a.UserId));
            Assert.Equal(0, await db.MagicLinkTokens.CountAsync(t => t.Email == "gone@example.com"));
            Assert.Equal(0, await db.Devices.CountAsync(d => d.HouseholdId == a.HouseholdId));
            Assert.Equal(0, await db.Alerts.CountAsync(x => x.HouseholdId == a.HouseholdId));
            Assert.Equal(0, await db.IncidentMedia.CountAsync(m => m.HouseholdId == a.HouseholdId));
            Assert.Equal(0, await db.RingAccountLinks.CountAsync(l => l.HouseholdId == a.HouseholdId));
            Assert.Equal(0, await db.PushSubscriptions.CountAsync(p => p.HouseholdId == a.HouseholdId));
            Assert.Equal(0, await db.NotificationSnoozes.CountAsync(s => s.HouseholdId == a.HouseholdId));
            Assert.Equal(0, await db.WebhookEvents.CountAsync(e => e.HouseholdId == a.HouseholdId));
            Assert.Equal(0, await db.AccountDeletionCodes.CountAsync(c => c.UserId == a.UserId));

            Assert.Equal(1, await db.Users.CountAsync(u => u.Id == b.UserId));
            Assert.Equal(1, await db.Devices.CountAsync(d => d.HouseholdId == b.HouseholdId));
            Assert.Equal(1, await db.IncidentMedia.CountAsync(m => m.HouseholdId == b.HouseholdId));

            var audit = await db.AccountDeletionAudits.SingleAsync();
            Assert.Equal(1, audit.DeviceCount);
            Assert.Equal(1, audit.AlertCount);
            Assert.Equal(1, audit.MediaCount);
            return true;
        });
    }

    [Fact]
    public async Task Non_member_cannot_request_code_or_delete()
    {
        using var factory = new IdentityTestFactory();
        var owner = await SignInAsync(factory, "owner@example.com");
        var outsider = await SignInAsync(factory, "outsider@example.com");

        using var scope = factory.Services.CreateScope();
        var service = scope.ServiceProvider.GetRequiredService<IAccountDataService>();
        Assert.Equal(DeletionCodeOutcome.NotOwner,
            await service.RequestDeletionCodeAsync(outsider.UserId, owner.HouseholdId));
        Assert.Equal(AccountDeletionOutcome.NotOwner,
            await service.DeleteAccountAsync(
                outsider.UserId, owner.HouseholdId, "DELETE", "123456"));
        Assert.Null(await service.GetExportAsync(outsider.UserId, owner.HouseholdId));
    }
}
