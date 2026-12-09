using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace Services.TokenProtector
{
    public record ParsedFileDiff(string Path, string Status, int Additions, int Deletions, string? Patch);

    public static class UnifiedDiffParser
    {
        public static List<ParsedFileDiff> Parse(string diff)
        {
            var result = new List<ParsedFileDiff>();
            if (string.IsNullOrWhiteSpace(diff)) return result;

            var lines = diff.Replace("\r\n", "\n").Split('\n');
            var i = 0;

            while (i < lines.Length)
            {
                if (!lines[i].StartsWith("diff --git ")) { i++; continue; }
                var headerLine = lines[i];
                i++;

                string? oldPath = null, newPath = null;
                var status = "modified";
                var binary = false;

                // header lines up to the first hunk
                for (; i < lines.Length && !lines[i].StartsWith("@@") && !lines[i].StartsWith("diff --git "); i++)
                {
                    var l = lines[i];
                    if (l.StartsWith("new file mode")) status = "added";
                    else if (l.StartsWith("deleted file mode")) status = "removed";
                    else if (l.StartsWith("rename from ")) { status = "renamed"; oldPath = l[12..].Trim(); }
                    else if (l.StartsWith("rename to ")) newPath = l[10..].Trim();
                    else if (l.StartsWith("--- ")) oldPath = CleanPath(l[4..]) ?? oldPath;
                    else if (l.StartsWith("+++ ")) newPath = CleanPath(l[4..]) ?? newPath;
                    else if (l.StartsWith("Binary files") || l.StartsWith("GIT binary patch")) binary = true;
                }

                // hunks until the next file
                var patch = new StringBuilder();
                int add = 0, del = 0;
                for (; i < lines.Length && !lines[i].StartsWith("diff --git "); i++)
                {
                    var l = lines[i];
                    if (patch.Length == 0 && !l.StartsWith("@@")) continue;

                    patch.Append(l).Append('\n');
                    if (l.Length > 0 && l[0] == '+') add++;
                    else if (l.Length > 0 && l[0] == '-') del++;
                }

                // binary files and pure mode changes have no ---/+++ lines: fall back to the "diff --git a/x b/x" header
                var path = newPath ?? oldPath ?? PathFromHeader(headerLine);
                if (path is null) continue;

                result.Add(new ParsedFileDiff(path, status, add, del,
                    binary || patch.Length == 0 ? null : patch.ToString().TrimEnd('\n')));
            }
            return result;
        }

        private static string? PathFromHeader(string header)
        {
            var rest = header["diff --git ".Length..];
            var idx = rest.LastIndexOf(" b/", StringComparison.Ordinal);
            if (idx < 0) return null;
            var p = rest[(idx + 3)..].Trim();
            if (p.Length >= 2 && p[0] == '"' && p[^1] == '"') p = p[1..^1];
            return p.Length == 0 ? null : p;
        }

        private static string? CleanPath(string raw)
        {
            var p = raw.Split('\t')[0].Trim();
            if (p == "/dev/null") return null;
            if (p.Length >= 2 && p[0] == '"' && p[^1] == '"') p = p[1..^1];
            if (p.StartsWith("a/") || p.StartsWith("b/")) p = p[2..];
            return p.Length == 0 ? null : p;
        }
    }

}
