using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using My.DAL.Data;

namespace My.Functions.Helpers;

/// <summary>
/// AuthMiddleware gives someone who has signed in but has not been added by an admin yet a fallback user id (their
/// Google subject) so <c>/api/users/provision</c> can run. That id is not an app user, so anything that writes a row
/// keyed on it — such as the per-user settings row — fails on the foreign key and surfaces as a 500. Endpoints that
/// create such rows check here first and answer <b>403</b> (authenticated, not permitted) instead, which is what the
/// SPA's handlers expect. See <see cref="Authorization.AuthGates"/> for the 401/403 split.
/// </summary>
internal static class ProvisionedUserGate
{
    /// <summary>True when <paramref name="userId"/> is a real application user.</summary>
    public static Task<bool> ExistsAsync(ApplicationDbContext db, string userId) =>
        db.Users.AsNoTracking().AnyAsync(u => u.Id == userId);

    /// <summary>Null when the caller is a real app user; otherwise the 403 the endpoint should return.</summary>
    public static async Task<IActionResult?> RequireAsync(ApplicationDbContext db, string userId) =>
        await ExistsAsync(db, userId) ? null : new StatusCodeResult(403);
}
