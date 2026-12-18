using Microsoft.EntityFrameworkCore;
using My.Functions;
using My.Functions.Helpers;
using My.Shared.Dtos.GoogleCalendar;
using My.Shared.Dtos.UserSettings;
using Xunit;
using static My.Tests.Integration.EndpointHarness;

namespace My.Tests.Integration;

/// <summary>
/// Someone who has signed in but has not been added by an admin has only a fallback user id (the Google subject).
/// Endpoints that create a per-user settings row must answer 403 for them — not fail on the foreign key and return
/// a 500 — and must not leave a row behind.
/// </summary>
public class UnprovisionedUserEndToEndTests
{
    private static TestUser Unprovisioned() =>
        new(Guid.NewGuid().ToString(), "Not Added", $"not.added.{Guid.NewGuid():N}"[..20] + "@example.com", Array.Empty<string>());

    private static async Task<bool> HasSettingsRowAsync(EndpointHarness harness, string userId)
    {
        await using var db = harness.NewDb();
        return await db.UserSettings.AnyAsync(s => s.UserId == userId);
    }

    [SqlServerFact]
    public async Task Reading_settings_as_a_person_who_is_not_added_yet_is_403_and_creates_nothing()
    {
        await using var harness = new EndpointHarness();
        var nobody = Unprovisioned();

        var result = await harness.CallAsync<UserSettingsFunctions>("GetUserSettings", nobody, "GET", "/api/usersettings");

        Assert.Equal(403, result.Status);
        Assert.False(await HasSettingsRowAsync(harness, nobody.Id));
    }

    [SqlServerFact]
    public async Task Saving_settings_as_a_person_who_is_not_added_yet_is_403_and_creates_nothing()
    {
        await using var harness = new EndpointHarness();
        var nobody = Unprovisioned();

        var result = await harness.CallAsync<UserSettingsFunctions>(
            "UpdateUserSettings", nobody, "PUT", "/api/usersettings", new UpdateUserSettingsDto());

        Assert.Equal(403, result.Status);
        Assert.False(await HasSettingsRowAsync(harness, nobody.Id));
    }

    [SqlServerFact]
    public async Task Connecting_drive_as_a_person_who_is_not_added_yet_is_403_before_google_is_contacted()
    {
        await using var harness = new EndpointHarness();
        var nobody = Unprovisioned();

        var result = await harness.CallAsync<GoogleDriveFunction>(
            "CompleteGoogleDriveCallback", nobody, "POST", "/api/googledrive/callback",
            new GoogleCalendarCallbackDto { Code = "one-time-code", RedirectUri = "http://localhost:7047/settings" });

        Assert.Equal(403, result.Status);
        Assert.False(await HasSettingsRowAsync(harness, nobody.Id));
    }

    [SqlServerFact]
    public async Task An_added_person_still_gets_their_settings_created_on_first_read()
    {
        await using var harness = new EndpointHarness();
        var added = await harness.CreateUserAsync("Added Person");
        Assert.False(await HasSettingsRowAsync(harness, added.Id));

        var result = await harness.CallAsync<UserSettingsFunctions>("GetUserSettings", added, "GET", "/api/usersettings");

        Assert.Equal(200, result.Status);
        Assert.True(await HasSettingsRowAsync(harness, added.Id));
    }

    [SqlServerFact]
    public async Task An_added_person_can_save_settings_on_first_write()
    {
        await using var harness = new EndpointHarness();
        var added = await harness.CreateUserAsync("Added Writer");

        var result = await harness.CallAsync<UserSettingsFunctions>(
            "UpdateUserSettings", added, "PUT", "/api/usersettings", new UpdateUserSettingsDto());

        Assert.Equal(200, result.Status);
        Assert.True(await HasSettingsRowAsync(harness, added.Id));
    }

    [SqlServerFact]
    public async Task The_gate_tells_real_users_from_fallback_ids()
    {
        await using var harness = new EndpointHarness();
        var added = await harness.CreateUserAsync("Gate Check");
        await using var db = harness.NewDb();

        Assert.True(await ProvisionedUserGate.ExistsAsync(db, added.Id));
        Assert.Null(await ProvisionedUserGate.RequireAsync(db, added.Id));
        Assert.False(await ProvisionedUserGate.ExistsAsync(db, "google-sub-not-a-user"));
        var denied = await ProvisionedUserGate.RequireAsync(db, "google-sub-not-a-user");
        Assert.IsType<Microsoft.AspNetCore.Mvc.StatusCodeResult>(denied);
        Assert.Equal(403, ((Microsoft.AspNetCore.Mvc.StatusCodeResult)denied!).StatusCode);
    }
}
