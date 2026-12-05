using System.ComponentModel.DataAnnotations;

namespace YAF.Persistence.EfCore.Paging;

/// <summary>Paging of list queries, from the section <c>Paging</c>.</summary>
public sealed class PagingOptions
{
    /// <summary>
    /// Gets or sets the largest number of rows one page returns (key <c>Paging:MaxLimit</c>). The default is 200. A list query clamps a
    /// larger limit to it.
    /// </summary>
    [Range(1, int.MaxValue)]
    public int MaxLimit { get; set; } = 200;
}
