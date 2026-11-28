namespace Prague.Tools;

using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

// prague.lock: what each remote Ref resolved to, one `<repository> <ref> <commit>` line
// per pair. A locked ref builds its locked commit even after the tag moves; following
// the move is a deliberate `-p:PragueUpdateLock=true`. Commit SHAs used as a Ref need
// no entry.
internal sealed class RefLock {
	public const string Header = "# prague.lock: the commit each remote PragueSchema Ref resolved to. Commit this file.";

	private readonly SortedDictionary<string, string> _entries = new(StringComparer.Ordinal);

	public static RefLock Load(string path) {
		var refLock = new RefLock();
		if (!File.Exists(path))
			return refLock;
		foreach (var raw in File.ReadAllLines(path)) {
			var line = raw.Trim();
			if (line.Length == 0 || line[0] == '#')
				continue;
			var parts = line.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
			if (parts.Length != 3 || !Sha.IsCommit(parts[2]))
				throw new FormatException(path + ": expected `<repository> <ref> <commit>`, got `" + line + "`");
			refLock._entries[Key(parts[0], parts[1])] = parts[2].ToLowerInvariant();
		}
		return refLock;
	}

	public bool TryGet(string repository, string reference, out string commit) => _entries.TryGetValue(Key(repository, reference), out commit!);

	public void Set(string repository, string reference, string commit) => _entries[Key(repository, reference)] = commit;

	public string Render() {
		var sb = new StringBuilder();
		sb.Append(Header).Append('\n');
		foreach (var pair in _entries)
			sb.Append(pair.Key).Append(' ').Append(pair.Value).Append('\n');
		return sb.ToString();
	}

	// Writes only when the content changes, so an unchanged lock keeps its timestamp.
	public void Save(string path) {
		var text = Render();
		if (File.Exists(path) && File.ReadAllText(path) == text)
			return;
		File.WriteAllText(path, text);
	}

	private static string Key(string repository, string reference) => repository + " " + reference;
}

internal static class Sha {
	// A full SHA-1 or SHA-256 object name. Abbreviations are refused: they are not stable.
	public static bool IsCommit(string value) {
		if (value.Length != 40 && value.Length != 64)
			return false;
		foreach (var c in value) {
			if (!(c is >= '0' and <= '9' || c is >= 'a' and <= 'f' || c is >= 'A' and <= 'F'))
				return false;
		}
		return true;
	}

	public static string Hex(string text) {
		using var sha = System.Security.Cryptography.SHA256.Create();
		var hash = sha.ComputeHash(Encoding.UTF8.GetBytes(text));
		var sb = new StringBuilder(hash.Length * 2);
		foreach (var b in hash)
			sb.Append(b.ToString("x2", System.Globalization.CultureInfo.InvariantCulture));
		return sb.ToString();
	}
}
