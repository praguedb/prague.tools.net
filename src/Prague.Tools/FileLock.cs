namespace Prague.Tools;

using System;
using System.IO;
using System.Threading;

// A cross-process lock on a file. Parallel builds of different projects share the
// schema cache, and the inner builds of a multi-targeted project share the lock file.
internal sealed class FileLock : IDisposable {
	private readonly FileStream _stream;

	private FileLock(FileStream stream) => _stream = stream;

	public static FileLock Acquire(string path, TimeSpan timeout) {
		Directory.CreateDirectory(Path.GetDirectoryName(path)!);
		var deadline = DateTime.UtcNow + timeout;
		while (true) {
			try {
				return new(new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None));
			} catch (IOException) when (DateTime.UtcNow < deadline) {
				Thread.Sleep(100);
			} catch (UnauthorizedAccessException) when (DateTime.UtcNow < deadline) {
				Thread.Sleep(100);
			}
		}
	}

	public void Dispose() => _stream.Dispose();
}
