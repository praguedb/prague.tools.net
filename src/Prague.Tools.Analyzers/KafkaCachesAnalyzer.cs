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

		// Generated AddCache calls by the outermost type they are in, and the generated types that call
		// AddKafkaCaches: a client is one of those, and may call AddCache from a nested type.
		var generated = new ConcurrentBag<(ITypeSymbol Cache, INamedTypeSymbol Type)>();
		var clientTypes = new ConcurrentDictionary<INamedTypeSymbol, byte>(SymbolEqualityComparer.Default);
		var byHand = new ConcurrentBag<(ITypeSymbol Cache, Location Location)>();

		context.RegisterOperationAction(operation => {
			var invocation = (IInvocationOperation)operation.Operation;
			var method = invocation.TargetMethod;
			if (method.Name == "AddKafkaCaches" && IsOneOf(method.ContainingType, registrations)) {
				if (!operation.IsGeneratedCode)
					operation.ReportDiagnostic(Diagnostic.Create(HandWritten, NameLocation(invocation)));
				else if (Outermost(operation.ContainingSymbol) is { } type)
					clientTypes.TryAdd(type, 0);
				return;
			}
			if (method.ReturnType is not INamedTypeSymbol { IsGenericType: true } returned
				|| !SymbolEqualityComparer.Default.Equals(returned.OriginalDefinition, handler))
				return;
			var cache = returned.TypeArguments[0];
			if (!operation.IsGeneratedCode)
				byHand.Add((cache, NameLocation(invocation)));
			else if (Outermost(operation.ContainingSymbol) is { } type)
				generated.Add((cache, type));
		}, OperationKind.Invocation);

		context.RegisterCompilationEndAction(end => {
			// Generated AddCache calls outside a client are Prague's own AddXCache extensions.
			var clients = new Dictionary<ITypeSymbol, string>(SymbolEqualityComparer.Default);
			foreach (var (cache, type) in generated) {
				if (clientTypes.ContainsKey(type) && !clients.ContainsKey(cache))
					clients.Add(cache, type.Name);
			}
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

	private static INamedTypeSymbol? Outermost(ISymbol symbol) {
		var type = symbol as INamedTypeSymbol ?? symbol.ContainingType;
		while (type?.ContainingType is { } outer)
			type = outer;
		return type;
	}

	private static Location NameLocation(IInvocationOperation invocation) =>
		invocation.Syntax is Microsoft.CodeAnalysis.CSharp.Syntax.InvocationExpressionSyntax {
			Expression: Microsoft.CodeAnalysis.CSharp.Syntax.MemberAccessExpressionSyntax member
		}
			? member.Name.GetLocation()
			: invocation.Syntax.GetLocation();
}
