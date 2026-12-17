namespace My.Shared.Rules;

/// <summary>An account is an organization, or a department inside one, shown as "Sample Org - Planning".</summary>
public static class AccountNameRules
{
    public const string Separator = " - ";

    public static string? Compose(string? organizationName, string? departmentName)
    {
        if (string.IsNullOrWhiteSpace(organizationName))
            return null;
        return string.IsNullOrWhiteSpace(departmentName)
            ? organizationName
            : organizationName + Separator + departmentName;
    }
}
