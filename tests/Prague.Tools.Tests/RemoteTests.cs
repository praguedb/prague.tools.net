namespace Prague.Tools.Tests;

using System.IO;
using Xunit;

[Collection("package")]
public sealed class RemoteSchemaTests {
	private const string Colors = "revision 1;\n\nnamespace Remote.Colors;\n\nenum Color {\n  RED = 0;\n}\n";
	private const string MoreColors = "revision 1;\n\nnamespace Remote.Colors;\n\nenum Color {\n  RED = 0;\n  BLUE = 1;\n}\n";

	// A local schema that imports the remote one by name, through the remote's import root.
	private const string Paint = "revision 1;\n\nnamespace Local;\n\nimport \"colors.prague\";\n\nrecord Paint {\n  Color color = 1;\n}\n";

	private readonly PackageFixture _package;

	public RemoteSchemaTests(PackageFixture package) => _package = package;

	private static string Remote(SchemaRepo repo, string reference) =>
		$"""<PragueSchema Include="colors.prague" Repository="{repo.Url}" Ref="{reference}" Path="schemas" />""";

	private static string Both(SchemaRepo repo, string reference) => Remote(repo, reference) + "\n" + """<PragueSchema Include="paint.prague" />""";

	[Fact]
	public void FetchesATagLocksItsCommitAndServesImports() {
		var repo = new SchemaRepo(_package.Root);
		var commit = repo.Commit("colors", ("schemas/colors.prague", Colors), ("README.md", "outside the sparse path"));
		repo.Tag("v1");
		var consumer = new Consumer(_package, Both(repo, "v1"));
		consumer.Write("paint.prague", Paint);

		consumer.BuildOk();

		Assert.True(File.Exists(consumer.Generated("Color.cs")));
		Assert.True(File.Exists(consumer.Generated("Paint.cs")));
		// The peeled commit, not the annotated tag object.
		Assert.Contains(repo.Url + " v1 " + commit, File.ReadAllText(Path.Combine(consumer.Directory, "prague.lock")));
	}

	[Fact]
	public void WarmCacheAndLockNeedNoGitAtAll() {
		var repo = new SchemaRepo(_package.Root);
		repo.Commit("colors", ("schemas/colors.prague", Colors));
		repo.Tag("v1");
		var consumer = new Consumer(_package, Remote(repo, "v1"));
		consumer.BuildOk();
		File.Delete(consumer.Generated("Color.cs"));

		// A git that cannot run proves nothing was resolved or fetched.
		consumer.BuildOk("-p:PragueGit=" + Path.Combine(consumer.Directory, "no-such-git"), "-p:PragueOffline=true");

		Assert.True(File.Exists(consumer.Generated("Color.cs")));
	}

	[Fact]
	public void OfflineWithAColdCacheIsAnError() {
		var repo = new SchemaRepo(_package.Root);
		repo.Commit("colors", ("schemas/colors.prague", Colors));
		repo.Tag("v1");
		var consumer = new Consumer(_package, Remote(repo, "v1"));

		var result = consumer.Build("-p:PragueOffline=true");

		Assert.NotEqual(0, result.ExitCode);
		Assert.Contains("error PRAGUETOOLS005", result.Text);
	}

	[Fact]
	public void DesignTimeBuildNeverFetches() {
		var repo = new SchemaRepo(_package.Root);
		repo.Commit("colors", ("schemas/colors.prague", Colors));
		repo.Tag("v1");
		var consumer = new Consumer(_package, Both(repo, "v1"));
		consumer.Write("paint.prague", Paint);
		consumer.BuildOk("-t:Restore");

		consumer.BuildOk("-t:CoreCompile", "-p:TargetFramework=net10.0", "-p:DesignTimeBuild=true", "-p:SkipCompilerExecution=true", "-p:ProvideCommandLineArgs=true");

		Assert.False(Directory.Exists(consumer.Cache) && Directory.GetFiles(consumer.Cache, "colors.prague", SearchOption.AllDirectories).Length > 0);
		Assert.False(File.Exists(consumer.Generated("Paint.cs")));
	}

	[Fact]
	public void AMovedTagKeepsBuildingTheLockedCommitAndSaysSo() {
		var repo = new SchemaRepo(_package.Root);
		var first = repo.Commit("colors", ("schemas/colors.prague", Colors));
		repo.Tag("v1");
		var consumer = new Consumer(_package, Remote(repo, "v1"));
		consumer.BuildOk();

		var second = repo.Commit("more colors", ("schemas/colors.prague", MoreColors));
		repo.Tag("v1", force: true);
		Files.DeleteDirectory(consumer.Cache);
		var moved = consumer.BuildOk();

		Assert.Contains("warning PRAGUETOOLS010", moved.Text);
		Assert.DoesNotContain("Blue", File.ReadAllText(consumer.Generated("Color.cs")));
		Assert.Contains(" v1 " + first, File.ReadAllText(Path.Combine(consumer.Directory, "prague.lock")));

		consumer.BuildOk("-p:PragueUpdateLock=true");

		Assert.Contains("Blue", File.ReadAllText(consumer.Generated("Color.cs")));
		Assert.Contains(" v1 " + second, File.ReadAllText(Path.Combine(consumer.Directory, "prague.lock")));
	}

	[Fact]
	public void ACommitShaNeedsNoLockEntry() {
		var repo = new SchemaRepo(_package.Root);
		var commit = repo.Commit("colors", ("schemas/colors.prague", Colors));
		repo.Commit("later", ("schemas/colors.prague", MoreColors));
		var consumer = new Consumer(_package, Remote(repo, commit));

		consumer.BuildOk();

		Assert.DoesNotContain("Blue", File.ReadAllText(consumer.Generated("Color.cs")));
		Assert.False(File.Exists(Path.Combine(consumer.Directory, "prague.lock")));
	}

	[Fact]
	public void ABranchResolvesAndLocks() {
		var repo = new SchemaRepo(_package.Root);
		var commit = repo.Commit("colors", ("schemas/colors.prague", Colors));
		var consumer = new Consumer(_package, Remote(repo, "main"));

		consumer.BuildOk();

		Assert.Contains(" main " + commit, File.ReadAllText(Path.Combine(consumer.Directory, "prague.lock")));
	}

	[Fact]
	public void AMissingRemoteFileIsAnError() {
		var repo = new SchemaRepo(_package.Root);
		repo.Commit("colors", ("schemas/colors.prague", Colors));
		repo.Tag("v1");
		var consumer = new Consumer(_package, $"""<PragueSchema Include="nope.prague" Repository="{repo.Url}" Ref="v1" Path="schemas" />""");

		var result = consumer.Build();

		Assert.NotEqual(0, result.ExitCode);
		Assert.Contains("error PRAGUETOOLS004", result.Text);
	}

	[Fact]
	public void AnUnknownRefIsAnError() {
		var repo = new SchemaRepo(_package.Root);
		repo.Commit("colors", ("schemas/colors.prague", Colors));
		var consumer = new Consumer(_package, Remote(repo, "v9"));

		var result = consumer.Build();

		Assert.NotEqual(0, result.ExitCode);
		Assert.Contains("has no tag or branch named v9", result.Text);
	}

	// Shapes is in a subdirectory and imports colors.prague from the directory above.
	private const string Shapes = "revision 1;\n\nnamespace Remote.Shapes;\n\nimport \"colors.prague\";\n\nrecord Shape {\n  Color color = 1;\n}\n";

	private static string AllOf(SchemaRepo repo, string files) =>
		$"""<PragueSchema Include="remote-schemas" Repository="{repo.Url}" Ref="v1" Path="schemas" Files="{files}" />""";

	[Fact]
	public void FilesTakesEverySchemaTheGlobMatches() {
		var repo = new SchemaRepo(_package.Root);
		repo.Commit("schemas", ("schemas/colors.prague", Colors), ("schemas/shapes/shape.prague", Shapes), ("schemas/notes.txt", "not a schema"));
		repo.Tag("v1");
		var consumer = new Consumer(_package, AllOf(repo, "**/*.prague"));

		consumer.BuildOk();

		Assert.True(File.Exists(consumer.Generated("Color.cs")));
		Assert.True(File.Exists(consumer.Generated("Shape.cs")));
		Assert.Single(File.ReadAllLines(Path.Combine(consumer.Directory, "prague.lock")), l => l.StartsWith(repo.Url + " v1 "));
	}

	[Fact]
	public void FilesStaysInOneDirectoryWithoutDoubleStar() {
		var repo = new SchemaRepo(_package.Root);
		repo.Commit("schemas", ("schemas/colors.prague", Colors), ("schemas/shapes/shape.prague", Shapes));
		repo.Tag("v1");
		var consumer = new Consumer(_package, AllOf(repo, "*.prague"));

		consumer.BuildOk();

		Assert.True(File.Exists(consumer.Generated("Color.cs")));
		Assert.False(File.Exists(consumer.Generated("Shape.cs")));
	}

	[Fact]
	public void FilesMatchingNothingIsAnError() {
		var repo = new SchemaRepo(_package.Root);
		repo.Commit("schemas", ("schemas/colors.prague", Colors));
		repo.Tag("v1");
		var consumer = new Consumer(_package, AllOf(repo, "*.proto"));

		var result = consumer.Build();

		Assert.NotEqual(0, result.ExitCode);
		Assert.Contains("error PRAGUETOOLS006", result.Text);
	}

	[Fact]
	public void FilesOnALocalItemIsAnError() {
		var consumer = new Consumer(_package, """<PragueSchema Include="schemas" Files="*.prague" />""");

		var result = consumer.Build();

		Assert.NotEqual(0, result.ExitCode);
		Assert.Contains("error PRAGUETOOLS007", result.Text);
	}

	[Fact]
	public void ANamedItemWithoutFilesTakesEverySchemaUnderPath() {
		var repo = new SchemaRepo(_package.Root);
		repo.Commit("schemas", ("schemas/colors.prague", Colors), ("schemas/shapes/shape.prague", Shapes), ("other/x.prague", "not under Path"));
		repo.Tag("v1");
		var consumer = new Consumer(_package, $"""<PragueSchema Include="remote-schemas" Repository="{repo.Url}" Ref="v1" Path="schemas" />""");

		consumer.BuildOk();

		Assert.True(File.Exists(consumer.Generated("Color.cs")));
		Assert.True(File.Exists(consumer.Generated("Shape.cs")));
	}

	[Fact]
	public void IncludeIsTheFolderWhenThereIsNoPath() {
		var repo = new SchemaRepo(_package.Root);
		repo.Commit("schemas", ("schemas/colors.prague", Colors), ("schemas/shapes/shape.prague", Shapes), ("tests/fixture.prague", "revision 1;\nnot even valid"));
		repo.Tag("v1");
		// Only schemas/ is taken: the invalid fixture elsewhere in the repository is never read.
		var consumer = new Consumer(_package, $"""<PragueSchema Include="schemas" Repository="{repo.Url}" Ref="v1" />""");

		consumer.BuildOk();

		Assert.True(File.Exists(consumer.Generated("Color.cs")));
		Assert.True(File.Exists(consumer.Generated("Shape.cs")));
	}

	[Fact]
	public void ExcludeFilesDropsMatchesButImportsStillResolve() {
		var repo = new SchemaRepo(_package.Root);
		repo.Commit("schemas", ("schemas/colors.prague", Colors), ("schemas/shapes/shape.prague", Shapes));
		repo.Tag("v1");
		// shape.prague imports colors.prague, which is excluded: resolved for the import, not generated.
		var consumer = new Consumer(_package, $"""<PragueSchema Include="remote-schemas" Repository="{repo.Url}" Ref="v1" Path="schemas" ExcludeFiles="colors.prague" />""");

		// Generation only: Shape's C# needs a Color type, which this project would have to bring.
		consumer.BuildOk("-t:Restore");
		// BuildingProject=true: a lone target is otherwise taken for a design-time build, which never fetches.
		consumer.BuildOk("-t:PragueCompile", "-p:TargetFramework=net10.0", "-p:BuildingProject=true");

		Assert.True(File.Exists(consumer.Generated("Shape.cs")));
		Assert.False(File.Exists(consumer.Generated("Color.cs")));
	}

	[Fact]
	public void WithoutPathTheWholeRepositoryIsTakenAndListed() {
		var repo = new SchemaRepo(_package.Root);
		repo.Commit("schemas", ("schemas/colors.prague", Colors), ("README.md", "readme"));
		repo.Tag("v1");
		var consumer = new Consumer(_package, $"""<PragueSchema Include="." Repository="{repo.Url}" Ref="v1" />""");

		var result = consumer.Build();

		Assert.Equal(0, result.ExitCode);
		Assert.Contains(". takes 1 schemas from all of " + repo.Url + ": schemas/colors.prague", result.Text);
	}

	[Fact]
	public void TheSameSchemaFromTwoItemsIsAnError() {
		var repo = new SchemaRepo(_package.Root);
		repo.Commit("schemas", ("schemas/colors.prague", Colors));
		repo.Tag("v1");
		var consumer = new Consumer(_package, Remote(repo, "v1") + "\n" + AllOf(repo, "*.prague"));

		var result = consumer.Build();

		Assert.NotEqual(0, result.ExitCode);
		Assert.Contains("error PRAGUETOOLS011", result.Text);
	}

	[Fact]
	public void ARemoteNameUsedTwiceIsAnError() {
		var repo = new SchemaRepo(_package.Root);
		repo.Commit("schemas", ("schemas/colors.prague", Colors), ("schemas/shapes/shape.prague", Shapes));
		repo.Tag("v1");
		var consumer = new Consumer(_package, AllOf(repo, "*.prague") + "\n" + AllOf(repo, "shapes/*.prague"));

		var result = consumer.Build();

		Assert.NotEqual(0, result.ExitCode);
		Assert.Contains("error PRAGUETOOLS009", result.Text);
	}

	[Fact]
	public void AWildcardInARemoteIncludeIsAnError() {
		var repo = new SchemaRepo(_package.Root);
		repo.Commit("schemas", ("schemas/colors.prague", Colors));
		repo.Tag("v1");
		// Escaped, so it reaches Prague.Tools: unescaped, MSBuild would expand it here and drop the item.
		var consumer = new Consumer(_package, $"""<PragueSchema Include="%2A.prague" Repository="{repo.Url}" Ref="v1" Path="schemas" />""");

		var result = consumer.Build();

		Assert.NotEqual(0, result.ExitCode);
		Assert.Contains("error PRAGUETOOLS008", result.Text);
	}

	[Fact]
	public void AnImportOnlyItemServesImportsAndGeneratesNothing() {
		var repo = new SchemaRepo(_package.Root);
		var commit = repo.Commit("schemas", ("schemas/colors.prague", Colors));
		repo.Tag("v1");
		var consumer = new Consumer(_package, $"""<PragueSchema Include="schemas" Repository="{repo.Url}" Ref="v1" Generate="false" />""" + "\n" + """<PragueSchema Include="paint.prague" />""");
		consumer.Write("paint.prague", Paint);
		// The Color type comes from elsewhere, the way a contracts package brings it.
		consumer.Write("Color.cs", "namespace Remote.Colors;\npublic enum Color { RED = 0 }\n");

		consumer.BuildOk();
		var written = File.GetLastWriteTimeUtc(consumer.Generated("Paint.cs"));
		var second = consumer.BuildOk("-v:d");

		Assert.Contains("Skipping target \"_PragueGenerate\" because all output files are up-to-date", second.Text);
		Assert.False(File.Exists(consumer.Generated("Color.cs")));
		Assert.Equal(written, File.GetLastWriteTimeUtc(consumer.Generated("Paint.cs")));
		Assert.Contains(repo.Url + " v1 " + commit, File.ReadAllText(Path.Combine(consumer.Directory, "prague.lock")));
	}

	[Fact]
	public void AnImportOnlyItemAloneGeneratesNothing() {
		var repo = new SchemaRepo(_package.Root);
		repo.Commit("schemas", ("schemas/colors.prague", Colors));
		repo.Tag("v1");
		var consumer = new Consumer(_package, $"""<PragueSchema Include="schemas" Repository="{repo.Url}" Ref="v1" Generate="false" Files="*.proto" />""");

		consumer.BuildOk();

		Assert.False(File.Exists(consumer.Generated("Color.cs")));
	}
}

// A prague.mod beside the project: praguec resolves the remote modules and owns prague.lock.
[Collection("package")]
public sealed class PragueModTests {
	private const string Colors = "revision 1;\n\nnamespace Remote.Colors;\n\nenum Color {\n  RED = 0;\n}\n";
	private const string MoreColors = "revision 1;\n\nnamespace Remote.Colors;\n\nenum Color {\n  RED = 0;\n  BLUE = 1;\n}\n";
	private const string Module = "example.test/org/colors.git/schemas";
	private const string Paint = "revision 1;\n\nnamespace Local;\n\nimport \"" + Module + "/colors.prague\";\n\nrecord Paint {\n  Color color = 1;\n}\n";

	private readonly PackageFixture _package;

	public PragueModTests(PackageFixture package) => _package = package;

	// The module's host is never contacted: git rewrites it to the repository on disk.
	// A repository that publishes its schemas/ folder as the module, versioned by schemas/vX.Y.Z tags.
	private static SchemaRepo Publisher(PackageFixture package, string colors, out string commit) {
		var repo = new SchemaRepo(package.Root);
		commit = repo.Commit("colors", ("prague.mod", "module example.test/org/colors.git\nprague 1\npublish schemas\n"), ("schemas/colors.prague", colors));
		repo.Tag("schemas/v1.0.0");
		return repo;
	}

	private Consumer ModConsumer(SchemaRepo repo, string require, string items = """<PragueSchema Include="paint.prague" />""") {
		var consumer = new Consumer(_package, items);
		consumer.Environment["GIT_CONFIG_COUNT"] = "1";
		consumer.Environment["GIT_CONFIG_KEY_0"] = "url." + repo.Url + ".insteadOf";
		consumer.Environment["GIT_CONFIG_VALUE_0"] = "https://example.test/org/colors.git";
		consumer.Write("prague.mod", "prague 1\nrequire " + Module + " " + require + "\n");
		consumer.Write("paint.prague", Paint);
		return consumer;
	}

	private static string Lock(Consumer consumer) => File.ReadAllText(Path.Combine(consumer.Directory, "prague.lock"));

	[Fact]
	public void PraguecFetchesTheModuleAndOwnsTheLock() {
		var repo = Publisher(_package, Colors, out var commit);
		var consumer = ModConsumer(repo, "v1.0.0 generate=used");

		var first = consumer.BuildOk();
		var written = File.GetLastWriteTimeUtc(consumer.Generated("Paint.cs"));
		var second = consumer.BuildOk("-v:d");

		Assert.True(File.Exists(consumer.Generated("Paint.cs")));
		Assert.True(File.Exists(consumer.Generated("Color.cs")));
		Assert.Contains("Prague.Tools: updated", first.Text);
		Assert.Contains(Module + " v1.0.0 " + commit + " sha256:", Lock(consumer));
		Assert.DoesNotContain("remote PragueSchema", Lock(consumer));
		Assert.Contains("Skipping target \"_PragueGenerate\" because all output files are up-to-date", second.Text);
		Assert.Equal(written, File.GetLastWriteTimeUtc(consumer.Generated("Paint.cs")));
		Assert.True(Directory.Exists(Path.Combine(consumer.Cache, "mod")));
	}

	[Fact]
	public void PragueImportsNoneGeneratesOnlyTheProjectsSchemas() {
		var repo = Publisher(_package, Colors, out _);
		var consumer = ModConsumer(repo, "v1.0.0 generate=used");
		consumer.Write("Color.cs", "namespace Remote.Colors;\npublic enum Color { RED = 0 }\n");

		consumer.BuildOk("-p:PragueImports=none");

		Assert.True(File.Exists(consumer.Generated("Paint.cs")));
		Assert.False(File.Exists(consumer.Generated("Color.cs")));
	}

	[Fact]
	public void ARemoteItemBesideAPragueModIsAnError() {
		var repo = Publisher(_package, Colors, out _);
		var consumer = ModConsumer(repo, "v1.0.0", $"""<PragueSchema Include="paint.prague" /><PragueSchema Include="schemas" Repository="{repo.Url}" Ref="v1" />""");

		var result = consumer.Build();

		Assert.NotEqual(0, result.ExitCode);
		Assert.Contains("error PRAGUETOOLS012", result.Text);
	}

	[Fact]
	public void DesignTimeWithAPragueModNeverFetches() {
		var repo = Publisher(_package, Colors, out _);
		var consumer = ModConsumer(repo, "v1.0.0 generate=used");
		consumer.BuildOk("-t:Restore");

		consumer.BuildOk("-t:CoreCompile", "-p:TargetFramework=net10.0", "-p:DesignTimeBuild=true", "-p:SkipCompilerExecution=true", "-p:ProvideCommandLineArgs=true");

		Assert.False(File.Exists(consumer.Generated("Paint.cs")));
		Assert.False(File.Exists(Path.Combine(consumer.Directory, "prague.lock")));
	}

	[Fact]
	public void OfflineWithAPragueModAndAColdCacheIsAnError() {
		var repo = Publisher(_package, Colors, out _);
		var consumer = ModConsumer(repo, "v1.0.0 generate=used");

		var result = consumer.Build("-p:PragueOffline=true");

		Assert.NotEqual(0, result.ExitCode);
		Assert.Contains("error PRAGUETOOLS005", result.Text);
	}

	[Fact]
	public void AMovedTagBuildsTheLockedCommitUntilUpdateLock() {
		var repo = Publisher(_package, Colors, out var first);
		var consumer = ModConsumer(repo, "v1.0.0 generate=used");
		consumer.BuildOk();

		var moved = repo.Commit("more colors", ("schemas/colors.prague", MoreColors));
		repo.Tag("schemas/v1.0.0", force: true);
		consumer.BuildOk();
		Assert.DoesNotContain("Blue", File.ReadAllText(consumer.Generated("Color.cs")));
		Assert.Contains(first, Lock(consumer));

		consumer.BuildOk("-p:PragueUpdateLock=true");

		Assert.Contains("Blue", File.ReadAllText(consumer.Generated("Color.cs")));
		Assert.Contains(moved, Lock(consumer));
	}

	[Fact]
	public void AReplacedModuleBuildsOfflineAndItsEditsRegenerate() {
		var consumer = new Consumer(_package, """<PragueSchema Include="paint.prague" />""");
		consumer.Write("prague.mod", "prague 1\nrequire " + Module + " v1.0.0 generate=used\nreplace " + Module + " => ../colors-checkout\n");
		consumer.Write("paint.prague", Paint);
		var checkout = Path.Combine(Path.GetDirectoryName(consumer.Directory)!, "colors-checkout");
		Directory.CreateDirectory(checkout);
		File.WriteAllText(Path.Combine(checkout, "colors.prague"), Colors);

		consumer.BuildOk("-p:PragueOffline=true");
		Assert.DoesNotContain("Blue", File.ReadAllText(consumer.Generated("Color.cs")));
		File.WriteAllText(Path.Combine(checkout, "colors.prague"), MoreColors);
		File.SetLastWriteTimeUtc(Path.Combine(checkout, "colors.prague"), System.DateTime.UtcNow.AddSeconds(5));
		consumer.BuildOk("-p:PragueOffline=true");

		Assert.Contains("Blue", File.ReadAllText(consumer.Generated("Color.cs")));
		Assert.DoesNotContain(Module + " v1.0.0", Lock(consumer));
	}

	[Fact]
	public void EditingASchemaElsewhereInTheRepositoryRegenerates() {
		// A repository whose root prague.mod publishes shared/, with the project in a subdirectory.
		var repoRoot = Directory.CreateDirectory(Path.Combine(_package.Root, "repo-" + Guid.NewGuid().ToString("N").Substring(0, 8))).FullName;
		Directory.CreateDirectory(Path.Combine(repoRoot, "shared"));
		File.WriteAllText(Path.Combine(repoRoot, "prague.mod"), "module example.test/org/app.git\nprague 1\npublish shared\n");
		var shared = Path.Combine(repoRoot, "shared", "colors.prague");
		File.WriteAllText(shared, Colors);
		var consumer = new Consumer(_package, """<PragueSchema Include="paint.prague" />""", parent: repoRoot);
		consumer.Write("paint.prague", "revision 1;\n\nnamespace Local;\n\nimport \"example.test/org/app.git/shared/colors.prague\";\n\nrecord Paint {\n  Color color = 1;\n}\n");
		// Color is another project's output: this one generates only its own file.
		consumer.Write("Color.cs", "namespace Remote.Colors;\npublic enum Color { RED = 0, BLUE = 1 }\n");

		consumer.BuildOk("-p:PragueOffline=true");
		var unchanged = consumer.BuildOk("-p:PragueOffline=true", "-v:d");
		File.WriteAllText(shared, MoreColors);
		File.SetLastWriteTimeUtc(shared, System.DateTime.UtcNow.AddSeconds(5));
		var edited = consumer.BuildOk("-p:PragueOffline=true", "-v:d");

		Assert.True(File.Exists(consumer.Generated("Paint.cs")));
		Assert.False(File.Exists(consumer.Generated("Color.cs")));
		Assert.Contains("Skipping target \"_PragueGenerate\"", unchanged.Text);
		Assert.DoesNotContain("Skipping target \"_PragueGenerate\"", edited.Text);
	}

	[Fact]
	public void AFailedFetchSaysWhichModuleAndWhatGitSaid() {
		var repo = Publisher(_package, Colors, out _);
		var consumer = ModConsumer(repo, "v1.0.0 generate=used");
		// No rewrite: the module's host does not resolve, as with a missing credential in CI.
		consumer.Environment.Clear();

		var result = consumer.Build("-v:m");

		Assert.NotEqual(0, result.ExitCode);
		Assert.Contains("error PRAGUETOOLS020: praguec: " + Module, result.Text);
		Assert.Contains("Could not resolve host", result.Text);
		Assert.DoesNotContain("praguec exited with code", result.Text);
	}
}
