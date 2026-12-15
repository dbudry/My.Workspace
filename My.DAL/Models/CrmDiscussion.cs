using System.ComponentModel.DataAnnotations;

namespace My.DAL.Models
{
    /// <summary>A comment on a potential. The stage is a snapshot from the moment it was posted.</summary>
    public class CrmDiscussion
    {
        public string CrmDiscussionId { get; set; } = null!;

        public string PotentialId { get; set; } = null!;
        public Potential? Potential { get; set; }

        public string CrmStageId { get; set; } = null!;
        public CrmStage? Stage { get; set; }

        [MaxLength(450)]
        public string AuthorUserId { get; set; } = null!;

        public DateTimeOffset CreatedAt { get; set; }

        [Required, MaxLength(500)]
        public string Message { get; set; } = null!;

        /// <summary>Null = a top-level comment. Set = a reply; the parent must itself be top-level (one level only).</summary>
        public string? ParentCrmDiscussionId { get; set; }
        public CrmDiscussion? Parent { get; set; }

        /// <summary>Flagged by the author as needing a look.</summary>
        public bool NeedsAttention { get; set; }

        public ICollection<CrmDiscussionMention> Mentions { get; set; } = new List<CrmDiscussionMention>();
    }
}
