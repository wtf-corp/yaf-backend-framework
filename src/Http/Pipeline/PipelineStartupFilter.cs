using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;

namespace YAF.Http.Pipeline;

// 08 §1 and §7 item 6: the host does not start unless UseYafHttp built its pipeline, once, and the app called neither the platform's
// authentication nor its authorization before it. The filter runs when the host starts, around the app's own pipeline, so the check comes
// after the app's calls (research §6).
internal sealed class PipelineStartupFilter(PipelineRecord record) : IStartupFilter
{
    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
    {
        next(app);
        var problems = new List<string>();
        if (record.Calls == 0)
        {
            problems.Add("UseYafHttp was not called: call app.UseYafHttp() once, before the endpoints are mapped.");
        }
        else if (record.Calls > 1)
        {
            problems.Add($"UseYafHttp was called {record.Calls} times: call it once.");
        }

        foreach (var method in record.CalledBefore)
        {
            problems.Add($"{method} was called before UseYafHttp: remove the call, UseYafHttp calls it at its place.");
        }

        if (problems.Count > 0)
        {
            throw new InvalidOperationException($"The HTTP pipeline is not the one UseYafHttp builds (08 §1). {string.Join(' ', problems)}");
        }
    };
}
