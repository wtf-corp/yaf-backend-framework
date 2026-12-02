namespace YAF.Application.Security;

/// <summary>How serious a security event is; it decides the level of its log record.</summary>
public enum SecurityEventSeverity
{
    /// <summary>A fact worth keeping, such as an elevation that started; logged as <c>Information</c>.</summary>
    Information,

    /// <summary>A refused or suspicious attempt, such as a denied request; logged as <c>Warning</c>.</summary>
    Warning,

    /// <summary>A breach of an integrity or isolation guarantee, such as a tenant violation; logged as <c>Critical</c>.</summary>
    Critical,
}
