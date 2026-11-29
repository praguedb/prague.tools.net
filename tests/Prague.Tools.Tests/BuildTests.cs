namespace Prague.Tools.Tests;

using System.IO;
using Xunit;

[Collection("package")]
public sealed class LocalSchemaTests {
	private const string Order = """
		revision 1;

		namespace Shop;

		enum Status {
		  OPEN = 0;
		  CLOSED = 1;
		}

		record Order {
		  int64  id     = 1;
		  string name   = 2;
		  Status status = 3;
		}
		""";

	private const string Program = """
		namespace App;

		public static class Program {
			public static void Main() {
				var order = new Shop.Order { Id = 1, Name = "a", Status = Shop.Status.Closed };
				System.Console.WriteLine(order.Status);
			}
		}
		""";

	private readonly PackageFixture _package;

	public LocalSchemaTests(PackageFixture package) => _package = package;

	[Fact]
	public void GeneratesBeforeCompile() {
		var consumer = new Consumer(_package, """<PragueSchema Include="schemas/*.prague" />""");
		consumer.Write("schemas/order.prague", Order);
		consumer.Write("Program.cs", Program);

		consumer.BuildOk();

		Assert.True(File.Exists(consumer.Generated("Order.cs")));
		Assert.True(File.Exists(consumer.Generated("Status.cs")));
	}

	[Fact]
	public void SecondBuildSkipsGenerationAndKeepsFiles() {
		var consumer = new Consumer(_package, """<PragueSchema Include="schemas/*.prague" />""");
		consumer.Write("schemas/order.prague", Order);
		consumer.BuildOk();
		var written = File.GetLastWriteTimeUtc(consumer.Generated("Order.cs"));

		var second = consumer.BuildOk("-v:d");

		Assert.Contains("Skipping target \"_PragueGenerate\" because all output files are up-to-date", second.Text);
		Assert.Equal(written, File.GetLastWriteTimeUtc(consumer.Generated("Order.cs")));
	}

	[Fact]
	public void TouchedSchemaWithSameOutputRewritesNothing() {
		var consumer = new Consumer(_package, """<PragueSchema Include="schemas/*.prague" />""");
		var schema = consumer.Write("schemas/order.prague", Order);
		consumer.BuildOk();
		var written = File.GetLastWriteTimeUtc(consumer.Generated("Order.cs"));
		File.SetLastWriteTimeUtc(schema, System.DateTime.UtcNow.AddSeconds(5));

		var second = consumer.BuildOk("-v:d");

		Assert.DoesNotContain("Skipping target \"_PragueGenerate\"", second.Text);
		Assert.Equal(written, File.GetLastWriteTimeUtc(consumer.Generated("Order.cs")));
	}

	[Fact]
	public void RemovedSchemaDeletesItsOutput() {
		var consumer = new Consumer(_package, """<PragueSchema Include="schemas/*.prague" />""");
		consumer.Write("schemas/order.prague", Order);
		var extra = consumer.Write("schemas/extra.prague", "revision 1;\n\nnamespace Extra;\n\nenum Size {\n  SMALL = 0;\n}\n");
		consumer.BuildOk();
		Assert.True(File.Exists(consumer.Generated("Size.cs")));

		File.Delete(extra);
		consumer.BuildOk();

		Assert.False(File.Exists(consumer.Generated("Size.cs")));
		Assert.True(File.Exists(consumer.Generated("Order.cs")));
	}

	[Fact]
	public void DeletedOutputIsRegenerated() {
		var consumer = new Consumer(_package, """<PragueSchema Include="schemas/*.prague" />""");
		consumer.Write("schemas/order.prague", Order);
		consumer.Write("Program.cs", Program);
		consumer.BuildOk();

		File.Delete(consumer.Generated("Order.cs"));
		consumer.BuildOk();

		Assert.True(File.Exists(consumer.Generated("Order.cs")));
	}

	[Fact]
	public void SchemaErrorsAreMSBuildErrorsWithALocation() {
		var consumer = new Consumer(_package, """<PragueSchema Include="schemas/*.prague" />""");
		var schema = consumer.Write("schemas/order.prague", Order.Replace("status = 3;", "status = 0;"));

		var result = consumer.Build();

		Assert.NotEqual(0, result.ExitCode);
		Assert.Contains(schema + "(13,19): error PRAGUEC0300:", result.Text);
	}

	[Fact]
	public void OutputDirIsOneProperty() {
		var consumer = new Consumer(_package, """<PragueSchema Include="schemas/*.prague" />""", properties: "<PragueOutputDir>gen/prague</PragueOutputDir>");
		consumer.Write("schemas/order.prague", Order);
		consumer.Write("Program.cs", Program);

		consumer.BuildOk();
		// gen/ is inside the project, so once the files exist the default Compile glob
		// sees them too: the targets must not add them twice (CS2002, made an error here).
		File.SetLastWriteTimeUtc(Path.Combine(consumer.Directory, "schemas", "order.prague"), System.DateTime.UtcNow.AddSeconds(5));
		consumer.BuildOk("-warnaserror:CS2002");

		Assert.True(File.Exists(Path.Combine(consumer.Directory, "gen", "prague", "Order.cs")));
		Assert.False(Directory.Exists(Path.Combine(consumer.Directory, "obj", "Debug", "net10.0", "prague")));
	}

	[Fact]
	public void MovingTheOutputDirOutOfTheProjectNeedsNoClean() {
		var consumer = new Consumer(_package, """<PragueSchema Include="schemas/*.prague" />""", properties: "<PragueOutputDir>gen/prague</PragueOutputDir>");
		consumer.Write("schemas/order.prague", Order);
		consumer.Write("Program.cs", Program);
		consumer.BuildOk();

		// gen/prague/Order.cs is in this build's evaluated Compile glob, then deleted as stale (CS2001 if kept).
		consumer.BuildOk("-p:PragueOutputDir=");

		Assert.False(File.Exists(Path.Combine(consumer.Directory, "gen", "prague", "Order.cs")));
		Assert.True(File.Exists(Path.Combine(consumer.Directory, "obj", "Debug", "net10.0", "prague", "Order.cs")));
	}

	[Fact]
	public void MultiTargetingGeneratesPerFramework() {
		var consumer = new Consumer(_package, """<PragueSchema Include="schemas/*.prague" />""", targetFrameworks: "net9.0;net10.0");
		consumer.Write("schemas/order.prague", Order);
		consumer.Write("Program.cs", Program);

		consumer.BuildOk();

		Assert.True(File.Exists(consumer.Generated("Order.cs", "net9.0")));
		Assert.True(File.Exists(consumer.Generated("Order.cs", "net10.0")));
	}

	[Fact]
	public void MissingSchemaIsAnError() {
		var consumer = new Consumer(_package, """<PragueSchema Include="schemas/nope.prague" />""");

		var result = consumer.Build();

		Assert.NotEqual(0, result.ExitCode);
		Assert.Contains("error PRAGUETOOLS002", result.Text);
	}

	[Fact]
	public void ALocalImportOnlyFolderIsARootOnly() {
		var consumer = new Consumer(_package, """<PragueSchema Include="shared" Generate="false" /><PragueSchema Include="schemas/paint.prague" />""");
		consumer.Write("shared/colors.prague", "revision 1;\n\nnamespace Remote.Colors;\n\nenum Color {\n  RED = 0;\n}\n");
		consumer.Write("schemas/paint.prague", "revision 1;\n\nnamespace Local;\n\nimport \"colors.prague\";\n\nrecord Paint {\n  Color color = 1;\n}\n");
		consumer.Write("Color.cs", "namespace Remote.Colors;\npublic enum Color { RED = 0 }\n");

		consumer.BuildOk();

		Assert.True(File.Exists(consumer.Generated("Paint.cs")));
		Assert.False(File.Exists(consumer.Generated("Color.cs")));
	}

	[Fact]
	public void TheOutputIsGeneratedCodeToAnalyzersAndFormat() {
		var consumer = new Consumer(_package, """<PragueSchema Include="schemas/order.prague" />""");
		consumer.Write("schemas/order.prague", Order);
		// The project asks for tabs; praguec writes spaces. Its output must not count.
		consumer.Write(".editorconfig", "root = true\n\n[*.cs]\nindent_style = tab\nindent_size = tab\n\n[Stubs.cs]\ngenerated_code = true\n");
		consumer.BuildOk();
		var configFile = Path.Combine(consumer.Directory, "obj", "Debug", "net10.0", "prague.globalconfig");
		var config = File.ReadAllText(configFile);

		var format = Dotnet.Run(consumer.Directory, "format", "whitespace", "--verify-no-changes");
		// Control: without the config, the same check flags praguec's output.
		File.Delete(configFile);
		var control = Dotnet.Run(consumer.Directory, "format", "whitespace", "--verify-no-changes");

		Assert.Contains("is_global = true", config);
		Assert.Contains("[" + consumer.Generated("Order.cs").Replace('\\', '/') + "]\ngenerated_code = true", config);
		Assert.True(format.ExitCode == 0, format.Text);
		Assert.NotEqual(0, control.ExitCode);
		Assert.Contains("Order.cs", control.Text);
	}
}
