namespace YAF.Application.Errors;

/// <summary>
/// Thrown by a read model when the cursor of a list is forged or belongs to another list, for example one with another sort. The exception
/// boundary of the pipeline turns it into a failure with <see cref="ApplicationErrors.InvalidCursor"/>.
/// </summary>
public sealed class InvalidCursorException : Exception
{
    /// <summary>Creates the exception with a default message.</summary>
    public InvalidCursorException()
        : base("The cursor does not belong to this list.")
    {
    }

    /// <summary>Creates the exception with a message.</summary>
    /// <param name="message">The message; it must not contain the cursor or the values it holds.</param>
    public InvalidCursorException(string message)
        : base(message)
    {
    }

    /// <summary>Creates the exception with a message and the exception that caused it.</summary>
    /// <param name="message">The message; it must not contain the cursor or the values it holds.</param>
    /// <param name="innerException">The exception raised while reading the cursor.</param>
    public InvalidCursorException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
