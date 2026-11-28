namespace Prague.Tools.Tests;

using System.IO;
using Xunit;

public sealed class CommandLineTests {
	[Theory]
	[InlineData("plain", "plain")]
	[InlineData("two words", "\"two words\"")]
	[InlineData("", "\"\"")]
	[InlineData("say \"hi\"", "\"say \\\"hi\\\"\"")]
	[InlineData(@"C:\dir with space\", "\"C:\\dir with space\\\\\"")]
	[InlineData(@"C:\no-space\", @"C:\no-space\")]
	public void QuotesOneArgument(string arg, string expected) => Assert.Equal(expected, CommandLine.Join(new[] { arg }));

	[Fact]
	public void JoinsWithSpaces() => Assert.Equal("generate -I \"a b\" x.prague", CommandLine.Join(new[] { "generate", "-I", "a b", "x.prague" }));
}

public sealed class ManifestTests {
	[Fact]
	public void ReadsPraguecShape() {
		var files = Manifest.ParseFiles("{\n  \"version\": 1,\n  \"files\": [\n    \"Quote.cs\",\n    \"sub/Venue.cs\"\n  ]\n}\n");
		Assert.Equal(new[] { "Quote.cs", "sub/Venue.cs" }, files);
	}

	[Fact]
	public void ReadsEmptyListAndEscapes() {
		Assert.Empty(Manifest.ParseFiles("{\"version\":1,\"files\":[]}"));
		Assert.Equal(new[] { "a\"b\\c/\u00e9.cs" }, Manifest.ParseFiles("{\"files\":[\"a\\\"b\\\\c\\/\\u00e9.cs\"],\"version\":1}"));
	}

	[Theory]
	[InlineData("{\"version\":2,\"files\":[]}")]
	[InlineData("{\"files\":[]}")]
	[InlineData("{\"version\":1,\"files\":[\"a\"")]
	[InlineData("{\"version\":1,\"other\":1}")]
	public void RejectsWhatItCannotRead(string json) => Assert.Throws<System.FormatException>(() => Manifest.ParseFiles(json));
}

public sealed class RefLockTests {
	private const string A = "4f221ecce8c8f5a3cc3008a9564d8cced20e76e2";
	private const string B = "b08ab298b4f4d2a77c2e8817366440a769ec7079";

	[Fact]
	public void RoundTripsSorted() {
		var path = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
		try {
			var refLock = new RefLock();
			refLock.Set("https://z.example/r.git", "v2", B);
			refLock.Set("https://a.example/r.git", "v1", A.ToUpperInvariant().ToLowerInvariant());
			refLock.Save(path);
			Assert.Equal(RefLock.Header + "\nhttps://a.example/r.git v1 " + A + "\nhttps://z.example/r.git v2 " + B + "\n", File.ReadAllText(path));

			var loaded = RefLock.Load(path);
			Assert.True(loaded.TryGet("https://z.example/r.git", "v2", out var commit));
			Assert.Equal(B, commit);
			Assert.False(loaded.TryGet("https://z.example/r.git", "v1", out _));
		} finally {
			File.Delete(path);
		}
	}

	[Fact]
	public void SaveLeavesAnUnchangedFileAlone() {
		var path = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
		try {
			var refLock = new RefLock();
			refLock.Set("r", "v1", A);
			refLock.Save(path);
			var stamp = new System.DateTime(2001, 1, 1, 0, 0, 0, System.DateTimeKind.Utc);
			File.SetLastWriteTimeUtc(path, stamp);
			RefLock.Load(path).Save(path);
			Assert.Equal(stamp, File.GetLastWriteTimeUtc(path));
		} finally {
			File.Delete(path);
		}
	}

	[Fact]
	public void RejectsAbbreviatedCommits() {
		var path = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
		try {
			File.WriteAllText(path, "r v1 4f221ec\n");
			Assert.Throws<System.FormatException>(() => RefLock.Load(path));
		} finally {
			File.Delete(path);
		}
	}

	[Theory]
	[InlineData(A, true)]
	[InlineData("4F221ECCE8C8F5A3CC3008A9564D8CCED20E76E2", true)]
	[InlineData("4f221ec", false)]
	[InlineData("v1.4.0", false)]
	[InlineData("zf221ecce8c8f5a3cc3008a9564d8cced20e76e2", false)]
	public void KnowsAFullCommit(string value, bool expected) => Assert.Equal(expected, Sha.IsCommit(value));
}

public sealed class LsRemoteTests {
	private static readonly string[] Output = {
		"1111111111111111111111111111111111111111\trefs/heads/v1",
		"2222222222222222222222222222222222222222\trefs/tags/v1",
		"3333333333333333333333333333333333333333\trefs/tags/v1^{}",
		"4444444444444444444444444444444444444444\trefs/heads/main",
		"5555555555555555555555555555555555555555\trefs/tags/release/v1",
	};

	[Fact]
	public void PrefersThePeeledTag() => Assert.Equal("3333333333333333333333333333333333333333", Git.PickRef(Output, "v1"));

	[Fact]
	public void FallsBackToTheBranch() => Assert.Equal("4444444444444444444444444444444444444444", Git.PickRef(Output, "main"));

	[Fact]
	public void TakesAFullRefName() => Assert.Equal("4444444444444444444444444444444444444444", Git.PickRef(Output, "refs/heads/main"));

	[Fact]
	public void DoesNotMatchASuffix() => Assert.Null(Git.PickRef(Output, "ain"));
}

public sealed class GlobTests {
	[Theory]
	[InlineData("*.prague", "a.prague", true)]
	[InlineData("*.prague", "sub/a.prague", false)]
	[InlineData("**/*.prague", "a.prague", true)]
	[InlineData("**/*.prague", "sub/deep/a.prague", true)]
	[InlineData("sub/**", "sub/deep/a.prague", true)]
	[InlineData("sub/**", "other/a.prague", false)]
	[InlineData("a?.prague", "ab.prague", true)]
	[InlineData("a?.prague", "a/.prague", false)]
	[InlineData("*.prague", "a.prague.bak", false)]
	[InlineData("a.b.prague", "aXb.prague", false)]
	[InlineData("*.Prague", "a.prague", false)]
	public void Matches(string pattern, string path, bool expected) => Assert.Equal(expected, Glob.Compile(pattern).IsMatch(path));
}
