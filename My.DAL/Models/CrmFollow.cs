using System.ComponentModel.DataAnnotations;

namespace My.DAL.Models
{
    /// <summary>
    /// One user's explicit choice to follow or unfollow one potential. Only a row when the
    /// choice differs from what the user's effective default would otherwise give — see
    /// <c>CrmFollowRules.EffectiveFollow</c>. No FK on <see cref="UserId"/>, same convention as
    /// <see cref="Potential.OwnerUserId"/>: deleting a user leaves this unchanged.
    /// </summary>
    public class CrmFollow
    {
        public string PotentialId { get; set; } = null!;
        public Potential Potential { get; set; } = null!;

        [MaxLength(450)]
        public string UserId { get; set; } = null!;

        public bool IsFollowing { get; set; }
    }
}
