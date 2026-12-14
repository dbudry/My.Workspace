using System.Security.Claims;
using My.Functions;
using My.Shared.Constants;
using Xunit;

namespace My.Tests.Rules;

/// <summary>
/// Covers two guards in <c>CrmFunction.Actions.cs</c>/<c>CrmFunction.Report.cs</c> that had no
/// tests: editing a contact needs Organizations Editor (CrmFunction.Actions.cs:154), and the
/// dashboard's "today" query parameter is only trusted within a day of UTC
/// (CrmFunction.Report.cs:183-189, exposed as <c>internal</c> for this test).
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

        Assert.False(Constants.Roles.HasScopedAccess(principal, Constants.Scopes.Organizations, Constants.Roles.Editor));
    }

    [Fact]
    public void An_organizations_editor_can_edit_a_contact()
    {
        var principal = Authenticated(
            Constants.Roles.Scoped(Constants.Roles.Editor, Constants.Scopes.Crm),
            Constants.Roles.Scoped(Constants.Roles.Editor, Constants.Scopes.Organizations));

        Assert.True(Constants.Roles.HasScopedAccess(principal, Constants.Scopes.Organizations, Constants.Roles.Editor));
    }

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
