using System.Reflection;
using YAF.Application.Jobs;
using YAF.Application.Scheduling;
using YAF.Core.Ids;
using YAF.Core.Results;

namespace Application.Tests.Scheduling;

public sealed class CronContractTests
{
    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    public void CronJobAttribute_RefusesAnEmptyName(string name)
    {
        var create = () => new CronJobAttribute(name);

        create.Should().Throw<ArgumentException>().Which.ParamName.Should().Be("name");
    }

    [Fact]
    public void CronJobAttribute_RefusesANullName()
    {
        var create = () => new CronJobAttribute(null!);

        create.Should().Throw<ArgumentNullException>().Which.ParamName.Should().Be("name");
    }

    [Fact]
    public void DefaultSchedule_IsNullByDefault() =>
        new CronJobAttribute("catalog.close-finished-sessions").DefaultSchedule.Should().BeNull();

    [Fact]
    public void CronJobAttribute_KeepsItsNameAndDefaultSchedule()
    {
        var attribute = new CronJobAttribute("catalog.close-finished-sessions") { DefaultSchedule = "0 */15 * * * *" };

        attribute.Name.Should().Be("catalog.close-finished-sessions");
        attribute.DefaultSchedule.Should().Be("0 */15 * * * *");
    }

    [Fact]
    public void CronJobAttribute_Usage_IsClassesNotInherited()
    {
        var usage = typeof(CronJobAttribute).GetCustomAttribute<AttributeUsageAttribute>();

        usage.Should().NotBeNull();
        usage!.ValidOn.Should().Be(AttributeTargets.Class);
        usage.AllowMultiple.Should().BeFalse();
        usage.Inherited.Should().BeFalse();
    }

    [Fact]
    public void CronContext_IsAbstract() => typeof(CronContext).IsAbstract.Should().BeTrue();

    [Fact]
    public void ForEachTenantAsync_HasTheShapeOfQ5()
    {
        var method = typeof(CronContext).GetMethod(nameof(CronContext.ForEachTenantAsync));

        method.Should().NotBeNull();
        method!.ReturnType.Should().Be<ValueTask>();
        method.GetParameters().Select(p => p.ParameterType).Should().Equal(
            typeof(IReadOnlyCollection<TenantId>),
            typeof(Func<TenantId, IJobScheduler, CancellationToken, ValueTask>),
            typeof(CancellationToken));
    }

    [Fact]
    public void ICronJob_ExecuteAsync_TakesTheContextAndGivesAResult()
    {
        var method = typeof(ICronJob).GetMethod(nameof(ICronJob.ExecuteAsync));

        method.Should().NotBeNull();
        method!.ReturnType.Should().Be<ValueTask<Result>>();
        method.GetParameters().Select(p => p.ParameterType).Should().Equal(typeof(CronContext), typeof(CancellationToken));
    }
}
