using System.Text.RegularExpressions;

namespace ImageOrganizer.Core;

/// <summary>
/// Several values to filter by, as text a person can type: "jpg jpeg heic" for any of them, "not jpg jpeg heic" for
/// everything else. Commas and semicolons separate too, and a value with one of those or a space in it goes in quotes.
/// With <see cref="Names"/> only commas and semicolons separate: "Apple iPhone 6, Canon EOS 5D".
/// </summary>
public sealed partial record ChoiceList(bool Except, IReadOnlyList<string> Values)
{
    /// <summary>Stands for the empty value, such as files without an extension.</summary>
    public const string None = "(none)";

    private const string Not = "not";

    /// <summary>Whether the values are names, such as cameras: they can have spaces, and are kept as they are written.</summary>
    public bool Names { get; init; }

    /// <summary>
    /// The values, each once whatever its case. Words get lower case and lose a leading "." or "*.";
    /// <paramref name="names"/> stay as they are.
    /// </summary>
    public static ChoiceList Parse(string? text, bool names = false)
    {
        text ??= "";
        var not = LeadingNot().Match(text);
        var values = new List<string>();
        foreach (Match match in (names ? NameParts() : WordParts()).Matches(text[not.Length..]))
        {
            var value = match.Value.Trim().Trim('"');
            value = names ? value.Trim() : value.TrimStart('.', '*').ToLowerInvariant();
            if (value.Length > 0 && !Has(values, value))
                values.Add(value);
        }
        return new ChoiceList(not.Success, values) { Names = names };
    }

    /// <summary>The text that <see cref="Parse"/> reads back as the same.</summary>
    public override string ToString() => (Except ? Not + " " : "") + string.Join(Names ? ", " : " ", Values.Select(Quoted));

    /// <summary>Whether a value is one of those listed, in any case.</summary>
    public bool Contains(string value) => Has(Values, value);

    /// <summary>The same with a value added or taken out.</summary>
    public ChoiceList With(string value, bool chosen) =>
        this with { Values = chosen ? Contains(value) ? Values : [.. Values, value] : Values.Where(v => !Same(v, value)).ToList() };

    private static bool Same(string a, string b) => a.Equals(b, StringComparison.OrdinalIgnoreCase);

    private static bool Has(IEnumerable<string> values, string value) => values.Any(v => Same(v, value));

    private string Quoted(string value) =>
        LeadingNot().IsMatch(value) || value.AsSpan().IndexOfAny(Names ? ",;" : " ,;") >= 0 ? $"\"{value}\"" : value;

    [GeneratedRegex("""^[\s,;]*not(?=[\s,;"]|$)""", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex LeadingNot();

    [GeneratedRegex("""
        "[^"]*"|[^\s,;"]+
        """)]
    private static partial Regex WordParts();

    [GeneratedRegex("""
        "[^"]*"|[^,;"]+
        """)]
    private static partial Regex NameParts();
}
