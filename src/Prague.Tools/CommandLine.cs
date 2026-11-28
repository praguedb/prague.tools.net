namespace Prague.Tools;

using System.Collections.Generic;
using System.Text;

// Joins arguments into one command line that both the Windows CRT parser (what Go's
// os.Args uses) and .NET's Unix splitter read back as the same list. netstandard2.0
// has no ProcessStartInfo.ArgumentList.
internal static class CommandLine {
	public static string Join(IReadOnlyList<string> args) {
		var sb = new StringBuilder();
		for (var i = 0; i < args.Count; i++) {
			if (i > 0)
				sb.Append(' ');
			Append(sb, args[i]);
		}
		return sb.ToString();
	}

	private static void Append(StringBuilder sb, string arg) {
		if (arg.Length > 0 && arg.IndexOfAny(new[] { ' ', '\t', '\n', '\v', '"' }) < 0) {
			sb.Append(arg);
			return;
		}

		sb.Append('"');
		var backslashes = 0;
		foreach (var c in arg) {
			if (c == '\\') {
				backslashes++;
				continue;
			}
			if (c == '"')
				sb.Append('\\', backslashes * 2 + 1);
			else
				sb.Append('\\', backslashes);
			backslashes = 0;
			sb.Append(c);
		}
		sb.Append('\\', backslashes * 2);
		sb.Append('"');
	}
}
