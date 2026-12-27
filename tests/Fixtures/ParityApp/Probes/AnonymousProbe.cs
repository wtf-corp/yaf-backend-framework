using YAF.Application;
using YAF.Application.Authorization;
using YAF.Core.Results;

namespace ParityApp.Probes;

[AllowAnonymousRequest]
public sealed record AnonymousProbe : IQuery<Result>;
