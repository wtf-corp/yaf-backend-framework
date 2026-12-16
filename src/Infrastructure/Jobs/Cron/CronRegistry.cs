using YAF.Application.Registration;

namespace YAF.Infrastructure.Jobs.Cron;

// The cron jobs of a host by their names (07 §3; plan 0032, T28), filled while the host is built by AddHandlersFrom, so a name it refuses stops
// the start, and completed with the CronJobRegistration services of packages that bring a cron job of their own when the container first
// resolves it (T30). The cron trigger reads it once the host runs.
internal sealed class CronRegistry
{
    private readonly Dictionary<string, CronJobRegistration> _byName = new(StringComparer.Ordinal);

    public IReadOnlyCollection<CronJobRegistration> Jobs => _byName.Values;

    // Refuses a second type under a name; the same type under the same name again is kept as it is.
    public void Add(CronJobRegistration registration)
    {
        ArgumentNullException.ThrowIfNull(registration);
        if (!_byName.TryAdd(registration.Name, registration) && _byName[registration.Name].CronJobType != registration.CronJobType)
        {
            throw new InvalidOperationException(
                $"Cron jobs {_byName[registration.Name].CronJobType} and {registration.CronJobType} have the same name {registration.Name}: "
                + "give each a [CronJob(name)] of its own.");
        }
    }

    // A registry with this one's cron jobs and those of the registrations, which the container holds as services.
    public CronRegistry With(IEnumerable<CronJobRegistration> registrations)
    {
        var registry = new CronRegistry();
        foreach (var registration in _byName.Values.Concat(registrations))
        {
            registry.Add(registration);
        }

        return registry;
    }
}
