using Microsoft.Extensions.Options;

namespace YAF.Persistence.EfCore.Paging;

// The generated validator that AddYafOptions requires: it checks that Paging:MaxLimit is at least 1.
[OptionsValidator]
internal sealed partial class PagingOptionsValidator : IValidateOptions<PagingOptions>;
