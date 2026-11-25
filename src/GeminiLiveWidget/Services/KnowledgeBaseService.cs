using System.IO;
using System.Text;

namespace GeminiLiveWidget.Services;

/// <summary>
/// Lightweight local Knowledge Base indexer & keyword retriever for .md/.txt notes.
/// </summary>
public static class KnowledgeBaseService
{
    private static readonly string[] AllowedExtensions = [".md", ".txt"];

    public static string BuildContextSnippet(string folderPath, string? query = null, int maxChars = 4000)
    {
        if (string.IsNullOrWhiteSpace(folderPath) || !Directory.Exists(folderPath))
        {
            return string.Empty;
        }

        try
        {
            var files = Directory.EnumerateFiles(folderPath, "*.*", SearchOption.AllDirectories)
                .Where(f => AllowedExtensions.Contains(Path.GetExtension(f), StringComparer.OrdinalIgnoreCase))
                .Take(60)
                .ToList();

            if (files.Count == 0)
            {
                return string.Empty;
            }

            var keywords = string.IsNullOrWhiteSpace(query)
                ? Array.Empty<string>()
                : query.Split([' ', '\t', '\r', '\n', ',', '.', '?', '!'], StringSplitOptions.RemoveEmptyEntries)
                    .Where(w => w.Length >= 2)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToArray();

            var scored = new List<(string Name, string Content, int Score)>();
            foreach (var file in files)
            {
                var text = File.ReadAllText(file, Encoding.UTF8);
                if (string.IsNullOrWhiteSpace(text))
                {
                    continue;
                }

                var score = 0;
                foreach (var kw in keywords)
                {
                    if (text.Contains(kw, StringComparison.OrdinalIgnoreCase))
                    {
                        score++;
                    }
                }
                scored.Add((Path.GetFileName(file), text, score));
            }

            var ordered = keywords.Length > 0
                ? scored.OrderByDescending(s => s.Score).ThenBy(s => s.Name)
                : scored.OrderBy(s => s.Name);

            var sb = new StringBuilder();
            foreach (var item in ordered.Take(5))
            {
                var header = $"### {item.Name}\n";
                if (sb.Length + header.Length >= maxChars)
                {
                    break;
                }

                sb.Append(header);
                var remaining = maxChars - sb.Length - 2;
                var slice = item.Content.Length > remaining ? item.Content[..remaining] : item.Content;
                sb.AppendLine(slice.Trim());
                sb.AppendLine();
                if (sb.Length >= maxChars)
                {
                    break;
                }
            }

            return sb.ToString().Trim();
        }
        catch
        {
            return string.Empty;
        }
    }
}
