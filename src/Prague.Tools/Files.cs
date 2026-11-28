namespace Prague.Tools;

using System.IO;

internal static class Files {
	// Directory.Delete refuses read-only files, and git writes its objects read-only.
	public static void DeleteDirectory(string path) {
		if (!Directory.Exists(path))
			return;
		foreach (var file in Directory.GetFiles(path, "*", SearchOption.AllDirectories))
			File.SetAttributes(file, FileAttributes.Normal);
		Directory.Delete(path, recursive: true);
	}

	// Leaves the destination untouched, timestamp and all, when the bytes already match,
	// so regenerating unchanged schemas does not make csc rebuild.
	public static bool CopyIfDifferent(string source, string destination) {
		var bytes = File.ReadAllBytes(source);
		if (File.Exists(destination)) {
			var existing = File.ReadAllBytes(destination);
			if (existing.Length == bytes.Length && Same(existing, bytes))
				return false;
		}
		Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
		File.WriteAllBytes(destination, bytes);
		return true;
	}

	private static bool Same(byte[] a, byte[] b) {
		for (var i = 0; i < a.Length; i++) {
			if (a[i] != b[i])
				return false;
		}
		return true;
	}
}
