namespace Prague.Tools;

using System;
using System.Collections.Generic;
using System.IO; using System.Runtime.InteropServices;
using Microsoft.Build.Framework;
using Microsoft.Build.Utilities;

// Turns @(PragueSchema) into full paths praguec can read. Local items resolve against
// the project directory. Remote items (Repository + Ref [+ Path]) resolve to a checkout
// in the per-machine cache, fetched on first use and reused from then on, so a build
// with a warm cache and a complete prague.lock touches no network at all.
public sealed class PragueResolveSchemas : Task {
	private static readonly TimeSpan LockTimeout = TimeSpan.FromMinutes(10);

	[Required]
	public ITaskItem[] Schemas { get; set; } = Array.Empty<ITaskItem>();

	[Required]
	public string ProjectDirectory { get; set; } = "";

	public string LockFile { get; set; } = "";

	public string CacheRoot { get; set; } = "";

	public string GitPath { get; set; } = "";

	// False in design-time builds and under PragueOffline.
	public bool AllowNetwork { get; set; } = true;

	// A design-time build skips what it cannot resolve, quietly; a real build fails.
	public bool DesignTime { get; set; }

	public bool UpdateLock { get; set; }

	/// <summary>
	/// The prague.mod praguec will use, found as praguec finds it: walking up from each local
	/// schema's directory. With one, praguec fetches remote modules and owns prague.lock.
	/// </summary>
	[Output]
	public string ModFile { get; set; } = "";

	/// <summary>
	/// The schemas a project's files can import without a lock change: every .prague in the
	/// repository (prague.mod's directory, read from the working tree) and under its `replace` directories.
	/// </summary>
	[Output]
	public ITaskItem[] ModInputs { get; set; } = Array.Empty<ITaskItem>();

	[Output]
	public ITaskItem[] Resolved { get; private set; } = Array.Empty<ITaskItem>();

	// False when a design-time build skipped a remote schema it could not fetch: the
	// targets then leave the previous output alone instead of generating half of it.
	[Output]
	public bool Complete { get; private set; } = true;

	private readonly Dictionary<string, string?> _checkouts = new(StringComparer.Ordinal);
	private readonly Dictionary<string, string> _lockUpdates = new(StringComparer.Ordinal);
	private RefLock? _refLock;
	private Git? _git;

	public override bool Execute() {
		var resolved = new List<ITaskItem>();
		ModFile = FindModFile();
		if (ModFile.Length > 0)
			ModInputs = ModSchemas(ModFile);
		try {
			var names = new HashSet<string>(StringComparer.Ordinal);
			foreach (var item in Schemas) {
				if (item.GetMetadata("Repository").Trim().Length == 0) {
					var local = ResolveLocal(item);
					if (local is not null)
						resolved.Add(local);
					continue;
				}
				if (ModFile.Length > 0) {
					Log.LogError(null, "PRAGUETOOLS012", null, ModFile, 0, 0, 0, 0, "PragueSchema '" + item.ItemSpec + "' has a Repository, but " + ModFile + " is there: with a prague.mod, praguec fetches remote schemas. Add `require <module> <ref>` to prague.mod, import by module path, and drop the remote item.");
					continue;
				}
				if (item.ItemSpec.IndexOfAny(new[] { '*', '?' }) >= 0) {
					Log.LogError(null, "PRAGUETOOLS008", null, null, 0, 0, 0, 0, "PragueSchema '" + item.ItemSpec + "' from " + item.GetMetadata("Repository").Trim() + ": a remote item's Include is a name or one file, never a wildcard. Put the glob in Files.");
					continue;
				}
				if (!names.Add(item.ItemSpec)) {
					Log.LogError(null, "PRAGUETOOLS009", null, null, 0, 0, 0, 0, "PragueSchema '" + item.ItemSpec + "' is declared twice. Give each remote item its own Include name.");
					continue;
				}
				ResolveRemote(item, resolved);
			}

			// One generator per file: two items selecting the same schema would generate its types twice.
			var owners = new Dictionary<string, string>(RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
			foreach (var output in resolved) {
				if (output.GetMetadata("Generate") == "false")
					continue;
				var owner = output.GetMetadata("OriginalItemSpec");
				if (owners.TryGetValue(output.ItemSpec, out var first) && first != owner)
					Log.LogError(null, "PRAGUETOOLS011", null, null, 0, 0, 0, 0, "Schema " + output.ItemSpec + " is selected by both PragueSchema '" + first + "' and '" + owner + "'. Select it from one item only.");
				else
					owners[output.ItemSpec] = owner;
			}
			SaveLock();
		} catch (Exception e) when (e is GitException or IOException or FormatException or UnauthorizedAccessException) {
			Log.LogError(null, "PRAGUETOOLS001", null, LockFile, 0, 0, 0, 0, e.Message);
		}
		Resolved = resolved.ToArray();
		return !Log.HasLoggedErrors;
	}

	private ITaskItem? ResolveLocal(ITaskItem item) {
		if (item.GetMetadata("Files").Trim().Length > 0 || item.GetMetadata("ExcludeFiles").Trim().Length > 0) {
			Log.LogError(null, "PRAGUETOOLS007", null, null, 0, 0, 0, 0, "PragueSchema '" + item.ItemSpec + "' has Files or ExcludeFiles but no Repository: they select schemas in a remote checkout. For local files, use Include and Exclude.");
			return null;
		}
		var file = FullPath(ProjectDirectory, item.ItemSpec);
		// Generate="false": an import root only. A folder is the root; a file contributes its folder.
		if (ImportOnly(item)) {
			var root = Directory.Exists(file) ? file : File.Exists(file) ? Path.GetDirectoryName(file)! : null;
			if (root is null) {
				Log.LogError(null, "PRAGUETOOLS002", null, file, 0, 0, 0, 0, "PragueSchema '" + item.ItemSpec + "' does not exist.");
				return null;
			}
			var roots = ImportRoots(item);
			roots.Add(root);
			return Output(item, root, roots, null);
		}
		if (!File.Exists(file)) {
			Log.LogError(null, "PRAGUETOOLS002", null, file, 0, 0, 0, 0, "PragueSchema '" + item.ItemSpec + "' does not exist.");
			return null;
		}
		return Output(item, file, ImportRoots(item), null);
	}

	private void ResolveRemote(ITaskItem item, List<ITaskItem> resolved) {
		var repository = item.GetMetadata("Repository").Trim();
		var reference = item.GetMetadata("Ref").Trim();
		// One file: Include ends in .prague and there is no Files. Otherwise the item is a folder of schemas:
		// Include names it and Path defaults to it. An explicit Path wins (Include is then only a name), and
		// "." is the whole repository, which is never taken by default.
		var patterns = Glob.Split(item.GetMetadata("Files"));
		var excludes = Glob.Split(item.GetMetadata("ExcludeFiles"));
		var isSet = patterns.Count > 0 || excludes.Count > 0 || !item.ItemSpec.EndsWith(".prague", StringComparison.OrdinalIgnoreCase);
		var path = item.GetMetadata("Path").Trim();
		if (path.Length == 0 && isSet)
			path = item.ItemSpec;
		var subPath = path.Replace('\\', '/').Trim('/');
		if (subPath == ".")
			subPath = "";
		if (reference.Length == 0) {
			Log.LogError(null, "PRAGUETOOLS003", null, null, 0, 0, 0, 0, "PragueSchema '" + item.ItemSpec + "' from " + repository + " needs a Ref: a tag, a branch or a full commit SHA.");
			return;
		}

		var root = Checkout(repository, reference, subPath);
		if (root is null)
			return;
		var source = subPath.Length == 0 ? root : FullPath(root, subPath);
		var where = repository + " at " + reference + (subPath.Length == 0 ? "" : " under " + subPath);

		// An item names one file (today's form: Include ends in .prague, no Files) or is a named set selected by
		// Files (default **/*.prague) minus ExcludeFiles, matched inside Path in the checkout. The globs live in
		// metadata because MSBuild would expand one in Include against this project's own directory, where it
		// matches nothing, and the item would vanish before reaching us.
		var roots = ImportRoots(item);
		roots.Add(source);
		var commit = Path.GetFileName(Path.GetDirectoryName(root)!);

		// Generate="false": the checkout is an import root for the project's other schemas; nothing is selected.
		if (ImportOnly(item)) {
			resolved.Add(Output(item, source, roots, commit));
			return;
		}

		var files = new List<string>();
		if (isSet) {
			var defaulted = patterns.Count == 0;
			if (defaulted)
				patterns.Add("**/*.prague");
			var candidates = Glob.ListFiles(source);
			candidates.Remove(".prague-source");
			var selected = new SortedSet<string>(StringComparer.Ordinal);
			foreach (var pattern in patterns) {
				var regex = Glob.Compile(pattern);
				var matched = false;
				foreach (var candidate in candidates) {
					if (regex.IsMatch(candidate)) {
						selected.Add(candidate);
						matched = true;
					}
				}
				if (!matched) {
					Log.LogError(null, "PRAGUETOOLS006", null, null, 0, 0, 0, 0, "PragueSchema '" + item.ItemSpec + "': Files pattern '" + pattern + "' matches nothing in " + where + ".");
					return;
				}
			}
			foreach (var exclude in excludes) {
				var regex = Glob.Compile(exclude);
				selected.RemoveWhere(regex.IsMatch);
			}
			if (selected.Count == 0) {
				Log.LogError(null, "PRAGUETOOLS006", null, null, 0, 0, 0, 0, "PragueSchema '" + item.ItemSpec + "': ExcludeFiles leaves no schema in " + where + ".");
				return;
			}
			foreach (var relative in selected)
				files.Add(FullPath(source, relative));
			// The whole repository: say what that took.
			if (defaulted && subPath.Length == 0)
				Log.LogMessage(MessageImportance.High, "Prague.Tools: " + item.ItemSpec + " takes " + selected.Count + " schemas from all of " + repository + ": " + string.Join(", ", selected));
		} else {
			var file = FullPath(source, item.ItemSpec);
			if (!File.Exists(file)) {
				Log.LogError(null, "PRAGUETOOLS004", null, null, 0, 0, 0, 0, "PragueSchema '" + item.ItemSpec + "' is not in " + where + " (looked for " + file + ").");
				return;
			}
			files.Add(file);
		}

		foreach (var file in files)
			resolved.Add(Output(item, file, roots, commit));
	}

	// The checkout directory for repository@reference sparse to subPath, or null when it
	// is not cached and may not be fetched.
	private string? Checkout(string repository, string reference, string subPath) {
		var key = repository + "\n" + reference + "\n" + subPath;
		if (_checkouts.TryGetValue(key, out var known))
			return known;

		var directory = CheckoutUncached(repository, reference, subPath);
		_checkouts[key] = directory;
		return directory;
	}

	private string? CheckoutUncached(string repository, string reference, string subPath) {
		var locked = false;
		string commit;
		if (Sha.IsCommit(reference)) {
			commit = reference.ToLowerInvariant();
		} else if (!UpdateLock && GetLock().TryGet(repository, reference, out var lockedCommit)) {
			commit = lockedCommit;
			locked = true;
		} else {
			if (!NetworkAllowed(repository, reference))
				return null;
			commit = GetGit().ResolveRef(repository, reference);
			if (GetLock().TryGet(repository, reference, out var previous) && previous != commit)
				Log.LogMessage(MessageImportance.High, "prague.lock: " + repository + " " + reference + " moved from " + previous + " to " + commit + ".");
			_lockUpdates[repository + " " + reference] = commit;
			GetLock().Set(repository, reference, commit);
		}

		var directory = CacheDirectory(repository, commit, subPath);
		if (Directory.Exists(directory))
			return directory;
		if (!NetworkAllowed(repository, reference))
			return null;

		using (FileLock.Acquire(directory + ".lock", LockTimeout)) {
			if (Directory.Exists(directory))
				return directory;

			if (locked) {
				// Online anyway: say so when the tag has moved, but keep building what the lock says.
				var current = TryResolve(repository, reference);
				if (current is not null && current != commit)
					Log.LogWarning(null, "PRAGUETOOLS010", null, LockFile, 0, 0, 0, 0, repository + " " + reference + " now points at " + current + "; building the locked " + commit + ". Build with -p:PragueUpdateLock=true to follow it.");
			}

			Log.LogMessage(MessageImportance.High, "Prague.Tools: fetching " + repository + " " + reference + " (" + commit + ")" + (subPath.Length == 0 ? "" : " " + subPath));
			// Short on purpose: every character here is one fewer for git's paths below it.
			var staging = directory + ".t" + Guid.NewGuid().ToString("N").Substring(0, 8);
			try {
				GetGit().Checkout(repository, commit, Sha.IsCommit(reference) ? null : reference, subPath, staging);
				Files.DeleteDirectory(Path.Combine(staging, ".git"));
				File.WriteAllText(Path.Combine(staging, ".prague-source"), repository + "\n" + reference + "\n" + commit + "\n" + subPath + "\n");
				Directory.Move(staging, directory);
			} finally {
				Files.DeleteDirectory(staging);
			}
		}
		return directory;
	}

	private string? TryResolve(string repository, string reference) {
		try {
			return GetGit().ResolveRef(repository, reference);
		} catch (GitException) {
			return null;
		}
	}

	private bool NetworkAllowed(string repository, string reference) {
		if (AllowNetwork)
			return true;
		var text = repository + " " + reference + " is not in the Prague schema cache, and this build may not fetch it" + (DesignTime ? " (design-time build); a normal build will." : " (PragueOffline). Build once online.");
		if (DesignTime) {
			Log.LogMessage(MessageImportance.Normal, text);
			Complete = false;
		}
		else
			Log.LogError(null, "PRAGUETOOLS005", null, null, 0, 0, 0, 0, text);
		return false;
	}

	// <cache>/<hash of repository>/<commit>/<hash of path>: commits never change, so an
	// entry, once moved into place, is never rewritten.
	private string CacheDirectory(string repository, string commit, string subPath) {
		var root = CacheRoot.Length > 0 ? FullPath(ProjectDirectory, CacheRoot) : DefaultCacheRoot();
		var repoKey = Sha.Hex(repository.Trim().TrimEnd('/')).Substring(0, 16);
		var pathKey = subPath.Length == 0 ? "root" : Sha.Hex(subPath).Substring(0, 12);
		return Path.Combine(Path.Combine(Path.Combine(root, repoKey), commit), pathKey);
	}

	internal static string DefaultCacheRoot() {
		var env = Environment.GetEnvironmentVariable("PRAGUE_CACHE");
		if (!string.IsNullOrEmpty(env))
			return Path.GetFullPath(env);
		if (System.Runtime.InteropServices.RuntimeInformation.IsOSPlatform(System.Runtime.InteropServices.OSPlatform.Windows))
			return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "prague", "cache");
		var xdg = Environment.GetEnvironmentVariable("XDG_CACHE_HOME");
		var home = !string.IsNullOrEmpty(xdg) ? xdg! : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".cache");
		return Path.Combine(home, "prague");
	}

	private void SaveLock() {
		if (_lockUpdates.Count == 0 || LockFile.Length == 0)
			return;
		var path = FullPath(ProjectDirectory, LockFile);
		// Inner builds of a multi-targeted project race on this file: merge under a lock.
		using (FileLock.Acquire(Path.Combine(DefaultLockDirectory(), Sha.Hex(path).Substring(0, 16) + ".lock"), LockTimeout)) {
			var current = RefLock.Load(path);
			foreach (var update in _lockUpdates) {
				var space = update.Key.IndexOf(' ');
				current.Set(update.Key.Substring(0, space), update.Key.Substring(space + 1), update.Value);
			}
			current.Save(path);
		}
	}

	private string DefaultLockDirectory() => Path.Combine(CacheRoot.Length > 0 ? FullPath(ProjectDirectory, CacheRoot) : DefaultCacheRoot(), "locks");

	private RefLock GetLock() => _refLock ??= LockFile.Length == 0 ? new RefLock() : RefLock.Load(FullPath(ProjectDirectory, LockFile));

	private Git GetGit() => _git ??= new Git(GitPath);

	private List<string> ImportRoots(ITaskItem item) {
		var roots = new List<string>();
		foreach (var root in item.GetMetadata("ImportRoots").Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries)) {
			if (root.Trim().Length > 0)
				roots.Add(FullPath(ProjectDirectory, root.Trim()));
		}
		return roots;
	}

	private string FindModFile() {
		foreach (var item in Schemas) {
			if (item.GetMetadata("Repository").Trim().Length > 0)
				continue;
			var path = FullPath(ProjectDirectory, item.ItemSpec);
			for (var directory = Directory.Exists(path) ? path : Path.GetDirectoryName(path); !string.IsNullOrEmpty(directory); directory = Path.GetDirectoryName(directory)) {
				var mod = Path.Combine(directory!, "prague.mod");
				if (File.Exists(mod))
					return mod;
			}
		}
		return "";
	}

	// `replace <module> => <dir>`, alone or inside a `replace ( ... )` block; dir is relative to prague.mod.
	private static ITaskItem[] ModSchemas(string modFile) {
		var directory = Path.GetDirectoryName(modFile)!;
		var files = new List<ITaskItem>();
		var seen = new HashSet<string>(StringComparer.Ordinal);
		AddSchemas(directory, files, seen);
		var inBlock = false;
		foreach (var raw in File.ReadAllLines(modFile)) {
			var comment = raw.IndexOf("//", StringComparison.Ordinal);
			var line = (comment >= 0 ? raw.Substring(0, comment) : raw).Trim();
			if (inBlock && line == ")") {
				inBlock = false;
				continue;
			}
			if (line.StartsWith("replace", StringComparison.Ordinal) && line.Substring("replace".Length).Trim() == "(") {
				inBlock = true;
				continue;
			}
			if (!inBlock && !line.StartsWith("replace ", StringComparison.Ordinal))
				continue;
			var arrow = line.IndexOf("=>", StringComparison.Ordinal);
			if (arrow < 0)
				continue;
			var target = Path.GetFullPath(Path.Combine(directory, line.Substring(arrow + 2).Trim()));
			if (Directory.Exists(target))
				AddSchemas(target, files, seen);
		}
		return files.ToArray();
	}

	// Build output, VCS metadata and package folders hold no schemas a build should track.
	private static readonly HashSet<string> SkippedDirectories = new(StringComparer.OrdinalIgnoreCase) { ".git", "bin", "obj", "node_modules" };

	private static void AddSchemas(string directory, List<ITaskItem> files, HashSet<string> seen) {
		foreach (var file in Directory.GetFiles(directory, "*.prague")) {
			if (seen.Add(file))
				files.Add(new TaskItem(file));
		}
		foreach (var child in Directory.GetDirectories(directory)) {
			if (!SkippedDirectories.Contains(Path.GetFileName(child)))
				AddSchemas(child, files, seen);
		}
	}

	private static bool ImportOnly(ITaskItem item) => string.Equals(item.GetMetadata("Generate").Trim(), "false", StringComparison.OrdinalIgnoreCase);

	private static ITaskItem Output(ITaskItem source, string file, List<string> importRoots, string? commit) {
		var output = new TaskItem(file);
		output.SetMetadata("ImportRoots", string.Join(";", importRoots));
		output.SetMetadata("OriginalItemSpec", source.ItemSpec);
		if (ImportOnly(source))
			output.SetMetadata("Generate", "false");
		if (commit is not null) {
			output.SetMetadata("Repository", source.GetMetadata("Repository").Trim());
			output.SetMetadata("Ref", source.GetMetadata("Ref").Trim());
			output.SetMetadata("Commit", commit);
		}
		return output;
	}

	private static string FullPath(string baseDirectory, string path) => Path.GetFullPath(Path.Combine(baseDirectory, path));
}
