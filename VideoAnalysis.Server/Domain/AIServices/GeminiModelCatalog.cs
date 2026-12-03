using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace VideoAnalysis.Server.Domain.AIServices
{
    /// <summary>How a model accepts its thinking configuration.</summary>
    public enum ThinkingMode
    {
        /// <summary>Numeric <c>thinkingConfig.thinkingBudget</c> (Gemini 2.5 / 3.x).</summary>
        Budget,
        /// <summary>Enumerated <c>thinkingConfig.thinkingLevel</c> LOW/MEDIUM/HIGH. A budget is rejected with HTTP 400 (Gemini 4).</summary>
        Level,
    }

    /// <summary>Request-shape capabilities of a Vertex AI Gemini model.</summary>
    /// <param name="ThinkingLevels">
    /// Levels the model accepts (level-mode models; any other level is an HTTP 400). Budget-mode models list the
    /// levels that translate to a budget.
    /// </param>
    public sealed record GeminiModelInfo(
        string Id,
        string DisplayName,
        string LaunchStage,
        ThinkingMode ThinkingMode,
        IReadOnlyList<string> ThinkingLevels,
        bool SupportsExplicitCache,
        bool SupportsVideo,
        bool SupportsGoogleSearch,
        bool SamplingParamsIgnored,
        IReadOnlyList<string> SupportedLocations,
        string? Notes,
        bool IsKnown = true);

    /// <summary>
    /// Known Vertex AI models and their request-shape rules, so callers build a valid
    /// <c>generationConfig</c> for whichever model the admin console selects. Unknown (custom) model ids
    /// get capabilities inferred from their family prefix.
    /// </summary>
    public static class GeminiModelCatalog
    {
        public const string Gemini4Carbon = "gemini-4-carbon";
        public const string Gemini4Neon = "gemini-4-neon";
        public const string Gemini4Argon = "gemini-4-argon";

        /// <summary>Every thinking level any model accepts, lowest first.</summary>
        public static readonly string[] AllThinkingLevels = ["LOW", "MEDIUM", "HIGH", "XHIGH"];
        private static readonly string[] StandardThinkingLevels = ["LOW", "MEDIUM", "HIGH"];

        private static readonly Regex ModelIdPattern = new(@"^[a-z0-9][a-z0-9.\-]{1,62}$", RegexOptions.Compiled);
        private static readonly Regex LocationPattern = new(@"^(global|[a-z]+-[a-z]+[0-9]{1,2})$", RegexOptions.Compiled);

        // All Gemini 4 models: thinking levels only (thinking_budget / MINIMAL → HTTP 400), no explicit context
        // caching (implicit only — the pipeline sends the video first so phases share a prefix), and the backend
        // ignores temperature/top_p/top_k. Vertex serves them from global + the us/eu multi-regions; only global is
        // wired here (VertexRestClient builds regional hosts, not multi-region ones).
        public static IReadOnlyList<GeminiModelInfo> Models { get; } =
        [
            // Google's frontier model (2026-10-28; access-gated to verified enterprise customers — MyCoach has it,
            // smoke-tested with a video + responseSchema on 2026-12-03). Rejects XHIGH. Implicit cache ≥4,096 tokens.
            new(Gemini4Carbon, "Gemini 4 Carbon", "GA", ThinkingMode.Level, StandardThinkingLevels,
                SupportsExplicitCache: false, SupportsVideo: true, SupportsGoogleSearch: true,
                SamplingParamsIgnored: true, SupportedLocations: ["global"],
                Notes: "Google's frontier Gemini 4 model and the agentic-pipeline default. Thinking LOW/MEDIUM/HIGH; implicit caching only; temperature is ignored."),
            // GA 2026-11-18. Google's upgrade path from Argon / 3.1 Pro; cheaper per task than Carbon. Adds XHIGH;
            // frequency/presence penalties and candidateCount > 1 are HTTP 400 (never sent here).
            new(Gemini4Neon, "Gemini 4 Neon", "GA", ThinkingMode.Level, AllThinkingLevels,
                SupportsExplicitCache: false, SupportsVideo: true, SupportsGoogleSearch: true,
                SamplingParamsIgnored: true, SupportedLocations: ["global"],
                Notes: "Balanced Gemini 4 model, cheaper per task than Carbon. Thinking LOW/MEDIUM/HIGH/XHIGH; implicit caching only; temperature is ignored."),
            // GA 2026-10-13. Implicit cache ≥6,144 tokens.
            new(Gemini4Argon, "Gemini 4 Argon", "GA", ThinkingMode.Level, StandardThinkingLevels,
                SupportsExplicitCache: false, SupportsVideo: true, SupportsGoogleSearch: true,
                SamplingParamsIgnored: true, SupportedLocations: ["global"],
                Notes: "Previous agentic-pipeline model. Thinking levels only; implicit caching only (the shared video prefix is discounted automatically); temperature is ignored."),
            new("gemini-3.1-pro-preview", "Gemini 3.1 Pro (Preview)", "Preview", ThinkingMode.Budget, StandardThinkingLevels,
                SupportsExplicitCache: true, SupportsVideo: true, SupportsGoogleSearch: true,
                SamplingParamsIgnored: false, SupportedLocations: ["global"],
                Notes: "Pre-Gemini 4 pipeline baseline; supports explicit context caching across phases."),
            new("gemini-3.1-flash-lite-preview", "Gemini 3.1 Flash-Lite (Preview)", "Preview", ThinkingMode.Budget, StandardThinkingLevels,
                SupportsExplicitCache: true, SupportsVideo: true, SupportsGoogleSearch: true,
                SamplingParamsIgnored: false, SupportedLocations: ["global"],
                Notes: "Low-cost text model used by curriculum and pairing."),
        ];

        public static bool IsValidModelId(string? modelId) => modelId != null && ModelIdPattern.IsMatch(modelId);

        public static bool IsValidLocation(string? location) => location != null && LocationPattern.IsMatch(location);

        /// <summary>Catalog entry for <paramref name="modelId"/>, or capabilities inferred from its family.</summary>
        public static GeminiModelInfo Resolve(string modelId)
        {
            var known = Models.FirstOrDefault(m => string.Equals(m.Id, modelId, StringComparison.OrdinalIgnoreCase));
            if (known != null) return known;

            // Gemini 4+ follows the Gemini 4 request rules; anything else keeps the 3.x (budget) shape. A custom id
            // may take any level — the console's "Test model" call surfaces a 400 for one it rejects.
            bool isGen4Plus = Regex.IsMatch(modelId, @"^gemini-([4-9]|\d{2,})");
            return new GeminiModelInfo(modelId, modelId, "Custom",
                isGen4Plus ? ThinkingMode.Level : ThinkingMode.Budget,
                isGen4Plus ? AllThinkingLevels : StandardThinkingLevels,
                SupportsExplicitCache: !isGen4Plus, SupportsVideo: true, SupportsGoogleSearch: true,
                SamplingParamsIgnored: isGen4Plus, SupportedLocations: [], Notes: null, IsKnown: false);
        }

        public static string BudgetToLevel(int budget) => budget switch
        {
            <= 4096 => "LOW",
            <= 12288 => "MEDIUM",
            _ => "HIGH",
        };

        public static int LevelToBudget(string level) => level.ToUpperInvariant() switch
        {
            "LOW" => 2048,
            "HIGH" => 16384,
            "XHIGH" => 32768,
            _ => 8192,
        };

        /// <summary>
        /// <paramref name="level"/> if <paramref name="model"/> accepts it, else the closest level it does accept
        /// (e.g. XHIGH → HIGH on Carbon), so a level saved for one model never 400s after a model switch.
        /// </summary>
        public static string ClampLevel(GeminiModelInfo model, string level)
        {
            if (model.ThinkingLevels.Count == 0 || model.ThinkingLevels.Contains(level)) return level;
            int rank = Array.IndexOf(AllThinkingLevels, level);
            if (rank < 0) return level; // not a level we know; let Vertex report it
            return model.ThinkingLevels
                .OrderBy(l => Math.Abs(Array.IndexOf(AllThinkingLevels, l) - rank))
                .ThenByDescending(l => Array.IndexOf(AllThinkingLevels, l))
                .First();
        }

        /// <summary>
        /// Builds a <c>generationConfig</c> that is valid for <paramref name="model"/>: emits
        /// <c>thinkingLevel</c> or <c>thinkingBudget</c> per the model's <see cref="ThinkingMode"/> (translating
        /// whichever one was configured), and omits sampling params the model ignores. Keys are added only
        /// when set, so nothing is sent as JSON null.
        /// </summary>
        public static Dictionary<string, object> BuildGenerationConfig(
            GeminiModelInfo model,
            string? thinkingLevel,
            int? thinkingBudget,
            float? temperature,
            int? maxOutputTokens,
            float? topP = null,
            string? responseMimeType = null,
            JsonNode? responseSchema = null)
        {
            var config = new Dictionary<string, object>();

            if (!model.SamplingParamsIgnored)
            {
                if (temperature is { } t) config["temperature"] = t;
                if (topP is { } p) config["topP"] = p;
            }
            if (maxOutputTokens is { } max) config["maxOutputTokens"] = max;
            if (responseMimeType != null) config["responseMimeType"] = responseMimeType;
            if (responseSchema != null) config["responseSchema"] = responseSchema;

            if (model.ThinkingMode == ThinkingMode.Level)
            {
                var level = !string.IsNullOrWhiteSpace(thinkingLevel)
                    ? thinkingLevel.ToUpperInvariant()
                    : thinkingBudget is { } b ? BudgetToLevel(b) : null;
                if (level != null) config["thinkingConfig"] = new Dictionary<string, object> { ["thinkingLevel"] = ClampLevel(model, level) };
            }
            else
            {
                int? budget = thinkingBudget
                    ?? (!string.IsNullOrWhiteSpace(thinkingLevel) ? LevelToBudget(thinkingLevel) : null);
                if (budget != null) config["thinkingConfig"] = new Dictionary<string, object> { ["thinkingBudget"] = budget.Value };
            }

            return config;
        }
    }
}
