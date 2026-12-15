using System.Globalization;
using YAF.Core.Ids;

namespace YAF.Application.Processes;

/// <summary>The correlation keys a process manager declared in <c>Correlate</c>, by message type (<c>04</c> §9).</summary>
internal sealed class CorrelationMap
{
    private readonly Dictionary<Type, Func<object, object>> _keys;

    private CorrelationMap(Dictionary<Type, Func<object, object>> keys) => _keys = keys;

    public static CorrelationMap Build(Action<ICorrelationBuilder> correlate)
    {
        var builder = new Builder();
        correlate(builder);
        return new CorrelationMap(builder.Keys);
    }

    /// <summary>Gives the correlation key of <paramref name="message"/> as invariant text.</summary>
    /// <exception cref="InvalidOperationException">The message's type is not correlated, or its key is null.</exception>
    public string KeyOf(object message)
    {
        ArgumentNullException.ThrowIfNull(message);
        var type = message.GetType();
        if (!_keys.TryGetValue(type, out var read))
        {
            throw new InvalidOperationException($"The process manager does not correlate '{type.FullName}'. Declare it in Correlate.");
        }

        return read(message) switch
        {
            null => throw new InvalidOperationException($"The correlation key of '{type.FullName}' is null."),
            ITypedId id => id.Value.ToString("D", CultureInfo.InvariantCulture),
            IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture),
            var key => key.ToString() ?? throw new InvalidOperationException($"The correlation key of '{type.FullName}' is null."),
        };
    }

    private sealed class Builder : ICorrelationBuilder
    {
        public Dictionary<Type, Func<object, object>> Keys { get; } = [];

        public ICorrelationBuilder On<TMessage>(Func<TMessage, object> key)
            where TMessage : notnull
        {
            ArgumentNullException.ThrowIfNull(key);
            if (!Keys.TryAdd(typeof(TMessage), message => key((TMessage)message)))
            {
                throw new InvalidOperationException($"'{typeof(TMessage).FullName}' is correlated twice. Declare each message type once.");
            }

            return this;
        }
    }
}
