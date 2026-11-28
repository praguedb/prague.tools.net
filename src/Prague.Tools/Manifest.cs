namespace Prague.Tools;

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

// Reads praguec's --manifest output: {"version":1,"files":["Quote.cs",...]}, paths
// slash-separated and relative to the manifest's directory. A reader for exactly that
// shape, because a task assembly cannot bring System.Text.Json along to netstandard2.0
// hosts without risking a version clash inside Visual Studio.
internal static class Manifest {
	public static List<string> ReadFiles(string path) => ParseFiles(File.ReadAllText(path));

	public static List<string> ParseFiles(string json) {
		var i = 0;
		Expect(json, ref i, '{');
		var files = new List<string>();
		var version = -1;
		SkipWhitespace(json, ref i);
		if (Peek(json, i) == '}')
			throw Invalid("no \"version\"");

		while (true) {
			var key = ReadString(json, ref i);
			Expect(json, ref i, ':');
			SkipWhitespace(json, ref i);
			switch (key) {
				case "version":
					version = ReadInt(json, ref i);
					break;
				case "files":
					Expect(json, ref i, '[');
					SkipWhitespace(json, ref i);
					if (Peek(json, i) == ']') {
						i++;
						break;
					}
					while (true) {
						files.Add(ReadString(json, ref i));
						SkipWhitespace(json, ref i);
						var c = Next(json, ref i);
						if (c == ']')
							break;
						if (c != ',')
							throw Invalid("expected , or ] in \"files\"");
					}
					break;
				default:
					throw Invalid("unexpected key \"" + key + "\"");
			}

			SkipWhitespace(json, ref i);
			var sep = Next(json, ref i);
			if (sep == '}')
				break;
			if (sep != ',')
				throw Invalid("expected , or }");
		}

		if (version != 1)
			throw Invalid("version " + version.ToString(CultureInfo.InvariantCulture) + ", this Prague.Tools reads version 1");
		return files;
	}

	private static string ReadString(string s, ref int i) {
		Expect(s, ref i, '"');
		var sb = new StringBuilder();
		while (true) {
			var c = Next(s, ref i);
			if (c == '"')
				return sb.ToString();
			if (c != '\\') {
				sb.Append(c);
				continue;
			}
			c = Next(s, ref i);
			switch (c) {
				case '"': sb.Append('"'); break;
				case '\\': sb.Append('\\'); break;
				case '/': sb.Append('/'); break;
				case 'b': sb.Append('\b'); break;
				case 'f': sb.Append('\f'); break;
				case 'n': sb.Append('\n'); break;
				case 'r': sb.Append('\r'); break;
				case 't': sb.Append('\t'); break;
				case 'u':
					if (i + 4 > s.Length)
						throw Invalid("truncated \\u escape");
					sb.Append((char)int.Parse(s.Substring(i, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture));
					i += 4;
					break;
				default:
					throw Invalid("bad escape \\" + c);
			}
		}
	}

	private static int ReadInt(string s, ref int i) {
		var start = i;
		while (i < s.Length && s[i] >= '0' && s[i] <= '9')
			i++;
		if (i == start)
			throw Invalid("expected a number");
		return int.Parse(s.Substring(start, i - start), CultureInfo.InvariantCulture);
	}

	private static void Expect(string s, ref int i, char c) {
		SkipWhitespace(s, ref i);
		if (Next(s, ref i) != c)
			throw Invalid("expected " + c);
	}

	private static char Next(string s, ref int i) {
		if (i >= s.Length)
			throw Invalid("unexpected end");
		return s[i++];
	}

	private static char Peek(string s, int i) => i < s.Length ? s[i] : '\0';

	private static void SkipWhitespace(string s, ref int i) {
		while (i < s.Length && char.IsWhiteSpace(s[i]))
			i++;
	}

	private static FormatException Invalid(string why) => new("praguec manifest: " + why);
}
