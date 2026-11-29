namespace Prague.Tools;

using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Build.Utilities;

/// <summary>Runs the praguec binary, restoring its exec bit once if NuGet extraction dropped it.</summary>
internal static class Praguec {
	/// <summary>praguec's exit code when --offline needs a module that is not yet locked and cached.</summary>
	public const int ExitNotCached = 3;

	public static ProcessResult? Run(TaskLoggingHelper log, string praguec, List<string> args, string? workingDirectory, IReadOnlyDictionary<string, string> environment) {
		if (!File.Exists(praguec)) {
			log.LogError(null, "PRAGUETOOLS022", null, null, 0, 0, 0, 0, "praguec is not at " + praguec + ". Prague.Tools ships linux, osx and win binaries for x64 and arm64; on another host set PraguecPath.");
			return null;
		}
		log.LogCommandLine(Microsoft.Build.Framework.MessageImportance.Low, praguec + " " + CommandLine.Join(args));
		try {
			return ProcessRunner.Run(praguec, args, workingDirectory, environment);
		} catch (Win32Exception) when (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows)) {
			var chmod = ProcessRunner.Run("chmod", new[] { "+x", praguec });
			if (chmod.ExitCode != 0) {
				log.LogError(null, "PRAGUETOOLS023", null, null, 0, 0, 0, 0, "praguec at " + praguec + " is not executable and chmod +x failed: " + chmod.Text);
				return null;
			}
			return ProcessRunner.Run(praguec, args, workingDirectory, environment);
		}
	}

	/// <summary>The environment for a praguec run: no git credential prompts, and the module cache if one is set.</summary>
	public static Dictionary<string, string> Environment(string moduleCache) {
		var environment = new Dictionary<string, string> { ["GIT_TERMINAL_PROMPT"] = "0" };
		if (moduleCache.Length > 0)
			environment["PRAGUE_MODCACHE"] = moduleCache;
		return environment;
	}

	/// <summary>
	/// After praguec failed without an MSVS-shaped error: its own lines (a fetch failure with what
	/// git said, a bad prague.mod) become the errors, one per line, so they show at any verbosity.
	/// </summary>
	public static void LogFailure(TaskLoggingHelper log, string code, string file, int exitCode, IEnumerable<string> lines) {
		var any = false;
		foreach (var line in lines) {
			var text = line.Trim();
			if (text.Length == 0 || text.StartsWith("praguec: updated ", System.StringComparison.Ordinal))
				continue;
			log.LogError(null, code, null, file.Length == 0 ? null : file, 0, 0, 0, 0, text);
			any = true;
		}
		if (!any)
			log.LogError(null, code, null, file.Length == 0 ? null : file, 0, 0, 0, 0, "praguec exited with code " + exitCode + ".");
	}

	/// <summary>Logs praguec's output: MSVS-shaped diagnostics as errors and warnings, its lock updates loudly, the rest as messages.</summary>
	public static void LogOutput(TaskLoggingHelper log, IEnumerable<string> lines) {
		foreach (var line in lines) {
			if (line.StartsWith("praguec: updated ", System.StringComparison.Ordinal))
				log.LogMessage(Microsoft.Build.Framework.MessageImportance.High, "Prague.Tools: " + line.Substring("praguec: ".Length));
			else
				log.LogMessageFromText(line, Microsoft.Build.Framework.MessageImportance.Normal);
		}
	}
}
