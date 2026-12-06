using System.ComponentModel.DataAnnotations;

namespace YAF.Application.Pipeline;

/// <summary>The settings of the request pipeline, read from the keys under <c>Yaf:Pipeline</c>.</summary>
public sealed class PipelineOptions
{
    /// <summary>
    /// Gets or sets how long a request without <see cref="TimeoutAttribute"/> may run before the timeout step cancels it (key
    /// <c>Yaf:Pipeline:DefaultTimeout</c>, a time span such as <c>00:00:30</c>). Unset, which is the default, such a request has no limit; a
    /// value that is not a positive time span of at most 49.17:02:47 (about 49 days) fails startup.
    /// </summary>
    [Range(typeof(TimeSpan), "00:00:00.001", "49.17:02:47")]
    public TimeSpan? DefaultTimeout { get; set; }
}
