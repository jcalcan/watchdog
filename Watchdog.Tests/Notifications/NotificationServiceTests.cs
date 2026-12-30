using Watchdog.Core.Domain;
using Watchdog.Core.Notifications;

namespace Watchdog.Tests.Notifications;

/// <summary>Pure-logic tests for quiet-hours evaluation, filtering, and the safe summary.</summary>
public class NotificationServiceTests
{
    private static NotificationPreference Pref(TimeOnly? start, TimeOnly? end, string tz = "UTC") => new()
    {
        HouseholdId = Guid.NewGuid(),
        EmailAlertsEnabled = true,
        QuietHoursStart = start,
        QuietHoursEnd = end,
        QuietHoursTimeZone = tz,
    };

    [Fact]
    public void No_window_is_never_quiet()
    {
        var pref = Pref(null, null);
        Assert.False(NotificationService.IsInQuietHours(pref, DateTimeOffset.Parse("2026-12-20T03:00:00Z")));
    }

    [Theory]
    [InlineData("2026-12-20T22:00:00Z", true)]  // exactly start -> inside
    [InlineData("2026-12-20T23:30:00Z", true)]  // within wrap
    [InlineData("2026-12-20T06:59:00Z", true)]  // just before end -> inside
    [InlineData("2026-12-20T07:00:00Z", false)] // exactly end -> outside
    [InlineData("2026-12-20T12:00:00Z", false)] // midday -> outside
    public void Wrapping_window_boundary(string instant, bool expected)
    {
        var pref = Pref(new TimeOnly(22, 0), new TimeOnly(7, 0));
        Assert.Equal(expected, NotificationService.IsInQuietHours(pref, DateTimeOffset.Parse(instant)));
    }

    [Theory]
    [InlineData("2026-12-20T00:59:00Z", false)] // before start
    [InlineData("2026-12-20T01:00:00Z", true)]  // exactly start
    [InlineData("2026-12-20T05:59:00Z", true)]  // within
    [InlineData("2026-12-20T06:00:00Z", false)] // exactly end -> outside
    public void Non_wrapping_window_boundary(string instant, bool expected)
    {
        var pref = Pref(new TimeOnly(1, 0), new TimeOnly(6, 0));
        Assert.Equal(expected, NotificationService.IsInQuietHours(pref, DateTimeOffset.Parse(instant)));
    }

    [Fact]
    public void Timezone_is_respected()
    {
        // 22:00–07:00 in America/Chicago (UTC-6 in December). 03:00 UTC = 21:00 CST
        // (outside); 05:00 UTC = 23:00 CST (inside).
        var pref = Pref(new TimeOnly(22, 0), new TimeOnly(7, 0), "America/Chicago");
        Assert.False(NotificationService.IsInQuietHours(pref, DateTimeOffset.Parse("2026-12-20T03:00:00Z")));
        Assert.True(NotificationService.IsInQuietHours(pref, DateTimeOffset.Parse("2026-12-20T05:00:00Z")));
    }

    [Fact]
    public void Invalid_timezone_fails_safe_to_utc_without_throwing()
    {
        var pref = Pref(new TimeOnly(1, 0), new TimeOnly(6, 0), "Not/AZone");
        // Evaluated in UTC: 03:00Z is inside 01:00–06:00.
        Assert.True(NotificationService.IsInQuietHours(pref, DateTimeOffset.Parse("2026-12-20T03:00:00Z")));
    }

    [Fact]
    public void Event_type_filter_parses_and_empty_means_no_filter()
    {
        Assert.Null(NotificationService.ParseNotifiableTypes(new NotificationPreference { MinEventTypesCsv = null }));
        Assert.Null(NotificationService.ParseNotifiableTypes(new NotificationPreference { MinEventTypesCsv = "" }));
        var set = NotificationService.ParseNotifiableTypes(
            new NotificationPreference { MinEventTypesCsv = "motion_detected, button_press" });
        Assert.NotNull(set);
        Assert.Contains("motion_detected", set!);
        Assert.Contains("button_press", set);
    }

    [Fact]
    public void Summary_uses_safe_fields_only()
    {
        var alerts = new List<NotificationAlert>
        {
            new(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "Backdoor", "motion_detected", "human",
                DateTimeOffset.Parse("2026-12-20T12:00:30Z")),
            new(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "Indoor cam", "contact_sensor_faulted", null,
                DateTimeOffset.Parse("2026-12-20T12:00:00Z")),
        };
        var (subject, body) = NotificationService.ComposeSummary(alerts, "https://watchdog.example/app");

        Assert.Contains("2 events", subject);
        Assert.Contains("Backdoor", body);
        Assert.Contains("Indoor cam", body);
        Assert.Contains("Motion", body);
        Assert.Contains("Contact opened", body);
        Assert.Contains("https://watchdog.example/app", body);
        Assert.Contains("not endorsed by Ring", body);
        // The newest time is used in the header.
        Assert.Contains("2026-12-20 12:00", body);
    }
}
