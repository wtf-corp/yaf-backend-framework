using System.Diagnostics.Metrics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using YAF.Application.Configuration;

namespace YAF.Application.Security;

/// <summary>
/// Refuses to start when security events could not be recorded or would skip a sink (<c>09</c> §1 S3): the host lacks an
/// <see cref="ILoggerFactory"/> or an <see cref="IMeterFactory"/>, or registers an <see cref="ISecurityEventSink"/> while the default recorder,
/// which calls no sink, is the one registered. Reports every such problem together.
/// </summary>
/// <remarks>It runs with every other <see cref="IStartupCheck"/> before any hosted service starts, as <c>HandlerStartupCheck</c> does.</remarks>
internal sealed class SecurityEventStartupCheck(IServiceProviderIsService services, IServiceScopeFactory scopes) : IStartupCheck
{
    public string Name => "security-events";

    public ValueTask<StartupCheckResult> RunAsync(CancellationToken ct) => ValueTask.FromResult(Check());

    private StartupCheckResult Check()
    {
        var problems = new List<string>();
        if (!services.IsService(typeof(ILoggerFactory)))
        {
            problems.Add("Security events cannot be logged: no ILoggerFactory is registered. Call services.AddLogging(), or build the host with a .NET host builder.");
        }

        if (!services.IsService(typeof(IMeterFactory)))
        {
            problems.Add("Security events cannot be counted: no IMeterFactory is registered. Call services.AddMetrics(), or build the host with a .NET host builder.");
        }

        if (problems.Count == 0 && services.IsService(typeof(ISecurityEventSink)) && RecorderIsDefault())
        {
            problems.Add("An ISecurityEventSink is registered, but the default security event recorder calls no sink. Call AddYafInfrastructure(), "
                + "whose recorder calls every sink.");
        }

        return problems.Count == 0
            ? StartupCheckResult.Ok()
            : StartupCheckResult.Failed(string.Join(Environment.NewLine, problems));
    }

    private bool RecorderIsDefault()
    {
        using var scope = scopes.CreateScope();
        return scope.ServiceProvider.GetService<ISecurityEventRecorder>() is DefaultSecurityEventRecorder;
    }
}
