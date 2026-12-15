using System.Security.Claims;
using AppConstants = global::My.Shared.Constants.Constants;

namespace My.Shared.Rules;

/// <summary>
/// Contacts belong to Organizations. A CRM Editor can link any contact to a potential they can
/// edit, so "a potential uses it" is no real barrier to editing the contact — Editor on
/// Organizations is the actual gate.
/// </summary>
public static class CrmContactRules
{
    public static bool CanEdit(ClaimsPrincipal principal) =>
        AppConstants.Roles.HasScopedAccess(principal, AppConstants.Scopes.Organizations, AppConstants.Roles.Editor);
}
