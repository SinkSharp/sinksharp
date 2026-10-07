using System.Collections.Concurrent;
using System.Runtime.CompilerServices;

namespace SinkSharp.Core.Pipeline;

/// <summary>
/// Parses and caches message templates — same approach as Serilog.
/// "Order {OrderId} placed by {UserId}" → ["OrderId", "UserId"]
///
/// First call: parse the template, store result.
/// Every subsequent call with same string: zero-allocation lookup.
///
/// Cache is unbounded but in practice bounded by the number of unique
/// log call sites in an application (typically hundreds, not millions).
/// </summary>
public static class MessageTemplateCache
{
    private static readonly ConcurrentDictionary<string, TemplateToken[]> _cache = new();

    /// <summary>
    /// 
    /// </summary>
    /// <param name="template"></param>
    /// <returns></returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static TemplateToken[] GetOrParse(string template)
        => _cache.GetOrAdd(template, static t => Parse(t));

    private static TemplateToken[] Parse(string template)
    {
        var tokens = new List<TemplateToken>(4);
        var i = 0;
        var textStart = 0;

        while (i < template.Length)
        {
            var c = template[i];

            if (c == '{')
            {
                // Escaped {{ — emit literal {
                if (i + 1 < template.Length && template[i + 1] == '{')
                {
                    if (i > textStart)
                        tokens.Add(TemplateToken.Text(template[textStart..i]));
                    tokens.Add(TemplateToken.Text("{"));
                    i += 2;
                    textStart = i;
                    continue;
                }

                // Flush preceding text
                if (i > textStart)
                    tokens.Add(TemplateToken.Text(template[textStart..i]));

                // Find closing brace
                var close = template.IndexOf('}', i + 1);
                if (close < 0) { i++; continue; }

                var inner    = template[(i + 1)..close];
                var colonIdx = inner.IndexOfAny([':', ',']);
                var name     = colonIdx >= 0 ? inner[..colonIdx] : inner;

                tokens.Add(TemplateToken.Property(name));
                i         = close + 1;
                textStart = i;
            }
            else if (c == '}' && i + 1 < template.Length && template[i + 1] == '}')
            {
                if (i > textStart)
                    tokens.Add(TemplateToken.Text(template[textStart..i]));
                tokens.Add(TemplateToken.Text("}"));
                i += 2;
                textStart = i;
            }
            else
            {
                i++;
            }
        }

        if (textStart < template.Length)
            tokens.Add(TemplateToken.Text(template[textStart..]));

        return [.. tokens];
    }
}

/// <summary>A pre-parsed token from a message template.</summary>
public readonly struct TemplateToken
{
    /// <summary>
    /// IsProperty
    /// </summary>
    public readonly bool   IsProperty;
    /// <summary>
    /// Value  // text literal OR property name
    /// </summary>
    public readonly string Value;      // text literal OR property name

    private TemplateToken(bool isProperty, string value)
    {
        IsProperty = isProperty;
        Value      = value;
    }

    /// <summary>Creates a literal text token.</summary>
    public static TemplateToken Text(string text)         => new(false, text);
    /// <summary>Creates a property placeholder token.</summary>
    public static TemplateToken Property(string name)     => new(true, name);
}
