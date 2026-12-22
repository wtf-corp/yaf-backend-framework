using System.Text.Json.Serialization;
using YAF.Application.Jobs;
using YAF.Core.Ids;
using YAF.Infrastructure.Jobs;

namespace Infrastructure.Tests.Jobs;

// ADR-0048, decision 4 and follow-up 1. A job of this assembly carries ids of YAF.Core, and the context of this assembly reaches the converter
// each id names: the payload holds the guid strings, and the job read back equals the one written.
public sealed class JobPayloadTypedIdTests
{
    private static readonly UserId s_user = UserId.From(new Guid("0193a4b5-6c7d-7e8f-9a0b-1c2d3e4f5a6b"));
    private static readonly TenantId s_tenant = TenantId.From(new Guid("0193a4b5-6c7d-7e8f-9a0b-1c2d3e4f5a6c"));

    [Fact]
    public void Job_WithATypedIdOfYafCore_IsWrittenAndReadBack()
    {
        var serializer = new JobPayloadSerializer();
        IJob[] jobs = [new GrantBadge(s_user, s_tenant), new RevokeBadge(s_user, null)];

        var payloads = jobs.Select(job => serializer.Write(job, "tests.badge")).ToArray();

        payloads.Should().Equal(
            $$"""{"userId":"{{s_user.Value:D}}","tenantId":"{{s_tenant.Value:D}}"}""",
            $$"""{"userId":"{{s_user.Value:D}}","tenantId":null}""");
        payloads.Select((payload, i) => serializer.Read(payload, jobs[i].GetType())).Should().Equal(jobs);
    }
}

[Job("tests.grant-badge")]
internal sealed record GrantBadge(UserId UserId, TenantId? TenantId) : IJob;

[Job("tests.revoke-badge")]
internal sealed record RevokeBadge(UserId UserId, TenantId? TenantId) : IJob;

[JsonSerializable(typeof(GrantBadge))]
[JsonSerializable(typeof(RevokeBadge))]
internal sealed partial class BadgeJobsContext : JsonSerializerContext;
