using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace YAF.Analyzers.Domain;

/// <summary>
/// Reports <c>YAF2011</c> on each invocation of <c>IAggregateStateSync.SyncVersion</c>, on a value of that interface or through a cast to
/// it, in a compilation whose assembly name does not start with <c>YAF.Persistence.</c> (plan 0013, deviation 11, the owner's condition
/// 3). A warning, so that an app that has a reason can quieten it. Generated code is not reported.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
internal sealed class SyncVersionAnalyzer : DiagnosticAnalyzer
{
    private const string StateSyncTypeName = "YAF.Domain.IAggregateStateSync";
    private const string PersistencePrefix = "YAF.Persistence.";

    public static readonly DiagnosticDescriptor SyncVersionOutsidePersistence = new(
        "YAF2011",
        "Aggregate version set outside persistence",
        "IAggregateStateSync.SyncVersion is called in '{0}'; only the YAF.Persistence packages set an aggregate's version",
        "YAF.Domain",
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "After each flush the unit of work copies the saved version into the aggregate; no other code sets it. The concurrency "
            + "check does not trust a version set this way, so a forged one makes the next save fail. Where a call is deliberate, as in a "
            + "test that proves this, set the severity of YAF2011 for that file.");

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => [SyncVersionOutsidePersistence];

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(static start =>
        {
            var assemblyName = start.Compilation.AssemblyName ?? string.Empty;
            var syncVersion = start.Compilation.GetTypeByMetadataName(StateSyncTypeName)?.GetMembers("SyncVersion").FirstOrDefault();
            if (syncVersion is null || assemblyName.StartsWith(PersistencePrefix, StringComparison.Ordinal))
            {
                return;
            }

            start.RegisterOperationAction(operation => Analyze(operation, syncVersion, assemblyName), OperationKind.Invocation);
        });
    }

    private static void Analyze(OperationAnalysisContext context, ISymbol syncVersion, string assemblyName)
    {
        var invocation = (IInvocationOperation)context.Operation;
        if (SymbolEqualityComparer.Default.Equals(invocation.TargetMethod, syncVersion))
        {
            context.ReportDiagnostic(Diagnostic.Create(SyncVersionOutsidePersistence, invocation.Syntax.GetLocation(), assemblyName));
        }
    }
}
