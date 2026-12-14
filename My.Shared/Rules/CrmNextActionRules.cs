namespace My.Shared.Rules;

/// <summary>
/// A potential can carry one next action with a due date. Closed potentials never show as overdue.
/// </summary>
public static class CrmNextActionRules
{
    public const int TextMaxLength = 200;

    public static bool IsOverdue(DateTime? dueDate, string? stageOutcome, DateTime today) =>
        dueDate.HasValue
        && !CrmStageRules.IsClosed(stageOutcome)
        && dueDate.Value.Date < today.Date;
}
