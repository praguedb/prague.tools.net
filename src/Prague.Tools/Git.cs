namespace Prague.Tools;

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;

internal sealed class GitException : Exception {
	public GitException(string message) : base(message) { }
}

// The machine's git, so its credential helpers, SSH keys and url.insteadOf rules apply
// and private repositories work the way they do on the command line.
internal sealed class Git {
	// A build must fail on missing credentials, not wait for someone to type a password.
	private static readonly Dictionary<string, string> Environment = new() {
		["GIT_TERMINAL_PROMPT"] = "0",
	};

	private readonly string _git;

	public Git(string git) => _git = string.IsNullOrEmpty(git) ? "git" : git;

	// The commit `reference` names in `repository`: a peeled tag first, then a branch,
	// then a full ref name such as refs/heads/main.
	public string ResolveRef(string repository, string reference) {
		// The ^{} pattern asks for the peeled line too: an annotated tag's own SHA names the tag object, not the commit.
		var result = Run(null, "ls-remote", "--", repository, reference, reference + "^{}");
		if (result.ExitCode != 0)
			throw new GitException("git ls-remote " + repository + " failed: " + result.Text);
		return PickRef(result.Output, reference)
			?? throw new GitException(repository + " has no tag or branch named " + reference);
	}

	internal static string? PickRef(IEnumerable<string> lsRemote, string reference) {
		var wanted = new[] { "refs/tags/" + reference + "^{}", "refs/tags/" + reference, "refs/heads/" + reference, reference };
		var found = new string?[wanted.Length];
		foreach (var line in lsRemote) {
			var tab = line.IndexOf('\t');
			if (tab <= 0)
				continue;
			var name = line.Substring(tab + 1).Trim();
			for (var i = 0; i < wanted.Length; i++) {
				if (name == wanted[i])
					found[i] ??= line.Substring(0, tab).Trim().ToLowerInvariant();
			}
		}
		foreach (var sha in found) {
			if (sha is not null)
				return sha;
		}
		return null;
	}

	// Checks out `commit` of `repository` into `directory` (which must not exist),
	// shallow, and sparse to `subPath` when one is given. `reference` is the fallback
	// for servers that refuse to serve a commit by SHA.
	public void Checkout(string repository, string commit, string? reference, string subPath, string directory) {
		Directory.CreateDirectory(directory);
		Must(directory, "init", "-q");
		Must(directory, "remote", "add", "origin", repository);
		if (subPath.Length > 0)
			Must(directory, "sparse-checkout", "set", "--", subPath);

		var fetched = Run(directory, "fetch", "-q", "--depth", "1", "--filter=blob:none", "origin", commit);
		if (fetched.ExitCode != 0) {
			if (reference is null)
				throw new GitException("git fetch " + repository + " " + commit + " failed: " + fetched.Text);
			var byRef = Run(directory, "fetch", "-q", "--depth", "1", "--filter=blob:none", "origin", reference);
			if (byRef.ExitCode != 0)
				throw new GitException("git fetch " + repository + " " + reference + " failed: " + byRef.Text);
			var head = Must(directory, "rev-parse", "FETCH_HEAD^{commit}").Trim().ToLowerInvariant();
			if (head != commit)
				throw new GitException(repository + " " + reference + " is now " + head + ", not the locked " + commit + ", and the server will not serve " + commit + " by SHA. Build with -p:PragueUpdateLock=true to follow the ref.");
		}

		Must(directory, "-c", "advice.detachedHead=false", "checkout", "-q", "FETCH_HEAD");
	}

	private string Must(string? directory, params string[] args) {
		var result = Run(directory, args);
		if (result.ExitCode != 0)
			throw new GitException("git " + string.Join(" ", args) + " failed: " + result.Text);
		return result.Text;
	}

	private ProcessResult Run(string? directory, params string[] args) {
		// A checkout in the cache nests .git/objects/pack/pack-<sha>.promisor several
		// directories deep, past Windows' 260-character limit; Git for Windows lifts the
		// limit with core.longpaths, and other platforms ignore the setting.
		var all = new string[args.Length + 2];
		all[0] = "-c";
		all[1] = "core.longpaths=true";
		Array.Copy(args, 0, all, 2, args.Length);
		try {
			return ProcessRunner.Run(_git, all, directory, Environment);
		} catch (Win32Exception e) {
			throw new GitException("cannot run git (" + _git + "): " + e.Message + ". Install git, or set PragueGit to its path.");
		}
	}
}
