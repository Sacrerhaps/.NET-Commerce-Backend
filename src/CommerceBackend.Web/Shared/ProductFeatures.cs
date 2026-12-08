using System.Globalization;

namespace CommerceBackend.Web.Shared;

/// <summary>
/// Turns the technical line in a product's short description ("TUBE LEG / TRIPLE CHROME LEG") into a readable feature list.
/// The line becomes a list if it consists of "/" separated features (or is all upper case); free-form sentences are not a list
/// (an empty list is returned and the storefront prints the text as is). Features written in all capitals ("ALUMINIUM LEG") or in
/// title case ("Gray Plastic Body": only the first letter of each word is upper case) are put in sentence case ("Aluminium leg",
/// "Gray plastic body"); a feature starting with a lower-case word or written in mixed case is left alone except for
/// capitalizing the first letter. Lower-case conjunctions ("CHROME LEG and ARM") do not count in this check. Single letters ("U leg"),
/// abbreviations with digits (3D) and known abbreviations (TV) stay upper case. Foreign words that Turkish lower-casing would
/// break (CAPPUCCINO, MULTI) come from a dictionary, otherwise "I" would turn into dotless "ı".
/// </summary>
public static class ProductFeatures
{
    static readonly CultureInfo Tr = CultureInfo.GetCultureInfo("tr-TR");
    static readonly HashSet<string> Abbreviations = new(StringComparer.Ordinal) { "TV", "PU", "PP", "USB", "LED", "MDF", "PVC", "ABS" };
    static readonly HashSet<string> Conjunctions = new(StringComparer.Ordinal) { "and", "with", "or" };
    static readonly char[] Separators = ['/', '\n', '\r'];
    // Turkish lower-casing breaks these when written in capitals ("MULTI" becomes "multı"); keys are upper case with a plain "I".
    static readonly Dictionary<string, string> ForeignWords = new(StringComparer.Ordinal)
    {
        ["CAPPUCCINO"] = "cappuccino",
        ["MULTI"] = "multi",
        ["TILT"] = "tilt",
    };

    /// <summary>Readable features in order without duplicates; empty if the short description is blank or not in list form.</summary>
    public static IReadOnlyList<string> List(string? shortDescription)
    {
        if (string.IsNullOrWhiteSpace(shortDescription)) return [];
        if (shortDescription.IndexOfAny(Separators) < 0 && shortDescription.Any(char.IsLower)) return [];

        var result = new List<string>();
        var seen = new HashSet<string>(StringComparer.Create(Tr, true));
        foreach (var part in shortDescription.Split(Separators, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var item = Fix(part);
            if (item.Length > 0 && seen.Add(item)) result.Add(item);
        }
        return result;
    }

    /// <summary>Writes the features as one sentence: the first starts with a capital, the rest are comma separated, ending with a period.</summary>
    public static string Sentence(IReadOnlyList<string> features) =>
        features.Count == 0
            ? ""
            : string.Join(", ", features.Select((o, i) => i == 0 ? o : SmallStartLetter(o))) + ".";

    static string Fix(string part)
    {
        var words = part.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Select(k => k.Trim(',', ';', '.')).Where(k => k.Length > 0).ToList();
        var allLarge = words.Where(k => !Conjunctions.Contains(k)).All(k => !k.Any(char.IsLower));
        if (allLarge || TitleLayout(words)) words = words.Select(Word).ToList();
        var text = string.Join(' ', words);
        return text.Length == 0 ? "" : char.ToUpper(text[0], Tr) + text[1..];
    }

    /// <summary>The part is in title case if, apart from exempt words, every word has only its first letter capitalized.</summary>
    static bool TitleLayout(List<string> words)
    {
        var lettered = words.Where(k => !Exempt(k)).ToList();
        return lettered.Count > 0 && lettered.All(TitleWord);
    }

    /// <summary>Word outside the case rule: no letters, a single letter, an abbreviation, a word with digits, or a lower-case conjunction.</summary>
    static bool Exempt(string k) => !k.Any(char.IsLetter) || k.Length == 1 || Abbreviations.Contains(k) || k.Any(char.IsAsciiDigit) || Conjunctions.Contains(k);

    /// <summary>Word with a capital first letter and lower-case rest ("Plastic"); a capital after a hyphen is allowed ("White-Gray").</summary>
    static bool TitleWord(string k)
    {
        if (!char.IsUpper(k[0])) return false;
        for (var i = 1; i < k.Length; i++)
            if (char.IsUpper(k[i]) && k[i - 1] != '-') return false;
        return true;
    }

    static string Word(string k)
    {
        if (k.Length == 1 && char.IsLetter(k[0])) return k;
        if (Abbreviations.Contains(k)) return k;
        if (k.Any(char.IsAsciiDigit))
        {
            // "3D" and "5D" stay as is; "4'LÜ" becomes "4'lü" (the suffix after the apostrophe is lower-cased).
            var cut = k.IndexOfAny(['\'', '’']);
            return cut < 0 ? k : k[..(cut + 1)] + k[(cut + 1)..].ToLower(Tr);
        }
        // For the dictionary key, dotted "İ" is reduced to plain "I" ("MULTİ" and "MULTI" are the same word).
        return ForeignWords.TryGetValue(k.Replace('İ', 'I').ToUpperInvariant(), out var foreign) ? foreign : k.ToLower(Tr);
    }

    /// <summary>Lower-cases the first letter for use mid-sentence; stays as is if the first word is an abbreviation, a single letter or starts with a digit.</summary>
    static string SmallStartLetter(string item)
    {
        var first = item.Split(' ', 2)[0];
        var onlyStartLetterLarge = first.Length > 1 && char.IsUpper(first[0]) && first[1..].All(c => !char.IsLetter(c) || char.IsLower(c));
        return onlyStartLetterLarge ? char.ToLower(item[0], Tr) + item[1..] : item;
    }
}
