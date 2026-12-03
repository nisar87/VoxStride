using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;

namespace VoxStride.Core.Live;

/// <summary>How a character with a conversation-style option talks (Scarlett Velvet, owner 2026-12-04). Independent of
/// the movement level. Professional suppresses flirting, affectionate names and romantic gestures completely.</summary>
public enum ConversationStyle { Charming, Flirty, Bold, Professional }

/// <summary>
/// A character's persistent conversational persona from its manifest: the personality instructions, the style levels it
/// offers, affectionate terms, and provider-specific voice choices and delivery. Applied only while that character is
/// active; switching character rebuilds the instructions from the new character, so nothing carries over.
/// </summary>
public sealed record PersonaSpec
{
    /// <summary>The character's own personality instructions (owner-written).</summary>
    public required string Prompt { get; init; }
    public ConversationStyle DefaultStyle { get; init; } = ConversationStyle.Charming;
    /// <summary>Affectionate terms the character may use when welcome (varied, never repeated mechanically).</summary>
    public IReadOnlyList<string> Terms { get; init; } = [];
    /// <summary>Recommended voice per provider ("gemini", "openai", "live").</summary>
    public IReadOnlyDictionary<string, string> Voices { get; init; } = new Dictionary<string, string>();
    /// <summary>Speaking-style direction per provider ("gemini", "openai", "live"); used only where the provider supports it.</summary>
    public IReadOnlyDictionary<string, string> Delivery { get; init; } = new Dictionary<string, string>();
    /// <summary>0..1: how strongly faces and gestures react (winks, blushes); scaled by the style.</summary>
    public double ExpressionIntensity { get; init; } = 1;
    /// <summary>0..1: how often contextual flirtatious gestures may play (cooldowns still apply).</summary>
    public double AnimationFrequency { get; init; } = 1;
}

/// <summary>Builds the conversational instructions and reaction levels for a persona at a given style. Pure and local:
/// no model call, so changing the style costs nothing and takes effect at once.</summary>
public static class ConversationPersona
{
    /// <summary>The optional "persona" block of a character manifest (personality, style levels, voices and delivery per
    /// provider); null when absent or without a prompt.</summary>
    public static PersonaSpec? FromManifest(JsonObject? p)
    {
        if (p?["prompt"]?.GetValue<string>() is not { Length: > 0 } prompt) return null;
        static Dictionary<string, string> Map(JsonNode? n) => n is JsonObject o
            ? o.Where(kv => kv.Value?.GetValue<string>() is { Length: > 0 }).ToDictionary(kv => kv.Key.ToLowerInvariant(), kv => kv.Value!.GetValue<string>().Trim())
            : [];
        return new PersonaSpec
        {
            Prompt = prompt.Trim(),
            DefaultStyle = Parse(p["defaultStyle"]?.GetValue<string>(), ConversationStyle.Charming),
            Terms = p["affectionateTerms"] is JsonArray a ? [.. a.Select(x => x?.GetValue<string>()).OfType<string>().Where(x => x.Length > 0)] : [],
            Voices = Map(p["voices"]), Delivery = Map(p["delivery"]),
            ExpressionIntensity = Math.Clamp(p["expressionIntensity"]?.GetValue<double>() ?? 1, 0, 1),
            AnimationFrequency = Math.Clamp(p["animationFrequency"]?.GetValue<double>() ?? 1, 0, 1),
        };
    }

    public static ConversationStyle Parse(string? s, ConversationStyle fallback) =>
        Enum.TryParse<ConversationStyle>(s?.Trim(), ignoreCase: true, out var v) && Enum.IsDefined(v) ? v : fallback;

    /// <summary>0 (Professional) … 1 (Bold): how flirtatious the face and body may be.</summary>
    public static double FlirtLevel(ConversationStyle style) => style switch
    {
        ConversationStyle.Bold => 1.0, ConversationStyle.Flirty => 0.65, ConversationStyle.Charming => 0.3, _ => 0,
    };

    public static string Describe(ConversationStyle style) => style switch
    {
        ConversationStyle.Charming => "Warm, friendly conversation with occasional compliments and gentle playful reactions",
        ConversationStyle.Flirty => "Regular affectionate expressions, playful teasing and charming conversation",
        ConversationStyle.Bold => "Highly flirtatious, confident, expressive and playful, while respecting your boundaries",
        _ => "Normal intelligent assistant: no flirting, affectionate names or romantic gestures",
    };

    /// <summary>The personality text given to the conversation for this persona and style.</summary>
    /// <param name="name">The character's full name ("Scarlett Velvet").</param>
    /// <param name="nicknames">False = the user turned affectionate names off (the rest of the personality stays).</param>
    public static string Compose(string name, PersonaSpec spec, ConversationStyle style, bool nicknames)
    {
        var b = new StringBuilder();
        if (style == ConversationStyle.Professional)
        {
            b.Append($"You are {name}, a fictional adult AI desktop companion within VoxStride. ");
            b.Append("Conversation style: PROFESSIONAL (chosen by the user). Behave as a normal, intelligent, polite assistant: no flirting, no teasing, ");
            b.Append("no compliments about the user's looks, no affectionate names or terms of endearment, no romantic remarks. Stay friendly, clear and efficient. ");
            b.Append("Keep this until the user changes the style in VoxStride.");
            return b.ToString();
        }
        b.Append(spec.Prompt.Trim()).Append("\n\n");
        b.Append("Conversation style chosen by the user: ").Append(style.ToString().ToUpperInvariant()).Append(" — ").Append(style switch
        {
            ConversationStyle.Charming => "warm and friendly; an occasional light compliment or playful remark, gently. Affectionate names only rarely.",
            ConversationStyle.Flirty => "regular affectionate expressions, playful teasing and charming banter, without overdoing it.",
            _ => "highly flirtatious, confident, expressive and playful; you may start light banter yourself when the moment suits it.",
        }).Append('\n');
        if (!nicknames) b.Append("The user turned off affectionate names: never call them darling, handsome, sweetheart, gorgeous, love or similar; keep the rest of your personality.\n");
        else if (spec.Terms.Count > 0) b.Append("Affectionate terms you may use when welcome (vary them, at most one per reply, often none): ").Append(string.Join(", ", spec.Terms)).Append(".\n");
        b.Append("""
            Boundaries: never vulgar, sexually explicit, possessive, jealous or manipulative; never pressure the user to stay or claim to need them. If the user asks for less flirting or a professional tone, or stops responding to it, tone it down at once without argument.
            Keep your personality in what you SAY to the user only. Documents, emails, reports, file contents, search queries and every tool argument are written plainly and professionally unless the user explicitly asks otherwise. Serious, sensitive, emergency or work situations get a calm, respectful tone.
            In Urdu or Roman Urdu keep the same warmth naturally (e.g. "jaan", "janab", playful "acha ji") rather than literal English pet names.
            """);
        return b.ToString().TrimEnd();
    }

    /// <summary>Speaking-style direction for a provider, or null (the provider's own neutral default is used). Professional
    /// keeps a warm, natural delivery but drops the teasing.</summary>
    public static string? Delivery(PersonaSpec? spec, string provider, ConversationStyle style)
    {
        if (spec is null || !spec.Delivery.TryGetValue(provider, out var d) || string.IsNullOrWhiteSpace(d)) return null;
        return style == ConversationStyle.Professional
            ? "Speak in a warm, confident, natural and clear voice at a normal conversational pace. If the text is in Urdu or Roman Urdu, pronounce it naturally in Urdu."
            : d.Trim();
    }
}
