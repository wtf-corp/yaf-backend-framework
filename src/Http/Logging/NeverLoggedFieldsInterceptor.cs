using Microsoft.AspNetCore.HttpLogging;

namespace YAF.Http.Logging;

// Takes the bodies and the query string out of every request's HTTP logging, also when endpoint metadata (HttpLoggingAttribute,
// WithHttpLogging) asks for them, which would otherwise override HttpLoggingOptions (12 §2 rule 9). The response callback disables the
// bodies again, so that nothing buffered is logged.
internal sealed class NeverLoggedFieldsInterceptor : IHttpLoggingInterceptor
{
    public ValueTask OnRequestAsync(HttpLoggingInterceptorContext logContext)
    {
        logContext.Disable(YafHttpLoggingExtensions.NeverLogged);
        return ValueTask.CompletedTask;
    }

    public ValueTask OnResponseAsync(HttpLoggingInterceptorContext logContext)
    {
        logContext.Disable(YafHttpLoggingExtensions.NeverLogged);
        return ValueTask.CompletedTask;
    }
}
