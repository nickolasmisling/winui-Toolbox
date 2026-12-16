using System;
using System.Collections.Generic;
using System.Text;

namespace Toolbox.Extension.PowerRename.Core;

/// <summary>Culture-invariant case transformations used by the rename engine.</summary>
public static class CaseConverter
{
    public static string Apply(string input, CaseTransform transform)
    {
        if (string.IsNullOrEmpty(input))
        {
            return input;
        }

        return transform switch
        {
            CaseTransform.Lower => input.ToLowerInvariant(),
            CaseTransform.Upper => input.ToUpperInvariant(),
            CaseTransform.TitleCase => ToTitleCase(input),
            CaseTransform.CamelCase => ToCamelCase(input),
            CaseTransform.SnakeCase => JoinWords(input, "_"),
            CaseTransform.KebabCase => JoinWords(input, "-"),
            _ => input
        };
    }

    public static string ToTitleCase(string input)
    {
        var sb = new StringBuilder(input.Length);
        bool startOfWord = true;
        foreach (char c in input)
        {
            if (char.IsLetter(c))
            {
                sb.Append(startOfWord ? char.ToUpperInvariant(c) : char.ToLowerInvariant(c));
                startOfWord = false;
            }
            else
            {
                sb.Append(c);
                // Digits and apostrophes continue a word; everything else starts a new one.
                startOfWord = !(char.IsDigit(c) || c == '\'' || c == '\u2019');
            }
        }

        return sb.ToString();
    }

    public static string ToCamelCase(string input)
    {
        List<string> words = SplitWords(input);
        if (words.Count == 0)
        {
            return input;
        }

        var sb = new StringBuilder();
        for (int i = 0; i < words.Count; i++)
        {
            string w = words[i].ToLowerInvariant();
            if (i > 0 && w.Length > 0)
            {
                w = char.ToUpperInvariant(w[0]) + w.Substring(1);
            }

            sb.Append(w);
        }

        return sb.ToString();
    }

    private static string JoinWords(string input, string separator)
    {
        List<string> words = SplitWords(input);
        if (words.Count == 0)
        {
            return input;
        }

        return string.Join(separator, words).ToLowerInvariant();
    }

    /// <summary>
    /// Splits on non-alphanumeric characters and on camelCase / ACRONYMWord boundaries.
    /// Digits stay attached to the preceding letters ("img001" is one word).
    /// </summary>
    public static List<string> SplitWords(string s)
    {
        var words = new List<string>();
        var cur = new StringBuilder();
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            if (!char.IsLetterOrDigit(c))
            {
                Flush();
                continue;
            }

            if (cur.Length > 0 && char.IsUpper(c))
            {
                char prev = s[i - 1];
                bool lowerToUpper = char.IsLower(prev);
                bool acronymEnd = char.IsUpper(prev) && i + 1 < s.Length && char.IsLower(s[i + 1]);
                if (lowerToUpper || acronymEnd)
                {
                    Flush();
                }
            }

            cur.Append(c);
        }

        Flush();
        return words;

        void Flush()
        {
            if (cur.Length > 0)
            {
                words.Add(cur.ToString());
                cur.Clear();
            }
        }
    }
}
