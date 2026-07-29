namespace LlmContexter.Sync;

/// <summary>
/// Shared override safeguard used by project sync (repo writes) and project
/// import (store writes). Returns true when it is safe to overwrite the listed
/// items: nothing to override, <paramref name="force"/> is set, or the user
/// confirms. A non-interactive session never prompts (Invariant #5) — it warns
/// and returns false so the divergent write is skipped.
/// </summary>
public static class OverridePrompt
{
    public static bool Confirm(string lead, IReadOnlyList<string> items, bool force)
    {
        if (items.Count == 0)
        {
            return true;
        }

        Console.Error.WriteLine(lead);
        foreach (var item in items)
        {
            Console.Error.WriteLine($"    {item}");
        }

        if (force)
        {
            Console.Error.WriteLine("    --force given — overriding.");
            return true;
        }
        if (Console.IsInputRedirected)
        {
            Console.Error.WriteLine("    non-interactive session — leaving them unchanged (re-run with --force to override).");
            return false;
        }
        Console.Error.Write("    override? [y/N] ");
        return Console.ReadLine()?.Trim().ToLowerInvariant() is "y" or "yes";
    }
}
