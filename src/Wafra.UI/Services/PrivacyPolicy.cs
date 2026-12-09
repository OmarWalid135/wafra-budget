namespace Wafra.UI.Services;

/// <summary>
/// W69: Wafra's full privacy policy, one bilingual source (embedded <c>Resources/privacy-policy.{en,ar}.md</c>). The same
/// text is published as docs/PRIVACY.md (between the policy markers, checked by PrivacyClaimTests) and rendered in-app
/// under More → Your privacy. Format kept deliberately tiny: "### " headings, "- " bullets, paragraphs, **bold**.
/// </summary>
public static class PrivacyPolicy
{
    public enum BlockKind { Paragraph, Heading, Bullets }

    public sealed record Block(BlockKind Kind, IReadOnlyList<string> Lines);

    /// <summary>The raw markdown for "ar" or "en" (anything else = en), LF line endings, trimmed.</summary>
    public static string Source(string lang)
    {
        var name = $"Wafra.UI.privacy-policy.{(lang == "ar" ? "ar" : "en")}.md";
        using var s = typeof(PrivacyPolicy).Assembly.GetManifestResourceStream(name)
            ?? throw new InvalidOperationException("missing resource " + name);
        using var r = new StreamReader(s);
        return r.ReadToEnd().Replace("\r\n", "\n").Trim();
    }

    public static IReadOnlyList<Block> Parse(string markdown)
    {
        var blocks = new List<Block>();
        List<string>? bullets = null;
        void Flush() { if (bullets is { Count: > 0 }) blocks.Add(new Block(BlockKind.Bullets, bullets)); bullets = null; }
        foreach (var raw in markdown.Replace("\r\n", "\n").Split('\n'))
        {
            var line = raw.TrimEnd();
            if (line.Length == 0) { Flush(); continue; }
            if (line.StartsWith("### ", StringComparison.Ordinal)) { Flush(); blocks.Add(new Block(BlockKind.Heading, [line[4..]])); continue; }
            if (line.StartsWith("- ", StringComparison.Ordinal)) { (bullets ??= []).Add(line[2..]); continue; }
            Flush();
            blocks.Add(new Block(BlockKind.Paragraph, [line]));
        }
        Flush();
        return blocks;
    }

    /// <summary>Splits **bold** runs: (text, bold) pairs.</summary>
    public static IEnumerable<(string Text, bool Bold)> Inline(string line)
    {
        var parts = line.Split("**");
        for (var i = 0; i < parts.Length; i++)
            if (parts[i].Length > 0) yield return (parts[i], i % 2 == 1);
    }
}
