namespace Prague.Tools.Tests;

using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using Xunit;

[AttributeUsage(AttributeTargets.Assembly)]
public sealed class RepositoryRootAttribute : Attribute {
	public RepositoryRootAttribute(string path) => Path = path;

	public string Path { get; }
}

// Packs Prague.Tools once per test run under a throwaway version, into a feed and a
// package folder of its own, so the consumers below restore exactly this build.
public sealed class PackageFixture : IDisposable {
	public PackageFixture() {
		Root = Directory.CreateDirectory(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "prague-tools-tests", Guid.NewGuid().ToString("N"))).FullName;
		Feed = Directory.CreateDirectory(System.IO.Path.Combine(Root, "feed")).FullName;
		Version = "0.0.0-test." + DateTime.UtcNow.ToString("yyyyMMddHHmmssfff");
		var repo = typeof(PackageFixture).Assembly.GetCustomAttribute<RepositoryRootAttribute>()!.Path;
		var pack = Dotnet.Run(repo, "pack", System.IO.Path.Combine(repo, "src", "Prague.Tools"), "-c", "Release", "-o", Feed, "-p:Version=" + Version);
		Assert.True(pack.ExitCode == 0, "pack failed:\n" + pack.Text);
	}

	public string Root { get; }

	public string Feed { get; }

	public string Version { get; }

	public void Dispose() {
		try {
			Files.DeleteDirectory(Root);
		} catch (IOException) {
		}
	}
}

[CollectionDefinition("package")]
public sealed class PackageCollection : ICollectionFixture<PackageFixture> { }

internal static class Dotnet {
	public static ProcessResult Run(string directory, params string[] args) => Run(directory, null, args);

	public static ProcessResult Run(string directory, IReadOnlyDictionary<string, string>? extra, params string[] args) {
		var environment = new Dictionary<string, string> {
			// A long-lived MSBuild node would keep an older task assembly loaded.
			["MSBUILDDISABLENODEREUSE"] = "1",
			["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1",
			["DOTNET_NOLOGO"] = "1",
		};
		if (extra is not null) {
			foreach (var pair in extra)
				environment[pair.Key] = pair.Value;
		}
		return ProcessRunner.Run("dotnet", args, directory, environment);
	}
}

// A throwaway project referencing the packed Prague.Tools. Generated code is
// MessagePack-CSharp code; Stubs.cs stands in for the two attributes it uses, so the
// tests need no feed but their own.
internal sealed class Consumer {
	private const string Stubs = """
		namespace MessagePack {
			[System.AttributeUsage(System.AttributeTargets.Class | System.AttributeTargets.Struct)]
			public sealed class MessagePackObjectAttribute : System.Attribute { }

			[System.AttributeUsage(System.AttributeTargets.Property | System.AttributeTargets.Field)]
			public sealed class KeyAttribute : System.Attribute {
				public KeyAttribute(int key) { }
			}
		}
		""";

	private readonly PackageFixture _package;

	public Consumer(PackageFixture package, string items, string targetFrameworks = "net10.0", string properties = "", string? parent = null) {
		_package = package;
		Directory = System.IO.Directory.CreateDirectory(Path.Combine(parent ?? package.Root, "c-" + Guid.NewGuid().ToString("N").Substring(0, 8))).FullName;
		Cache = Path.Combine(Directory, ".cache");
		Write("nuget.config", $"""
			<configuration>
			  <config><add key="globalPackagesFolder" value="{Path.Combine(package.Root, "packages")}" /></config>
			  <packageSources><clear /><add key="feed" value="{package.Feed}" /></packageSources>
			</configuration>
			""");
		Write("Directory.Build.props", "<Project />");
		Write("Directory.Build.targets", "<Project />");
		Write("Stubs.cs", Stubs);
		Write("Consumer.csproj", $"""
			<Project Sdk="Microsoft.NET.Sdk">
			  <PropertyGroup>
			    <TargetFrameworks>{targetFrameworks}</TargetFrameworks>
			    <Nullable>disable</Nullable>
			    <ImplicitUsings>disable</ImplicitUsings>
			    <PragueCacheRoot>{Cache}</PragueCacheRoot>
			    {properties}
			  </PropertyGroup>
			  <ItemGroup>
			    <PackageReference Include="Prague.Tools" Version="{package.Version}" />
			    {items}
			  </ItemGroup>
			</Project>
			""");
	}

	public string Directory { get; }

	public string Cache { get; }

	// Returns the full, normalized path: on Windows that turns schemas/x into schemas\x.
	public string Write(string relative, string content) {
		var path = Path.GetFullPath(Path.Combine(Directory, relative));
		System.IO.Directory.CreateDirectory(Path.GetDirectoryName(path)!);
		File.WriteAllText(path, content);
		return path;
	}

	/// <summary>Extra environment for builds, e.g. git url rewrites for praguec's module fetches.</summary>
	public Dictionary<string, string> Environment { get; } = new();

	public string Generated(string file, string tfm = "net10.0") => Path.Combine(Directory, "obj", "Debug", tfm, "prague", file);

	public ProcessResult Build(params string[] args) {
		var all = new List<string> { "build", Directory };
		all.AddRange(args);
		return Dotnet.Run(Directory, Environment, all.ToArray());
	}

	public ProcessResult BuildOk(params string[] args) {
		var result = Build(args);
		Assert.True(result.ExitCode == 0, "build failed:\n" + result.Text);
		return result;
	}
}

// A git repository on disk, served over file:// the way a remote one is over https.
internal sealed class SchemaRepo {
	public SchemaRepo(string root) {
		Directory = System.IO.Directory.CreateDirectory(Path.Combine(root, "repo-" + Guid.NewGuid().ToString("N").Substring(0, 8))).FullName;
		Url = new Uri(Directory).AbsoluteUri;
		Git("init", "-q", "-b", "main");
		Git("config", "user.email", "tests@example.invalid");
		Git("config", "user.name", "tests");
		Git("config", "commit.gpgsign", "false");
		Git("config", "tag.gpgsign", "false");
	}

	public string Directory { get; }

	public string Url { get; }

	public string Commit(string message, params (string Path, string Content)[] files) {
		foreach (var (relative, content) in files) {
			var path = Path.Combine(Directory, relative);
			System.IO.Directory.CreateDirectory(Path.GetDirectoryName(path)!);
			File.WriteAllText(path, content);
		}
		Git("add", "-A");
		Git("commit", "-q", "-m", message);
		return Git("rev-parse", "HEAD").Trim();
	}

	public void Tag(string name, bool force = false) {
		if (force)
			Git("tag", "-f", "-a", name, "-m", name);
		else
			Git("tag", "-a", name, "-m", name);
	}

	public string Git(params string[] args) {
		var result = ProcessRunner.Run("git", args, Directory);
		Assert.True(result.ExitCode == 0, "git " + string.Join(" ", args) + ":\n" + result.Text);
		return result.Text;
	}
}
