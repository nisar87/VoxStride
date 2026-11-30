using VoxStride.Contracts;

namespace VoxStride.Core.Ux;

/// <summary>Setup facts for one provider. URLs are the providers' own official pages (checked 2026-12-01; sources in
/// docs/intelligence/phases/U10.md). Models come from the app's own list at runtime, not from here.</summary>
public sealed record ProviderGuideEntry(
    ProviderKind Kind,
    string Name,
    string WhatItDoes,
    string KeyUrl,
    string BillingUrl,
    string LimitsUrl,
    string UsageUrl,
    string DocsUrl,
    IReadOnlyList<string> Steps,
    string BillingNote,
    bool NeedsKey);

/// <summary>
/// First-run "bring your own key" guide (U10, B48). Plain words for someone who has never seen an API key. VoxStride has
/// no shared or embedded key: each user uses their own account and pays their provider directly. The guide never asks
/// for a key anywhere except the key box in VoxStride's own setup or settings.
/// </summary>
public static class ProviderGuide
{
    public const string WhatIsAKey =
        "An API key is a long password that lets VoxStride use an AI service from your own account. You create it on the provider's website, copy it, and paste it into the key box here. The provider bills your account for what VoxStride uses; VoxStride itself doesn't charge anything and has no shared key.";

    /// <summary>How keys are stored — accurate to CredentialSecretStore (src/VoxStride.Windows/WindowsServices.cs).</summary>
    public const string KeyStorage =
        "Your key is saved only on this PC, in Windows Credential Manager, as a generic credential named \"VoxStride/provider/<provider>\". Windows keeps it encrypted for your Windows account. It is never written to VoxStride's settings file, logs or diagnostics reports, and it is sent only to that provider's own service. \"Remove key\" deletes it from Credential Manager.";

    public const string NeverShare =
        "Never paste your key into a chat, an email, a diagnostics report or a support request — including a conversation with VoxStride or any AI. Only paste it into the key box. If a key may have leaked, delete it on the provider's website and make a new one.";

    public const string LocalFallback =
        "No key? Simple commands still work without any AI: drive space, opening apps, organizing and searching files, and temp-file cleanup run on this PC. For a fully offline AI you can install Ollama (ollama.com) and a model; it needs a strong graphics card to be quick. Live conversation with the character needs a Gemini key.";

    public const string BudgetExplained =
        "Two kinds of limits protect you. On the provider's website you can set a monthly spending limit; when it's reached the provider refuses requests until the next month or until you raise it. In VoxStride you can set a daily token limit and a per-task limit (AI models & providers › Limits); VoxStride then stops starting new requests and tells you. VoxStride's limits can't cap your bill on their own, so set the provider's limit too.";

    public const string PermissionTutorial =
        "What VoxStride asks before doing: reading things (drive space, file lists, a web page) just happens. Changes you asked for are done and checked afterwards; anything that can't easily be undone (deleting, sending, paying, submitting a form, clicking at a screen position) always asks first, in the approval window or with a spoken \"yes\". Background tasks only start from your own words, only use the folders you allowed, and stop when you say pause or cancel. You can review every step under Tasks.";

    public static readonly IReadOnlyList<ProviderGuideEntry> All =
    [
        new(ProviderKind.Gemini, "Gemini (Google)",
            "Live conversation with the character (talk like a person), typed and classic voice tasks, and cloud speech recognition.",
            "https://aistudio.google.com/apikey", "https://aistudio.google.com/billing", "https://aistudio.google.com/spend",
            "https://aistudio.google.com/usage", "https://ai.google.dev/gemini-api/docs/billing",
            ["Open Google AI Studio's API key page and sign in with your Google account.", "Choose \"Create API key\" and copy it.", "Paste it into the key box below and press \"Save and test connection\"."],
            "New Gemini accounts start on a free tier with lower rate limits. Paid use needs a billing account in AI Studio (prepaid). You can set a monthly spend cap for a project on AI Studio's Spend page.",
            true),
        new(ProviderKind.OpenAI, "OpenAI",
            "Typed and classic voice tasks, cloud speech recognition and natural voice.",
            "https://platform.openai.com/api-keys", "https://platform.openai.com/settings/organization/billing", "https://platform.openai.com/settings/organization/limits",
            "https://platform.openai.com/settings/organization/usage", "https://developers.openai.com/api/docs/quickstart",
            ["Open the OpenAI platform's API keys page and sign in.", "Choose \"Create new secret key\" and copy it (it is shown only once).", "Paste it into the key box below and press \"Save and test connection\"."],
            "API use is billed separately from a ChatGPT subscription; add credit or a payment method under Billing. Under Limits you can set a spending limit; at a hard limit requests are refused.",
            true),
        new(ProviderKind.Claude, "Claude (Anthropic)",
            "Typed and classic voice tasks (it can't transcribe audio or run the live conversation).",
            "https://platform.claude.com/settings/keys", "https://platform.claude.com/settings/billing", "https://platform.claude.com/settings/spend-limits",
            "https://platform.claude.com/usage", "https://platform.claude.com/docs/en/get-api-key",
            ["Open the Claude Console's API keys page (Settings › API keys) and sign in.", "Choose \"Create key\" and copy it.", "Paste it into the key box below and press \"Save and test connection\"."],
            "API use is billed by Anthropic separately from a Claude.ai subscription; buy credits in the Console's billing settings. Your organization has a monthly spend limit for its usage tier, and you can set a lower one on the Spend limits page.",
            true),
        new(ProviderKind.Ollama, "Offline AI (Ollama, on this PC)",
            "Typed and classic voice tasks without sending anything to the internet. No key and no bill; it uses your PC's graphics card.",
            "https://ollama.com/download", "", "", "", "https://ollama.com/download",
            ["Install Ollama from ollama.com and start it.", "Download a model, for example: ollama pull qwen3:8b", "Choose Offline AI under AI models & providers and press \"Test connection\"."],
            "Free. Speed depends on your graphics card (8 GB or more of video memory recommended).",
            false),
    ];

    public static ProviderGuideEntry For(ProviderKind k) => All.First(e => e.Kind == k);

    /// <summary>What to do about a failed connection test, in plain words.</summary>
    public static string Explain(ProviderKind provider, ProviderErrorKind? error)
    {
        var g = For(provider);
        return error switch
        {
            ProviderErrorKind.Unauthorized => $"The key was rejected. Copy it again from {g.KeyUrl} (no spaces before or after), or make a new one there.",
            ProviderErrorKind.RateLimited or ProviderErrorKind.BudgetExceeded => g.NeedsKey
                ? $"The provider says a limit was reached (requests per minute, the free tier, or your spending limit). Wait a minute and try again; check usage at {g.UsageUrl} and billing at {g.BillingUrl}."
                : "Ollama is busy. Wait a moment and try again.",
            ProviderErrorKind.UnsupportedModel => provider == ProviderKind.Ollama
                ? "That model isn't downloaded yet. In a terminal run: ollama pull <model name>, then test again."
                : "Your account can't use that model. Pick another model from the list, then test again.",
            ProviderErrorKind.Timeout or ProviderErrorKind.Disconnected => provider == ProviderKind.Ollama
                ? "Ollama isn't answering. Make sure it's installed and running, then test again."
                : "VoxStride couldn't reach the provider. Check the internet connection, VPN or firewall, then test again.",
            ProviderErrorKind.Refused or ProviderErrorKind.InvalidRequest => "The provider refused the request. Your account may not be set up for API use yet (billing or region). Check your account on the provider's website.",
            ProviderErrorKind.Server => "The provider has a temporary problem. Try again in a few minutes.",
            null => "",
            _ => "Something went wrong. Check the key and the model, then test again.",
        };
    }

    public static readonly IReadOnlyList<(string Problem, string Fix)> CommonFailures =
    [
        ("\"The key was rejected\"", "Copy the key again (it's easy to miss a character), or create a new one on the provider's key page."),
        ("\"Limit reached\" or error 429", "Too many requests, the free tier's limit, or your spending limit. Wait, or check usage and billing on the provider's website."),
        ("\"Model not found\"", "Choose another model in the list; new accounts can't always use every model."),
        ("\"Network error\" or \"Timed out\"", "Check the internet connection, VPN, proxy or firewall."),
        ("Works in the browser but not in VoxStride", "API access is separate from a chat subscription: billing for the API must be set up on the provider's developer website."),
    ];
}
