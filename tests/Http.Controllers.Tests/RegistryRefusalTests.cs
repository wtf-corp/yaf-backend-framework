using System.Reflection;
using System.Reflection.Emit;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ApplicationModels;
using YAF.Http.Controllers;
using YAF.Http.Controllers.Registration;

namespace Http.Controllers.Tests;

// 08 §2: a [YafControllerActions] type the convention cannot use as a registry fails the start, and the exception says which type of which
// assembly it is.
public sealed class RegistryRefusalTests
{
    private const string AssemblyName = "AppWithARefusedRegistry";

    [Fact]
    public void ARegistryThatIsNoRegistry_Throws()
    {
        var action = ActionOfAnAssemblyNaming(typeof(object));

        var apply = () => new DispatchedRequestConvention().Apply(action);

        apply.Should().Throw<InvalidOperationException>().Which.Message.Should().ContainAll(typeof(object).FullName, AssemblyName);
    }

    [Fact]
    public void ARegistryWithoutAPublicParameterlessConstructor_Throws()
    {
        var action = ActionOfAnAssemblyNaming(typeof(SingletonRegistry));

        var apply = () => new DispatchedRequestConvention().Apply(action);

        apply.Should().Throw<InvalidOperationException>().Which.Message.Should().ContainAll(typeof(SingletonRegistry).FullName, AssemblyName);
    }

    // The application model of an action whose controller lives in a dynamic assembly with [assembly: YafControllerActions(registry)].
    private static ActionModel ActionOfAnAssemblyNaming(Type registry)
    {
        var attribute = new CustomAttributeBuilder(typeof(YafControllerActionsAttribute).GetConstructor([typeof(Type)])!, [registry]);
        var assembly = AssemblyBuilder.DefineDynamicAssembly(new AssemblyName(AssemblyName), AssemblyBuilderAccess.Run, [attribute]);
        var type = assembly.DefineDynamicModule(AssemblyName).DefineType("SessionsController", TypeAttributes.Public, typeof(ControllerBase));
        type.DefineMethod("Archive", MethodAttributes.Public).GetILGenerator().Emit(OpCodes.Ret);
        var controller = type.CreateTypeInfo();
        return new ActionModel(controller.GetMethod("Archive")!, []) { Controller = new ControllerModel(controller, []) };
    }

    private sealed class SingletonRegistry : IActionRequestRegistry
    {
        private SingletonRegistry()
        {
        }

        public static SingletonRegistry Instance { get; } = new();

        public Type? RequestOf(Type controller, string action) => null;
    }
}
