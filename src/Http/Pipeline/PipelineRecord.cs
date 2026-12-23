using Microsoft.AspNetCore.Builder;

namespace YAF.Http.Pipeline;

// What UseYafHttp did to the service's pipeline, for PipelineStartupFilter to check when the host starts (08 §1; Q5). One per host,
// registered by AddYafHttp.
internal sealed class PipelineRecord
{
    // The keys UseAuthentication and UseAuthorization set in IApplicationBuilder.Properties (ASP.NET Core 11.0.1).
    private static readonly (string Key, string Method)[] s_platformMethods =
    [
        ("__AuthenticationMiddlewareSet", "UseAuthentication"),
        ("__AuthorizationMiddlewareSet", "UseAuthorization"),
    ];

    private readonly List<string> _pieces = [];
    private readonly List<string> _calledBefore = [];

    /// <summary>How often UseYafHttp was called.</summary>
    public int Calls { get; private set; }

    /// <summary>The pieces UseYafHttp put in the pipeline, in their order. A piece that acts only in some hosts, such as HSTS outside
    /// Development, is recorded at its place in every host.</summary>
    public IReadOnlyList<string> Pieces => _pieces;

    /// <summary>The platform's methods the app called before UseYafHttp, such as UseAuthentication.</summary>
    public IReadOnlyList<string> CalledBefore => _calledBefore;

    /// <summary>Records a call of UseYafHttp; true for the first, which then builds the pipeline.</summary>
    public bool Begin(IApplicationBuilder app)
    {
        Calls++;
        if (Calls > 1)
        {
            return false;
        }

        foreach (var (key, method) in s_platformMethods)
        {
            if (app.Properties.ContainsKey(key))
            {
                _calledBefore.Add(method);
            }
        }

        return true;
    }

    public void Add(string piece) => _pieces.Add(piece);
}
