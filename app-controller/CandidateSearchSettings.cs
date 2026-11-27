using System.Text.Json.Nodes;

namespace JobSearchControlPanelMac;

internal sealed record CandidateSearchSettings
{
    public bool LanguageEnabled { get; init; } = true;
    public bool IncludeWorkingLanguage { get; init; }
    public string[] Languages { get; init; } = [];
    public string[] RoleTerms { get; init; } = [];
    public int RoleQueryLimit { get; init; } = 8;
    public int LanguagePages { get; init; } = 8;
    public int LanguageSlots { get; init; } = 8;
    public int TargetedPages { get; init; } = 8;
    public int ModelReviews { get; init; } = 90;
    public int StandardFit { get; init; } = 60;
    public int StandardRemoteFit { get; init; } = 65;

    public static CandidateSearchSettings Read(JsonObject root)
    {
        var language = root["language_search"] as JsonObject;
        var settings = root["app_settings"] as JsonObject;
        return new CandidateSearchSettings
        {
            LanguageEnabled = language?["enabled"]?.GetValue<bool>() ?? true,
            IncludeWorkingLanguage = language?["include_working_language"]?.GetValue<bool>() ?? false,
            Languages = ReadLines(language, "languages"),
            RoleTerms = ReadLines(language, "role_terms"),
            RoleQueryLimit = language?["max_role_queries"]?.GetValue<int>() ?? 8,
            LanguagePages = settings?["max_language_search_pages"]?.GetValue<int>() ?? 8,
            LanguageSlots = settings?["language_reserved_slots"]?.GetValue<int>() ?? 8,
            TargetedPages = settings?["max_targeted_board_pages"]?.GetValue<int>() ?? 8,
            ModelReviews = settings?["max_jobs_to_analyze"]?.GetValue<int>() ?? 90,
            StandardFit = root["matching"]?["standard_review_fit"]?.GetValue<int>() ?? 60,
            StandardRemoteFit = root["remote_search"]?["standard_fit_score"]?.GetValue<int>() ?? 65,
        };
    }

    public void Write(JsonObject root)
    {
        ValidateRange(RoleQueryLimit, 0, 32);
        ValidateRange(LanguagePages, 0, 64);
        ValidateRange(LanguageSlots, 0, 30);
        ValidateRange(TargetedPages, 0, 24);
        ValidateRange(ModelReviews, 1, 180);
        ValidateRange(StandardFit, 0, 100);
        ValidateRange(StandardRemoteFit, 0, 100);
        if (Languages.Length > 12 || RoleTerms.Length > 32 || RoleTerms.Any(term => term.Length > 70))
            throw new InvalidDataException("Use at most 12 languages and 32 role interests, each at most 70 characters.");
        var language = root["language_search"] as JsonObject ?? new JsonObject();
        language["enabled"] = LanguageEnabled;
        language["include_working_language"] = IncludeWorkingLanguage;
        language["languages"] = Lines(Languages);
        language["role_terms"] = Lines(RoleTerms);
        language["max_role_queries"] = RoleQueryLimit;
        if (root["language_search"] is null) root["language_search"] = language;
        var settings = root["app_settings"] as JsonObject ?? new JsonObject();
        settings["max_language_search_pages"] = LanguagePages;
        settings["language_reserved_slots"] = LanguageSlots;
        settings["max_targeted_board_pages"] = TargetedPages;
        settings["max_jobs_to_analyze"] = ModelReviews;
        if (root["app_settings"] is null) root["app_settings"] = settings;
        var matching = root["matching"] as JsonObject ?? new JsonObject();
        matching["standard_review_fit"] = StandardFit;
        if (root["matching"] is null) root["matching"] = matching;
        var remote = root["remote_search"] as JsonObject ?? new JsonObject();
        remote["standard_fit_score"] = StandardRemoteFit;
        if (root["remote_search"] is null) root["remote_search"] = remote;
    }

    private static string[] ReadLines(JsonObject? section, string key) =>
        section?[key] is JsonArray values ? values.Select(value => value!.GetValue<string>()).ToArray() : [];

    private static JsonArray Lines(IEnumerable<string> values) =>
        new(values.Select(value => (JsonNode?)JsonValue.Create(value)).ToArray());

    private static void ValidateRange(int value, int minimum, int maximum)
    {
        if (value < minimum || value > maximum)
            throw new InvalidDataException($"Search-setting value must be between {minimum} and {maximum}.");
    }
}
