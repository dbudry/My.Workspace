namespace My.Shared.Rules;

/// <summary>Threading is one level deep: a reply's parent must itself be a top-level comment.</summary>
public static class CrmDiscussionThreadRules
{
    public static bool CanReplyTo(string? parentsOwnParentId) => parentsOwnParentId == null;
}
