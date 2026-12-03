using YAF.Application;
using YAF.Core.Results;

namespace Testing.Tests.Fixtures;

// Breaks rule 5 of 15 §4: no authorization marker.
internal sealed record CountBookingsQuery : IQuery<Result<int>>;
