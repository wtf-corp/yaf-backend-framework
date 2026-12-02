namespace YAF.Application.Security;

/// <summary>What became of the operation a security event records.</summary>
public enum SecurityEventOutcome
{
    /// <summary>The operation went ahead.</summary>
    Success,

    /// <summary>A control refused the operation.</summary>
    Denied,

    /// <summary>The operation failed for another reason, such as an invalid token.</summary>
    Failure,
}
