namespace YAF.Application.Configuration;

/// <summary>
/// Records that an options class was registered through
/// <see cref="YafOptionsServiceCollectionExtensions.AddYafOptions{TOptions}(Microsoft.Extensions.DependencyInjection.IServiceCollection, string, bool)"/>:
/// one singleton per class, which the startup checks and the generated configuration reference read.
/// </summary>
/// <param name="OptionsType">The options class.</param>
/// <param name="Section">The configuration section the class is bound from, such as <c>Outbox</c> or <c>Authorization:PrivilegeCache</c>.</param>
/// <param name="Reloadable">Whether the class takes a changed configuration value while the process runs; otherwise it is fixed at startup.</param>
public sealed record YafOptionsSection(Type OptionsType, string Section, bool Reloadable);
