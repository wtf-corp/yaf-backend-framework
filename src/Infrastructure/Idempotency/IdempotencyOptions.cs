using System.ComponentModel.DataAnnotations;

namespace YAF.Infrastructure.Idempotency;

/// <summary>The settings of idempotent commands, bound from the section <c>Idempotency</c> when a host calls <c>AddYafIdempotency</c> (<c>10</c> §2; <c>04</c> §6).</summary>
public sealed class IdempotencyOptions
{
    /// <summary>
    /// Gets or sets how long the stored result of an idempotent command is kept, and its key refused for another request (key
    /// <c>Idempotency:Retention</c>). The default is 24 hours; a positive time span.
    /// </summary>
    [Range(typeof(TimeSpan), "00:00:00.001", "10675199.02:48:05.4775807")]
    public TimeSpan Retention { get; set; } = TimeSpan.FromHours(24);
}
