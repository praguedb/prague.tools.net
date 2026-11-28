namespace Prague.Tools;

using System;
using System.Collections.Generic;
using System.Diagnostics;

internal readonly struct ProcessResult {
	public ProcessResult(int exitCode, List<string> output) {
		ExitCode = exitCode;
		Output = output;
	}

	public int ExitCode { get; }

	// stdout and stderr interleaved in arrival order.
	public List<string> Output { get; }

	public string Text => string.Join(Environment.NewLine, Output);
}

internal static class ProcessRunner {
	public static ProcessResult Run(string fileName, IReadOnlyList<string> args, string? workingDirectory = null, IReadOnlyDictionary<string, string>? environment = null) {
		var psi = new ProcessStartInfo(fileName, CommandLine.Join(args)) {
			UseShellExecute = false,
			RedirectStandardOutput = true,
			RedirectStandardError = true,
			RedirectStandardInput = true,
			CreateNoWindow = true,
		};
		if (workingDirectory is not null)
			psi.WorkingDirectory = workingDirectory;
		if (environment is not null) {
			foreach (var pair in environment)
				psi.Environment[pair.Key] = pair.Value;
		}

		var output = new List<string>();
		using var process = new Process { StartInfo = psi };
		process.OutputDataReceived += (_, e) => Collect(output, e.Data);
		process.ErrorDataReceived += (_, e) => Collect(output, e.Data);
		process.Start();
		process.StandardInput.Close();
		process.BeginOutputReadLine();
		process.BeginErrorReadLine();
		process.WaitForExit();
		// The parameterless overload also waits for the redirected streams to drain.
		process.WaitForExit();
		return new(process.ExitCode, output);
	}

	private static void Collect(List<string> output, string? line) {
		if (line is null)
			return;
		lock (output)
			output.Add(line);
	}
}
