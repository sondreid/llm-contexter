namespace LlmContexter.Store;

/// <summary>
/// One pending handoff: a briefing plus the harness it is meant for.
/// <see cref="Consumed"/> is null until a launch claims it.
/// </summary>
public sealed record Handoff(
    string Id,
    string File,
    string Target,
    string? Source,
    string Author,      // agent | transcript
    string? Description,
    string? Created,
    string? Consumed);

/// <summary>
/// Handoffs under ~/.llm-contexter/handoffs: one &lt;id&gt;.md per handoff, the
/// same frontmatter-plus-body shape as a memory (see <see cref="MemoryStore"/>).
/// Unlike a memory, a handoff is one-shot: it targets a single harness and is
/// stamped consumed by the launch that picks it up.
/// </summary>
public sealed class HandoffStore
{
    /// <summary>Newest first.</summary>
    public IReadOnlyList<Handoff> List()
    {
        if (!Directory.Exists(Paths.HandoffsDir))
        {
            return Array.Empty<Handoff>();
        }
        return Directory.GetFiles(Paths.HandoffsDir, "*.md")
            .OrderByDescending(f => f, StringComparer.Ordinal)
            .Select(Load)
            .ToList();
    }

    /// <summary>Exact id, or a unique id prefix — same rule as <see cref="SessionStore.Get"/>.</summary>
    public Handoff? Get(string id)
    {
        var file = FileFor(id);
        if (System.IO.File.Exists(file))
        {
            return Load(file);
        }
        var matches = List().Where(h => h.Id.StartsWith(id, StringComparison.Ordinal)).ToList();
        return matches.Count == 1 ? matches[0] : null;
    }

    /// <summary>The newest unconsumed handoff aimed at this harness, for `handoff=last`.</summary>
    public Handoff? Latest(string target) =>
        List().FirstOrDefault(h => h.Target == target && h.Consumed is null);

    public string LoadBody(Handoff handoff) =>
        Markdown.StripFrontmatter(System.IO.File.ReadAllText(handoff.File)).TrimEnd();

    public Handoff Save(string target, string? source, string author, string? description, string body)
    {
        if (string.IsNullOrWhiteSpace(body))
        {
            throw new ContexterError("handoff briefing is empty — pass it on stdin, with --file, or use --from <id>");
        }
        Directory.CreateDirectory(Paths.HandoffsDir);
        var id = SessionStore.NewId();
        System.IO.File.WriteAllText(FileFor(id),
            $"---\ntarget: {target}\nsource: {source ?? "-"}\nauthor: {author}\n"
            + $"description: {description ?? ""}\ncreated: {DateTime.UtcNow:O}\nconsumed:\n---\n\n{body.Trim()}\n");
        return Get(id)!;
    }

    public void Delete(string id)
    {
        var handoff = Get(id) ?? throw new ContexterError($"no handoff '{id}' — see 'llm-contexter sessions handoff list'");
        System.IO.File.Delete(handoff.File);
    }

    /// <summary>Stamps the handoff consumed. Rewrites only the frontmatter line.</summary>
    public void MarkConsumed(Handoff handoff)
    {
        var text = System.IO.File.ReadAllText(handoff.File);
        System.IO.File.WriteAllText(handoff.File,
            text.Replace("\nconsumed:\n", $"\nconsumed: {DateTime.UtcNow:O}\n"));
    }

    /// <summary>Deletes consumed handoffs older than the cutoff. Returns how many went.</summary>
    public int Prune(DateTime cutoffUtc)
    {
        var pruned = 0;
        foreach (var handoff in List())
        {
            if (handoff.Consumed is null)
            {
                continue;
            }
            if (DateTime.TryParse(handoff.Consumed, out var when) && when >= cutoffUtc)
            {
                continue;
            }
            System.IO.File.Delete(handoff.File);
            pruned++;
        }
        return pruned;
    }

    private static string FileFor(string id) => Path.Combine(Paths.HandoffsDir, $"{id}.md");

    private static Handoff Load(string file)
    {
        var front = Markdown.ReadFrontmatter(file);
        var consumed = front.GetValueOrDefault("consumed");
        var source = front.GetValueOrDefault("source");
        return new Handoff(
            Path.GetFileNameWithoutExtension(file),
            file,
            front.GetValueOrDefault("target") ?? "",
            string.IsNullOrEmpty(source) || source == "-" ? null : source,
            front.GetValueOrDefault("author") ?? "agent",
            front.GetValueOrDefault("description") is { Length: > 0 } d ? d : null,
            front.GetValueOrDefault("created"),
            string.IsNullOrEmpty(consumed) ? null : consumed);
    }
}
