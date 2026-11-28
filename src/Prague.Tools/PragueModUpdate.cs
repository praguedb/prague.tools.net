namespace Prague.Tools;

using System.Collections.Generic;
using System.IO;
using Microsoft.Build.Framework;
using Microsoft.Build.Utilities;

// -p:PragueUpdateLock=true with a prague.mod: `praguec mod download -update` re-resolves every
// required ref and rewrites prague.lock, before generation reads it.
public sealed class PragueModUpdate : Task {
	[Required]
	public string Praguec { get; set; } = "";

	[Required]
	public string ModFile { get; set; } = "";

	public string ModuleCache { get; set; } = "";

	public override bool Execute() {
		var result = Prague.Tools.Praguec.Run(Log, Praguec, new List<string> { "mod", "download", "-update" }, Path.GetDirectoryName(Path.GetFullPath(ModFile)), Prague.Tools.Praguec.Environment(ModuleCache));
		if (result is null)
			return false;
		Prague.Tools.Praguec.LogOutput(Log, result.Value.Output);
		if (result.Value.ExitCode != 0)
			Log.LogError(null, "PRAGUETOOLS024", null, ModFile, 0, 0, 0, 0, "praguec mod download -update exited with code " + result.Value.ExitCode + ".");
		return !Log.HasLoggedErrors;
	}
}
