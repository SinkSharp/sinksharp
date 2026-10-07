using Microsoft.Extensions.ObjectPool;
using System.Runtime.CompilerServices;
using System.Text;
using SinkSharp.Core.Abstractions;

namespace SinkSharp.Core.Pipeline;

/// <summary>
/// Renders message templates using the pre-parsed token cache.
/// Zero allocation for the parse step on all calls after the first.
/// StringBuilder is pooled — no string builder allocation either.
/// </summary>
public sealed class DefaultFormatter : IFormatter
{
    private static readonly ObjectPool<StringBuilder> _pool =
        new DefaultObjectPoolProvider().CreateStringBuilderPool(
            initialCapacity: 256,
            maximumRetainedCapacity: 4096);
    /// <summary>Renders the log event's message template, substituting property values for placeholders.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public string Format(LogEvent logEvent)
    {
        var template = logEvent.MessageTemplate;

        // Fast exit — no properties in template
        if (!template.Contains('{'))
            return template;

        // Get pre-parsed tokens from cache — zero allocation after first call
        var tokens = MessageTemplateCache.GetOrParse(template);

        // Fast exit — single text token (no actual placeholders found)
        if (tokens.Length == 1 && !tokens[0].IsProperty)
            return tokens[0].Value;

        var sb = _pool.Get();
        try
        {
            foreach (var token in tokens)
            {
                if (!token.IsProperty)
                {
                    sb.Append(token.Value);
                }
                else if (logEvent.Properties.TryGetValue(token.Value, out var val))
                {
                    sb.Append(val?.ToString() ?? "null");
                }
                else
                {
                    // Unresolved property — keep original {Name} in output
                    sb.Append('{');
                    sb.Append(token.Value);
                    sb.Append('}');
                }
            }
            return sb.ToString();
        }
        finally
        {
            _pool.Return(sb);
        }
    }
}
