using System.Text.RegularExpressions;

namespace LlmContexter.Store;

/// <summary>
/// Skills, projects and memories are directories or files named by the user, so
/// a name is kebab-case only: lowercase letters, digits and dashes, starting with
/// a letter or digit, at most 64 characters. That keeps path separators and dot
/// segments out of a name before it ever reaches Path.Combine.
/// </summary>
internal static class Names
{
    public static void RequireKebab(string name, string kind)
    {
        if (!Regex.IsMatch(name, "^[a-z0-9][a-z0-9-]{0,63}$"))
        {
            throw new ContexterError($"invalid {kind} name '{name}' — use kebab-case (lowercase letters, digits, dashes)");
        }
    }
}
