using System.ComponentModel.DataAnnotations;

namespace My.DAL.Models
{
    /// <summary>One user explicitly @ mentioned in one discussion comment. Always emailed immediately,
    /// independent of CrmFollow / CrmNotifyOnFollowedActivity — being tagged is its own channel.</summary>
    public class CrmDiscussionMention
    {
        public string CrmDiscussionId { get; set; } = null!;
        public CrmDiscussion Discussion { get; set; } = null!;

        [MaxLength(450)]
        public string UserId { get; set; } = null!;

        /// <summary>Set the first time the mentioned user opens the potential's Discussion tab after being tagged.</summary>
        public DateTimeOffset? ViewedAt { get; set; }
    }
}
