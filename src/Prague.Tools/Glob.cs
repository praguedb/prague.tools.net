namespace Prague.Tools;

using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

/// <summary>
///   File globs over a directory tree, for a remote item's <c>Files</c>: <c>*</c> and <c>?</c> stay within one path
///   segment, <c>**</c> spans any number of them. Matching is on '/'-separated paths relative to the root and is
///   case-sensitive, as git paths are.
/// </summary>
internal static class Glob {
	public static Regex Compile(string pattern) {
		var segments = pattern.Replace('\\', '/').Trim('/').Split('/');
		var regex = new StringBuilder("^");
		for (var i = 0; i < segments.Length; i++) {
			var last = i == segments.Length - 1;
			if (segments[i] == "**") {
				// "a/**/b" matches a/b, a/x/b, a/x/y/b; a trailing "**" matches everything below.
				regex.Append(last ? ".*" : "(?:[^/]+/)*");
				continue;
			}
			foreach (var c in segments[i]) {
				regex.Append(c switch {
					'*' => "[^/]*",
					'?' => "[^/]",
					_ => Regex.Escape(c.ToString()),
				});
			}
			if (!last)
				regex.Append('/');
		}
		return new Regex(regex.Append('$').ToString(), RegexOptions.CultureInvariant);
	}

	/// <summary>The files under <paramref name="root"/> any pattern matches, full paths in ordinal order of their relative paths.</summary>
	public static List<string> Expand(string root, IEnumerable<string> patterns) {
		var regexes = new List<Regex>();
		foreach (var pattern in patterns)
			regexes.Add(Compile(pattern));

		var relatives = new List<string>();
		if (Directory.Exists(root)) {
			var prefix = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Length + 1;
			foreach (var file in Directory.GetFiles(root, "*", SearchOption.AllDirectories)) {
				var relative = Path.GetFullPath(file).Substring(prefix).Replace('\\', '/');
				foreach (var regex in regexes) {
					if (regex.IsMatch(relative)) {
						relatives.Add(relative);
						break;
					}
				}
			}
		}
		relatives.Sort(System.StringComparer.Ordinal);

		var files = new List<string>(relatives.Count);
		foreach (var relative in relatives)
			files.Add(Path.GetFullPath(Path.Combine(root, relative)));
		return files;
	}
}
