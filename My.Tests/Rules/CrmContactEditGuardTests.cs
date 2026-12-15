using System.Security.Claims;
using My.Functions;
using My.Shared.Constants;
using My.Shared.Rules;
using Xunit;

namespace My.Tests.Rules;

/// <summary>
/// Covers two guards that had no tests: editing a contact needs Organizations Editor
/// (<see cref="CrmContactRules.CanEdit"/>, the same method <c>CrmFunction.Actions.cs</c> and
/// <c>Potential.razor.cs</c> call, so a wrong answer out of this method is caught at both call
/// sites — but removing the call to it from either site is not caught here, since this test
/// calls the helper directly, not the function or the component; no HttpRequestData/
/// ClaimsPrincipal test harness exists in this repo to close that gap), and the dashboard's
/// "today" query parameter is only trusted within a day of UTC (<c>CrmFunction.Report.cs</c>,
/// exposed as <c>internal</c> for this test).
/// </summary>
public class CrmContactEditGuardTests
{
    private static ClaimsPrincipal Authenticated(params string[] roles)
    {
        var claims = new List<Claim> { new(Constants.Claims.UserId, "user-1") };
        claims.AddRange(roles.Select(r => new Claim(ClaimTypes.Role, r)));
        return new ClaimsPrincipal(new ClaimsIdentity(claims, authenticationType: "Test"));
    }

    [Fact]
    public void A_crm_editor_alone_cannot_edit_a_contact()
    {
        var principal = Authenticated(Constants.Roles.Scoped(Constants.Roles.Editor, Constants.Scopes.Crm));

        Assert.False(CrmContactRules.CanEdit(principal));
    }

    [Fact]
    public void An_organizations_editor_can_edit_a_contact()
    {
        var principal = Authenticated(
            Constants.Roles.Scoped(Constants.Roles.Editor, Constants.Scopes.Crm),
            Constants.Roles.Scoped(Constants.Roles.Editor, Constants.Scopes.Organizations));

        Assert.True(CrmContactRules.CanEdit(principal));
    }

    [Fact]
    public void An_unauthenticated_caller_cannot_edit_a_contact() =>
        Assert.False(CrmContactRules.CanEdit(new ClaimsPrincipal(new ClaimsIdentity())));

    [Theory]
    [InlineData(null, false)]
    [InlineData("", false)]
    [InlineData("not-a-date", false)]
    [InlineData("2026/11/12", false)]
    public void A_blank_or_malformed_today_is_rejected(string? value, bool expectDate) =>
        Assert.Equal(expectDate, CrmFunctions.TryReadToday(value).HasValue);

    [Fact]
    public void Todays_utc_date_is_accepted()
    {
        var today = DateTime.UtcNow.Date;
        Assert.Equal(today, CrmFunctions.TryReadToday(today.ToString("yyyy-MM-dd")));
    }

    [Fact]
    public void A_date_more_than_a_day_from_utc_is_rejected()
    {
        var farOff = DateTime.UtcNow.Date.AddDays(5).ToString("yyyy-MM-dd");
        Assert.Null(CrmFunctions.TryReadToday(farOff));
    }
}
