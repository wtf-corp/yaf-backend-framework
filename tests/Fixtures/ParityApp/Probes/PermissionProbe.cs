using YAF.Application;
using YAF.Application.Authorization;
using YAF.Core.Classification;
using YAF.Core.Results;

namespace ParityApp.Probes;

// Requires a permission the suite's callers lack, so the edge answers 403 before the body is bound (08 §7 item 2).
[RequiresPermission("items", "approve")]
public sealed record PermissionProbe([property: PublicData] string Name) : ICommand<Result>;
