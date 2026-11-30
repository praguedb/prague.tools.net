namespace Prague.Tools.Tests;

using System.IO;
using Xunit;

// A client's registration needs Prague.Kafka 0.12.1 or later; Prague.Tools checks the version NuGet resolved.
[Collection("package")]
public sealed class ClientTests {
	private const string Shows = """
		revision 1;

		namespace Box;

		table Show [topic("shows")] {
		  key int64 id = 1;
		  string name = 2;
		}

		""";

	private const string Client = "client BoxOffice {\n  consume Show;\n}\n";

	// What Prague's source generator writes for a [DataCache] type, which the stub does not run.
	private const string Cache = "namespace Box;\npublic sealed class ShowCache { }\n";

	private readonly PackageFixture _package;

	public ClientTests(PackageFixture package) => _package = package;

	private Consumer ClientConsumer(string? kafka) {
		var reference = kafka is null ? "" : $"""<PackageReference Include="Prague.Kafka" Version="{kafka}" />""";
		if (kafka is not null)
			_package.KafkaStub(kafka);
		var consumer = new Consumer(_package, reference + """<PragueSchema Include="schemas/*.prague" />""");
		consumer.Write("schemas/shows.prague", Shows + Client);
		consumer.Write("ShowCache.cs", Cache);
		return consumer;
	}

	[Fact]
	public void AClientBuildsOnPragueKafka0121() {
		var consumer = ClientConsumer("0.12.1");

		consumer.BuildOk();

		Assert.True(File.Exists(consumer.Generated("BoxOfficeClient.cs")));
	}

	[Fact]
	public void AClientWithoutPragueKafkaIsAnError() {
		var consumer = ClientConsumer(null);

		var result = consumer.Build();

		Assert.NotEqual(0, result.ExitCode);
		Assert.Contains("Consumer.csproj : error PRAGUETOOLS013: praguec generated client code (BoxOfficeClient.cs)", result.Text);
		// Before csc: not a pile of CS0246 for the missing types.
		Assert.DoesNotContain("error CS", result.Text);
	}

	[Fact]
	public void AClientOnPragueKafkaBelow0121IsAnError() {
		var consumer = ClientConsumer("0.12.0");

		var result = consumer.Build();

		Assert.NotEqual(0, result.ExitCode);
		Assert.Contains("error PRAGUETOOLS014: praguec generated client code (BoxOfficeClient.cs) that needs Prague.Kafka 0.12.1 or later, and the project resolves 0.12.0.", result.Text);
	}

	[Fact]
	public void SchemasWithoutAClientNeedNoPragueKafka() {
		var consumer = new Consumer(_package, """<PragueSchema Include="schemas/*.prague" />""");
		consumer.Write("schemas/shows.prague", Shows);
		consumer.Write("ShowCache.cs", "");

		var result = consumer.Build();

		// Show.cs names Prague.Core, absent here: csc fails, but the client check has nothing to say.
		Assert.DoesNotContain("PRAGUETOOLS013", result.Text);
		Assert.False(File.Exists(consumer.Generated("BoxOfficeClient.cs")));
	}

	[Fact]
	public void RemovingTheClientDropsTheCheck() {
		var consumer = ClientConsumer(null);
		Assert.Contains("PRAGUETOOLS013", consumer.Build().Text);

		consumer.Write("schemas/shows.prague", Shows);
		var result = consumer.Build();

		Assert.DoesNotContain("PRAGUETOOLS013", result.Text);
	}
}
