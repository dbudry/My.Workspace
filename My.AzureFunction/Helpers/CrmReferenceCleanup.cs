using Microsoft.EntityFrameworkCore;
using My.DAL.Data;

namespace My.Functions.Helpers;

/// <summary>
/// Clears CRM links (the main contact and the additional contacts) before an organization or contact row is removed.
/// Potential.OrganizationId is ON DELETE SET NULL. ContactId is not a foreign key,
/// so it has to be cleared here or the deal keeps an id that no longer exists.
/// </summary>
public static class CrmReferenceCleanup
{
    public static async Task UnlinkOrganizationAsync(
        ApplicationDbContext db,
        string organizationId,
        CancellationToken cancellationToken = default)
    {
        // The department link has no foreign key, so a deal in this organization keeps no stale department id.
        await db.Potentials
            .Where(p => p.OrganizationId == organizationId && p.DepartmentId != null)
            .ExecuteUpdateAsync(s => s.SetProperty(p => p.DepartmentId, (string?)null), cancellationToken);

        var contactIds = await db.Contacts.AsNoTracking()
            .Where(c => c.OrganizationId == organizationId)
            .Select(c => c.ContactId)
            .ToListAsync(cancellationToken);

        if (contactIds.Count > 0)
        {
            await db.PotentialContacts
                .Where(link => contactIds.Contains(link.ContactId))
                .ExecuteDeleteAsync(cancellationToken);
            await db.Potentials
                .Where(o => o.ContactId != null && contactIds.Contains(o.ContactId))
                .ExecuteUpdateAsync(
                    s => s.SetProperty(o => o.ContactId, (string?)null),
                    cancellationToken);
        }
    }

    public static Task UnlinkDepartmentAsync(
        ApplicationDbContext db,
        string departmentId,
        CancellationToken cancellationToken = default) =>
        db.Potentials
            .Where(p => p.DepartmentId == departmentId)
            .ExecuteUpdateAsync(s => s.SetProperty(p => p.DepartmentId, (string?)null), cancellationToken);

    public static async Task UnlinkContactAsync(
        ApplicationDbContext db,
        string contactId,
        CancellationToken cancellationToken = default)
    {
        await db.PotentialContacts
            .Where(link => link.ContactId == contactId)
            .ExecuteDeleteAsync(cancellationToken);
        await db.Potentials
            .Where(o => o.ContactId == contactId)
            .ExecuteUpdateAsync(
                s => s.SetProperty(o => o.ContactId, (string?)null),
                cancellationToken);
    }
}
