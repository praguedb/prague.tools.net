namespace Prague.Tools;

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Build.Framework;
using Microsoft.Build.Utilities;

// Runs `praguec generate` over the resolved schemas into a scratch directory, then
// copies into OutputDir only the files whose bytes changed and deletes the ones praguec
// no longer writes. Writes the list of generated files to StampFile, which the targets
// read back as Compile items.
public sealed class PragueGenerate : Task {
	[Required]
	public string Praguec { get; set; } = "";

	[Required]
	public ITaskItem[] Schemas { get; set; } = Array.Empty<ITaskItem>();

	[Required]
	public string OutputDir { get; set; } = "";

	[Required]
	public string WorkDir { get; set; } = "";

	[Required]
	public string StampFile { get; set; } = "";

	public string Language { get; set; } = "cs";

	/// <summary>--imports: none, used or all. Empty leaves praguec's default (and prague.mod's generate=).</summary>
	public string Imports { get; set; } = "";

	/// <summary>--offline: praguec fetches no module.</summary>
	public bool Offline { get; set; }

	/// <summary>A design-time build: a module that is not cached yet skips generation instead of failing.</summary>
	public bool DesignTime { get; set; }

	/// <summary>PRAGUE_MODCACHE for praguec's module cache; empty leaves praguec's default.</summary>
	public string ModuleCache { get; set; } = "";

	/// <summary>
	/// Where to list the generated files that are clients (they register caches with Prague.Kafka),
	/// one per line; deleted when there are none. Empty: not written.
	/// </summary>
	public string ClientsFile { get; set; } = "";

	[Output]
	public ITaskItem[] Generated { get; private set; } = Array.Empty<ITaskItem>();

	/// <summary>Files of an earlier generation deleted because praguec no longer writes them.</summary>
	[Output]
	public ITaskItem[] Deleted { get; private set; } = Array.Empty<ITaskItem>();

	private const string ManifestName = "prague-manifest.json";

	// What a client's registration method calls. The manifest does not say which file is a client,
	// and a type may be named FooClient, so the content decides.
	private const string ClientMarker = "global::Prague.Kafka.KafkaDataCachesDependencyInjection.AddKafkaCaches(";

	private bool _skipped;

	/// <summary>
	/// An .editorconfig in the output directory marking its .cs files generated_code = true, so
	/// analyzers and `dotnet format` leave praguec's output alone without a header in it. Found by
	/// location like any .editorconfig, so no paths to match; not root, so parent settings still apply.
	/// </summary>
	private static void WriteEditorConfig(string outputDir) {
		const string text = "# Written by Prague.Tools: praguec's output is generated code.\n[*.cs]\ngenerated_code = true\n";
		Directory.CreateDirectory(outputDir);
		var path = Path.Combine(outputDir, ".editorconfig");
		if (!File.Exists(path) || File.ReadAllText(path) != text)
			File.WriteAllText(path, text);
	}

	private void WriteClients(List<string> generated) {
		var clients = new List<string>();
		foreach (var file in generated) {
			if (file.EndsWith(".cs", StringComparison.OrdinalIgnoreCase) && File.ReadAllText(file).Contains(ClientMarker))
				clients.Add(file);
		}
		if (clients.Count > 0)
			File.WriteAllLines(ClientsFile, clients);
		else if (File.Exists(ClientsFile))
			File.Delete(ClientsFile);
	}

	private static readonly StringComparer PathComparer = RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

	public override bool Execute() {
		var outputDir = Path.GetFullPath(OutputDir);
		var previous = File.Exists(StampFile) ? File.ReadAllLines(StampFile) : Array.Empty<string>();
		var generated = new List<string>();

		if (Generating().Count > 0) {
			var scratch = Path.Combine(Path.GetFullPath(WorkDir), Guid.NewGuid().ToString("N"));
			try {
				if (!Run(scratch))
					return false;
				if (_skipped)
					return true;
				// Manifest paths are relative to the manifest's directory: keep it inside out/.
				var output = Path.Combine(scratch, "out");
				foreach (var relative in Manifest.ReadFiles(Path.Combine(output, ManifestName))) {
					var destination = Path.GetFullPath(Path.Combine(outputDir, relative));
					Files.CopyIfDifferent(Path.Combine(output, relative), destination);
					generated.Add(destination);
				}
			} catch (Exception e) when (e is IOException or FormatException or UnauthorizedAccessException) {
				Log.LogError(null, "PRAGUETOOLS021", null, null, 0, 0, 0, 0, e.Message);
				return false;
			} finally {
				TryDelete(scratch);
			}
		}

		var keep = new HashSet<string>(generated, PathComparer);
		var deleted = new List<ITaskItem>();
		foreach (var stale in previous) {
			if (stale.Length == 0 || keep.Contains(stale) || !File.Exists(stale))
				continue;
			File.Delete(stale);
			deleted.Add(new TaskItem(stale));
		}
		Deleted = deleted.ToArray();

		Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(StampFile))!);
		File.WriteAllLines(StampFile, generated);
		if (generated.Count > 0)
			WriteEditorConfig(outputDir);
		if (ClientsFile.Length > 0)
			WriteClients(generated);

		var items = new ITaskItem[generated.Count];
		for (var i = 0; i < items.Length; i++)
			items[i] = new TaskItem(generated[i]);
		Generated = items;
		return true;
	}

	private bool Run(string scratch) {
		var args = new List<string> { "generate", "--lang", Language };
		if (Offline)
			args.Add("--offline");
		if (Imports.Length > 0) {
			args.Add("--imports");
			args.Add(Imports);
		}
		foreach (var root in ImportRoots()) {
			args.Add("-I");
			args.Add(root);
		}
		args.Add("-o");
		args.Add(Path.Combine(scratch, "out"));
		args.Add("--error-format");
		args.Add("msvs");
		args.Add("--manifest");
		args.Add(Path.Combine(Path.Combine(scratch, "out"), ManifestName));
		foreach (var schema in Generating())
			args.Add(schema.ItemSpec);

		Directory.CreateDirectory(scratch);
		var result = Prague.Tools.Praguec.Run(Log, Praguec, args, null, Prague.Tools.Praguec.Environment(ModuleCache));
		if (result is null)
			return false;

		if (result.Value.ExitCode == Prague.Tools.Praguec.ExitNotCached) {
			if (DesignTime) {
				// A required module is not fetched yet, and design-time builds never fetch: the first build will.
				Log.LogMessage(MessageImportance.Low, "Prague.Tools: " + result.Value.Text);
				_skipped = true;
				return true;
			}
			Log.LogError(null, "PRAGUETOOLS005", null, null, 0, 0, 0, 0, result.Value.Text + " Build once with the network to fetch it, or turn PragueOffline off.");
			return false;
		}

		// --error-format msvs prints `file(line,col): error CODE: text`, MSBuild's
		// canonical form: those become errors and warnings with a location; any other
		// line is a message.
		Prague.Tools.Praguec.LogOutput(Log, result.Value.Output);

		if (result.Value.ExitCode == 0)
			return true;
		if (!Log.HasLoggedErrors)
			Prague.Tools.Praguec.LogFailure(Log, "PRAGUETOOLS020", "", result.Value.ExitCode, result.Value.Output);
		return false;
	}


	// Each schema's ImportRoots in order, then the schema's own directory (praguec's
	// default, which explicit -I flags would otherwise switch off), without repeats.
	private List<string> ImportRoots() {
		var roots = new List<string>();
		var seen = new HashSet<string>(PathComparer);
		foreach (var schema in Schemas) {
			foreach (var root in schema.GetMetadata("ImportRoots").Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries)) {
				if (seen.Add(root))
					roots.Add(root);
			}
		}
		foreach (var schema in Generating()) {
			var directory = Path.GetDirectoryName(schema.ItemSpec)!;
			if (seen.Add(directory))
				roots.Add(directory);
		}
		return roots;
	}

	/// <summary>The schemas praguec generates: all but Generate="false" items, which only add import roots.</summary>
	private List<ITaskItem> Generating() {
		var list = new List<ITaskItem>();
		foreach (var schema in Schemas) {
			if (!string.Equals(schema.GetMetadata("Generate"), "false", StringComparison.OrdinalIgnoreCase))
				list.Add(schema);
		}
		return list;
	}

	private static void TryDelete(string directory) {
		try {
			Files.DeleteDirectory(directory);
		} catch (IOException) {
		} catch (UnauthorizedAccessException) {
		}
	}
}
