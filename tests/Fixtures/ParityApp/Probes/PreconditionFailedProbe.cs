using YAF.Application;
using YAF.Application.Authorization;
using YAF.Core.Results;

namespace ParityApp.Probes;

[UserScoped]
public sealed record PreconditionFailedProbe : ICommand<Result>;
