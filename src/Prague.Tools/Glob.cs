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

	/// <summary>Every file under <paramref name="root"/>, as '/'-separated paths relative to it, in ordinal order.</summary>
	public static List<string> ListFiles(string root) {
		var relatives = new List<string>();
		if (!Directory.Exists(root))
			return relatives;
		var prefix = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Length + 1;
		foreach (var file in Directory.GetFiles(root, "*", SearchOption.AllDirectories))
			relatives.Add(Path.GetFullPath(file).Substring(prefix).Replace('\\', '/'));
		relatives.Sort(System.StringComparer.Ordinal);
		return relatives;
	}

	/// <summary>A ';'-separated pattern list, trimmed, empty entries dropped.</summary>
	public static List<string> Split(string patterns) {
		var list = new List<string>();
		foreach (var pattern in patterns.Split(';')) {
			if (pattern.Trim().Length > 0)
				list.Add(pattern.Trim());
		}
		return list;
	}
}
