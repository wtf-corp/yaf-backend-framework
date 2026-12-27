using YAF.Application;
using YAF.Application.Authorization;
using YAF.Core.Classification;
using YAF.Core.Results;

namespace ParityApp.Probes;

// Refused by ValidationProbeValidator with one error per invalid member, each naming its target.
[UserScoped]
public sealed record ValidationProbe([property: PublicData] string Name, int Count) : ICommand<Result>;
