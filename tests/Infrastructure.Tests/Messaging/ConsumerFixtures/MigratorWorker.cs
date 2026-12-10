using System.Reflection;
using System.Reflection.Emit;
using Microsoft.Extensions.Hosting;

namespace Infrastructure.Tests.Messaging.ConsumerFixtures;

// YAF.Infrastructure knows the migrator worker of YAF.Persistence.EfCore by its full name only; this emits a hosted service of that name, as
// MessagingBuilderTests does.
internal static class MigratorWorker
{
    public static Type StandIn()
    {
        var module = AssemblyBuilder.DefineDynamicAssembly(new AssemblyName("ConsumerMigratorStandIn"), AssemblyBuilderAccess.Run)
            .DefineDynamicModule("ConsumerMigratorStandIn");
        var worker = module.DefineType(
            "YAF.Persistence.EfCore.Migrator.MigratorWorker`1", TypeAttributes.Public | TypeAttributes.Sealed, typeof(object), [typeof(IHostedService)]);
        worker.DefineGenericParameters("TDbContext");
        worker.DefineDefaultConstructor(MethodAttributes.Public);
        foreach (var method in typeof(IHostedService).GetMethods())
        {
            var body = worker.DefineMethod(
                method.Name, MethodAttributes.Public | MethodAttributes.Virtual | MethodAttributes.Final | MethodAttributes.HideBySig | MethodAttributes.NewSlot,
                typeof(Task), [typeof(CancellationToken)]);
            var il = body.GetILGenerator();
            il.Emit(OpCodes.Call, typeof(Task).GetProperty(nameof(Task.CompletedTask))!.GetMethod!);
            il.Emit(OpCodes.Ret);
            worker.DefineMethodOverride(body, method);
        }

        return worker.CreateType().MakeGenericType(typeof(object));
    }
}
