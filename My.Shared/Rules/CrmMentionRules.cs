using My.Shared.Dtos.Crm;

namespace My.Shared.Rules;

/// <summary>
/// Filters the active CRM-role users shown after an "@" is typed into a discussion
/// comment, narrowing as more of the name is typed.
/// </summary>
public static class CrmMentionRules
{
    public static IReadOnlyList<CrmUserDto> FilterUsers(IEnumerable<CrmUserDto> users, string? query)
    {
        if (string.IsNullOrWhiteSpace(query))
            return users.OrderBy(user => user.Name, StringComparer.OrdinalIgnoreCase).ToList();

        return users
            .Where(user => user.Name.Contains(query, StringComparison.OrdinalIgnoreCase))
            .OrderBy(user => user.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }
}
