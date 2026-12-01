namespace Prague.Tools.Analyzers;

using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

// Cache registration by hand next to praguec clients. A direct AddKafkaCaches call is the user's choice,
// so only a suggestion (PRAGUETOOLS101). Registering by hand a cache a client in the same compilation
// already registers is a problem (PRAGUETOOLS102): the two must agree on cluster and topic, or the host
// fails at startup. A client in a referenced assembly is not visible: its method body is IL.
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class KafkaCachesAnalyzer : DiagnosticAnalyzer {
	public static readonly DiagnosticDescriptor HandWritten = new(
		"PRAGUETOOLS101",
		"Caches registered by hand",
		"AddKafkaCaches registers caches by hand; a praguec client declares them in the schema and generates AddPrague<Name>Caches",
		"Prague",
		DiagnosticSeverity.Info,
		isEnabledByDefault: true,
		description: "A `client Name { consume X; }` declaration in a .prague schema generates AddPragueNameCaches, which registers the caches the client consumes.");

	public static readonly DiagnosticDescriptor AlsoInClient = new(
		"PRAGUETOOLS102",
		"Cache registered by hand and by a praguec client",
		"{0} is registered here and by the praguec client {1}: register it once, through the client",
		"Prague",
		DiagnosticSeverity.Warning,
		isEnabledByDefault: true,
		description: "Both registrations must agree on cluster and topic, or the host fails at startup; keeping one avoids the question.",
		customTags: WellKnownDiagnosticTags.CompilationEnd);

	public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } = ImmutableArray.Create(HandWritten, AlsoInClient);

	public override void Initialize(AnalysisContext context) {
		// Generated code is read for its client registrations, never reported on.
		context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.Analyze);
		context.EnableConcurrentExecution();
		context.RegisterCompilationStartAction(Start);
	}

	private static void Start(CompilationStartAnalysisContext context) {
		var compilation = context.Compilation;
		var handler = compilation.GetTypeByMetadataName("Prague.Kafka.KafkaCacheHandlerBuilder`3");
		var registrations = new List<INamedTypeSymbol>(2);
		foreach (var name in new[] { "Prague.Kafka.KafkaDataCachesDependencyInjection", "Prague.Kafka.DependencyInjection" }) {
			if (compilation.GetTypeByMetadataName(name) is { } type)
				registrations.Add(type);
		}
		if (handler is null || registrations.Count == 0)
			return;

		var clients = new ConcurrentDictionary<ITypeSymbol, string>(SymbolEqualityComparer.Default);
		var byHand = new ConcurrentBag<(ITypeSymbol Cache, Location Location)>();

		context.RegisterOperationAction(operation => {
			var invocation = (IInvocationOperation)operation.Operation;
			var method = invocation.TargetMethod;
			if (method.Name == "AddKafkaCaches" && IsOneOf(method.ContainingType, registrations)) {
				if (!operation.IsGeneratedCode)
					operation.ReportDiagnostic(Diagnostic.Create(HandWritten, NameLocation(invocation)));
				return;
			}
			if (method.ReturnType is not INamedTypeSymbol { IsGenericType: true } returned
				|| !SymbolEqualityComparer.Default.Equals(returned.OriginalDefinition, handler))
				return;
			var cache = returned.TypeArguments[0];
			if (!operation.IsGeneratedCode)
				byHand.Add((cache, NameLocation(invocation)));
			else if (InsideAddKafkaCaches(invocation, registrations) && operation.ContainingSymbol.ContainingType is { } client)
				clients.TryAdd(cache, client.Name);
			// Else generated, outside a client: Prague's own AddXCache extensions, which call AddCache.
		}, OperationKind.Invocation);

		context.RegisterCompilationEndAction(end => {
			foreach (var (cache, location) in byHand) {
				if (clients.TryGetValue(cache, out var client))
					end.ReportDiagnostic(Diagnostic.Create(AlsoInClient, location, cache.Name, client));
			}
		});
	}

	private static bool IsOneOf(INamedTypeSymbol type, List<INamedTypeSymbol> types) {
		foreach (var candidate in types) {
			if (SymbolEqualityComparer.Default.Equals(type, candidate))
				return true;
		}
		return false;
	}

	// A client registers its caches in the lambda it passes to AddKafkaCaches.
	private static bool InsideAddKafkaCaches(IOperation operation, List<INamedTypeSymbol> registrations) {
		for (var parent = operation.Parent; parent is not null; parent = parent.Parent) {
			if (parent is IInvocationOperation { TargetMethod: { Name: "AddKafkaCaches" } target } && IsOneOf(target.ContainingType, registrations))
				return true;
		}
		return false;
	}

	private static Location NameLocation(IInvocationOperation invocation) =>
		invocation.Syntax is Microsoft.CodeAnalysis.CSharp.Syntax.InvocationExpressionSyntax {
			Expression: Microsoft.CodeAnalysis.CSharp.Syntax.MemberAccessExpressionSyntax member
		}
			? member.Name.GetLocation()
			: invocation.Syntax.GetLocation();
}
