using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace JobSearchControlPanelMac;

public partial class MainWindow
{
    private readonly ComboBox _profiles = new() { MinWidth = 320 };
    private readonly TextBlock _profileLoadStatus = new() { TextWrapping = TextWrapping.Wrap, FontSize = 12 };
    private int _profileLoadVersion;
    private readonly TextBox _candidateName = new();
    private readonly TextBox _profileId = new() { IsReadOnly = true };
    private readonly TextBox _citizenships = new();
    private readonly TextBox _residence = new();
    private readonly TextBox _languages = new();
    private readonly TextBox _workRights = new();
    private readonly TextBox _visaNotes = LinesBox();
    private readonly ComboBox _cvFallback = new() { ItemsSource = new[] { "Validated cache: same profile + identical CV only", "Stop if fresh extraction fails" } };
    private readonly CheckBox _requireSponsorship = new() { Content = "Require employer sponsorship unless work rights are explicitly declared for that country" };
    private readonly CheckBox _reviewUnknown = new() { Content = "Keep strong-fit vacancies with unconfirmed sponsorship for manual review" };
    private readonly CheckBox _urgentPriority = new() { Content = "Prioritize urgent-start postings with sponsorship evidence (not a visa-speed promise)" };
    private readonly CheckBox _includeInternships = new() { Content = "Include internships / graduate roles, subject to actual eligibility" };
    private readonly TextBox _excludedLevels = new();
    private readonly TextBox _workingLanguage = new();
    private readonly TextBox _minimumFit = NumericBox("60");
    private readonly TextBox _internshipFit = NumericBox("45");
    private readonly TextBox _priorityRoles = LinesBox();
    private readonly TextBox _roleGuidance = LinesBox();
    private readonly TextBox _conditionalGuidance = LinesBox();
    private readonly TextBox _cautions = LinesBox();
    private readonly TextBox _constraints = LinesBox();
    private readonly TextBox _countryGuidance = LinesBox();
    private readonly TextBox _notes = LinesBox();
    private readonly TextBox _ranking = new() { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, Height = 180 };
    private readonly TextBox _modelTimeout = NumericBox("90");
    private readonly CheckBox _languageSearchEnabled = new() { Content = "Add language-focused searches and reserved review slots for this candidate" };
    private readonly CheckBox _searchWorkingLanguage = new() { Content = "Also target the preferred working language (useful for a single-language candidate)" };
    private readonly TextBox _searchLanguages = LinesBox();
    private readonly TextBox _languageRoleTerms = LinesBox();
    private readonly TextBox _languageQueryLimit = NumericBox("8");
    private readonly TextBox _languageSearchPages = NumericBox("8");
    private readonly TextBox _languageSearchSlots = NumericBox("8");
    private readonly TextBox _targetedBoardPages = NumericBox("8");
    private readonly TextBox _modelReviewLimit = NumericBox("90");
    private readonly TextBox _standardFit = NumericBox("60");
    private readonly TextBox _standardRemoteFit = NumericBox("65");
    private readonly CheckBox _remoteEnabled = new() { Content = "Search CV-related remote opportunities alongside relocation" };
    private readonly CheckBox _remoteEmployee = new() { Content = "Employee" };
    private readonly CheckBox _remoteContractor = new() { Content = "Independent contractor / freelance" };
    private readonly CheckBox _worldwide = new() { Content = "Include worldwide remote roles; never infer work eligibility or expand destination countries" };
    private readonly TextBox _remoteRoles = LinesBox();
    private readonly TextBox _remoteTracks = new();
    private readonly TextBox _remoteFit = NumericBox("65");
    private readonly TextBox _remoteSlots = NumericBox("30");
    private readonly TextBox _remotePages = NumericBox("40");
    private readonly TextBox _engineFailures = NumericBox("3");
    private readonly TextBox _engineEmpty = NumericBox("6");
    private readonly TextBox _hostFailures = NumericBox("3");
    private readonly CheckBox _defaultSources = new() { Content = "Use the preserved shared source catalogue" };
    private readonly StackPanel _sourceRows = new() { Spacing = 5 };
    private readonly TextBox _sourceName = new() { PlaceholderText = "New board / employer name" };
    private readonly TextBox _sourceUrl = new() { PlaceholderText = "https://... public jobs page" };
    private readonly TextBox _sourceCountry = new() { Text = "Global", PlaceholderText = "Configured country, Europe or Global" };
    private readonly Dictionary<string, CheckBox> _sourceChecks = [];
    private JsonArray _additionalSources = [];
    private JsonArray _sourceCatalogue = [];
    private JsonObject? _loadedProfile;
    private string _loadedProfilePath = "";
    private string _loadedHash = "";
    private bool _loadedUiState;
    private bool _loadingProfiles;
    private bool _polling;
    private readonly DispatcherTimer _progressTimer = new() { Interval = TimeSpan.FromSeconds(4) };
    private readonly ProgressBar _sourceProgress = new() { Minimum = 0, Maximum = 100, Height = 10 };
    private readonly ProgressBar _fallbackProgress = new() { Minimum = 0, Maximum = 100, Height = 10 };
    private readonly ProgressBar _vacancyProgress = new() { Minimum = 0, Maximum = 100, Height = 10 };
    private readonly TextBlock _progressText = new() { TextWrapping = TextWrapping.Wrap };
    private string? _reportDirectory;

    private static TextBox LinesBox() => new() { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, Height = 76 };
    private static string[] ParseLines(string? value) => (value ?? "").Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    private static string HashFile(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));
    private string PythonPath
    {
        get
        {
            var adjacent = Path.Combine(Path.GetDirectoryName((_scannerPath.Text ?? DefaultScannerPath).Trim())!, ".venv/bin/python");
            return File.Exists(adjacent) ? adjacent : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "default/.venv/bin/python");
        }
    }
    private string ProfileHelperPath => Path.Combine(Path.GetDirectoryName((_scannerPath.Text ?? DefaultScannerPath).Trim())!, "job_scan_profiles.py");

    private Control BuildProfilePicker()
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        panel.Children.Add(_profiles);
        var load = new Button { Content = "Load JSON path" };
        load.Click += async (sender, args) => await LoadSettingsAsync();
        var create = new Button { Content = "New candidate" };
        create.Click += async (sender, args) => await CreateProfileAsync();
        panel.Children.Add(load);
        panel.Children.Add(create);
        _profiles.SelectionChanged += async (sender, args) =>
        {
            if (_operation.IsActive || _loadingProfiles || _profiles.SelectedItem is not ProfileChoice choice || choice.Path == _loadedProfilePath) return;
            if (_loadedProfile is not null && !await ConfirmAsync("Switch candidate", "Switch profiles? Unsaved form changes will be discarded. CVs and existing reports will not be changed."))
            {
                await RefreshProfileChoicesAsync();
                return;
            }
            _profilePath.Text = choice.Path;
            _apiKey.Text = "";
            await LoadSettingsAsync();
        };
        _progressTimer.Tick += async (sender, args) => await RefreshProgressAsync();
        Closed += (sender, args) => _progressTimer.Stop();
        return panel;
    }

    private Control BuildCandidateCard()
    {
        var panel = new StackPanel { Spacing = 9 };
        panel.Children.Add(Pair("Candidate name", _candidateName, "Stable profile ID (not a filename)", _profileId));
        panel.Children.Add(Pair("Citizenship(s), comma-separated; unknown = blank", _citizenships, "Current physical country of residence", _residence));
        panel.Children.Add(Pair("Declared languages, comma-separated (CV evidence is also used)", _languages,
            "Countries with existing work authorization; blank = none confirmed", _workRights));
        panel.Children.Add(Labeled("Visa / permit notes and expiry details (declarations; never automatic proof of eligibility)", _visaNotes));
        panel.Children.Add(new TextBlock { Text = "These are your declarations, not visa advice. Citizenship, a previous job or an employer's location does not establish current work rights. New profiles never copy another person's CV, declarations or cached evidence.", TextWrapping = TextWrapping.Wrap });
        panel.Children.Add(Labeled("CV-extraction failure policy (never another candidate's saved facts)", _cvFallback));
        panel.Children.Add(_requireSponsorship);
        panel.Children.Add(_reviewUnknown);
        panel.Children.Add(_urgentPriority);
        return Card("Candidate information and visa preferences", panel);
    }

    private Control BuildMatchingCard()
    {
        var panel = new StackPanel { Spacing = 9 };
        panel.Children.Add(Pair("Excluded seniority: entry, junior, mid, senior, manager, unknown (comma-separated)", _excludedLevels,
            "Preferred working language (blank = no fixed language)", _workingLanguage));
        panel.Children.Add(Pair("Minimum fit for manual review (0–100)", _minimumFit, "Internship minimum fit (0–100)", _internshipFit));
        panel.Children.Add(_includeInternships);
        panel.Children.Add(Labeled("Preferred roles: one per line. Titles up to 70 characters also guide searches; longer lines are matching guidance only. Never proof of skills.", _priorityRoles));
        var guidance = new StackPanel { Spacing = 7 };
        guidance.Children.Add(Labeled("Strong-fit preferences (not qualification claims)", _roleGuidance));
        guidance.Children.Add(Labeled("Conditional-fit preferences", _conditionalGuidance));
        guidance.Children.Add(Labeled("Cautions: current CV evidence overrides obsolete cautions", _cautions));
        guidance.Children.Add(Labeled("Additional constraints", _constraints));
        guidance.Children.Add(Labeled("Country guidance (manual advice, not proof of sponsorship)", _countryGuidance));
        guidance.Children.Add(Labeled("Candidate notes", _notes));
        guidance.Children.Add(Labeled("Advanced ranking hints (JSON object; blank = no personal ranking hints). These affect discovery, never prove qualifications.", _ranking));
        panel.Children.Add(new Expander { Header = "Advanced matching guidance", Content = guidance });
        panel.Children.Add(_remoteEnabled);
        panel.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16, Children = { _remoteEmployee, _remoteContractor } });
        panel.Children.Add(_worldwide);
        panel.Children.Add(Labeled("Remote role phrases: at most 12 lines; blank = derive from CV", _remoteRoles));
        panel.Children.Add(Pair("Remote minimum fit", _remoteFit, "Reserved detail-review slots", _remoteSlots));
        panel.Children.Add(Pair("Remote search-page limit", _remotePages, "Remote role tracks (comma-separated; other_evidenced supports other professions)", _remoteTracks));
        return Card("Career matching and remote preferences", panel);
    }

    private Control BuildSourcesCard()
    {
        var panel = new StackPanel { Spacing = 8 };
        panel.Children.Add(_defaultSources);
        panel.Children.Add(new TextBlock { Text = "Uncheck a source to exclude it for this profile. Shared sources are preserved, not deleted. Custom sources belong only to the selected profile.", TextWrapping = TextWrapping.Wrap });
        panel.Children.Add(new ScrollViewer { Content = _sourceRows, Height = 230 });
        panel.Children.Add(Pair("Custom source name", _sourceName, "Public HTTPS jobs URL", _sourceUrl));
        panel.Children.Add(Labeled("Source country label (does not expand your country preferences)", _sourceCountry));
        var add = new Button { Content = "Add custom source" };
        add.Click += async (sender, args) =>
        {
            if (string.IsNullOrWhiteSpace(_sourceName.Text) || !Uri.TryCreate(_sourceUrl.Text, UriKind.Absolute, out var uri) || uri.Scheme != "https")
            {
                await ShowNoticeAsync("Source details", "Enter a source name and a public HTTPS jobs URL.");
                return;
            }
            if (_sourceChecks.Keys.Any(name => name.Equals(_sourceName.Text.Trim(), StringComparison.OrdinalIgnoreCase)))
            {
                await ShowNoticeAsync("Duplicate source", "Choose a unique source name.");
                return;
            }
            _additionalSources.Add((JsonNode?)new JsonObject { ["source"] = _sourceName.Text.Trim(), ["url"] = _sourceUrl.Text!.Trim(),
                ["country"] = string.IsNullOrWhiteSpace(_sourceCountry.Text) ? "Global" : _sourceCountry.Text.Trim(), ["role_track"] = "mixed" });
            RebuildSourceRows(_sourceChecks.Where(item => item.Value.IsChecked != true).Select(item => item.Key).ToHashSet());
            _sourceName.Text = _sourceUrl.Text = "";
        };
        panel.Children.Add(add);
        panel.Children.Add(Pair("Disable engine after consecutive failures (1–20)", _engineFailures,
            "Disable engine after consecutive empty pages (1–40)", _engineEmpty));
        panel.Children.Add(Labeled("Detail-host failure limit (1–20)", _hostFailures));
        return Card("Job boards and failure handling", panel);
    }

    private Control BuildCandidateSearchCard()
    {
        var panel = new StackPanel { Spacing = 9 };
        panel.Children.Add(new TextBlock { Text = "These settings belong only to the selected candidate. Blank language/role lists derive from that candidate's CV, declarations and preferred roles. Interests never prove qualifications. Countries and selected source boards remain controlled in their existing tabs.", TextWrapping = TextWrapping.Wrap });
        panel.Children.Add(_languageSearchEnabled);
        panel.Children.Add(_searchWorkingLanguage);
        panel.Children.Add(Labeled("Limit focused searches to these languages: one per line; blank = automatic. Each must appear in the CV or declared languages.", _searchLanguages));
        panel.Children.Add(Labeled("Language-search role interests: one short title per line; blank = derive from CV and preferred roles (up to 32).", _languageRoleTerms));
        panel.Children.Add(Pair("Language/role combinations (0–32)", _languageQueryLimit, "Extra language web queries within primary-page budget (0–64)", _languageSearchPages));
        panel.Children.Add(Pair("Reserved language detail tasks (0–30)", _languageSearchSlots, "Targeted public API searches (0–24)", _targetedBoardPages));
        panel.Children.Add(Labeled("Maximum model-reviewed vacancies (1–180); detail attempts are limited to twice this value. Larger budgets can take longer.", _modelReviewLimit));
        panel.Children.Add(Pair("Standard relocation review score (0–100)", _standardFit, "Standard remote review score (0–100)", _standardRemoteFit));
        panel.Children.Add(new TextBlock { Text = "These standard scores label retained leads as standard or exploratory; they do not change minimum-fit cutoffs, legal eligibility or hard blockers. Minimum fit stays in Preferences. Turning off focused discovery does not disable language assessment, explicitly selected language boards or manual ranking hints.", TextWrapping = TextWrapping.Wrap });
        return Card("Candidate-specific search strategy", panel);
    }

    private static Control Pair(string firstLabel, Control first, string secondLabel, Control second)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*"), ColumnSpacing = 14 };
        grid.Children.Add(Labeled(firstLabel, first));
        var right = Labeled(secondLabel, second);
        Grid.SetColumn(right, 1);
        grid.Children.Add(right);
        return grid;
    }

    private async Task RefreshProfileChoicesAsync()
    {
        var selectedPath = _loadedProfilePath;
        var choices = await Task.Run(() =>
        {
            var directory = Path.Combine(Path.GetDirectoryName(DefaultProfilePath)!, "profiles");
            var paths = new List<string> { DefaultProfilePath, selectedPath };
            if (Directory.Exists(directory)) paths.AddRange(Directory.GetFiles(directory, "*.json"));
            var available = new List<ProfileChoice>();
            foreach (var path in paths.Where(File.Exists).Distinct())
            {
                try
                {
                    var root = JsonNode.Parse(File.ReadAllText(path)) as JsonObject;
                    available.Add(new ProfileChoice(path, GetString(root, "display_name", Path.GetFileNameWithoutExtension(path))));
                }
                catch (JsonException) { }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
            return available;
        }).WaitAsync(TimeSpan.FromSeconds(20));
        if (selectedPath != _loadedProfilePath) return;
        _loadingProfiles = true;
        try
        {
            _profiles.ItemsSource = choices;
            _profiles.SelectedItem = choices.FirstOrDefault(item => item.Path == _loadedProfilePath);
        }
        finally { _loadingProfiles = false; }
    }

    private void LoadCandidateSettings(JsonObject root, string path, string hash, JsonArray catalogue)
    {
        if (GetInt(root, "schema_version", 0) != 2) throw new InvalidDataException("This profile needs version-2 migration; personal built-in defaults are not used.");
        _loadedProfile = (JsonObject)root.DeepClone();
        _loadedProfilePath = path;
        _loadedHash = hash;
        _sourceCatalogue = catalogue;
        _candidateName.Text = GetString(root, "display_name", "");
        _profileId.Text = GetString(root, "profile_id", "");
        var info = root["candidate_info"] as JsonObject;
        _citizenships.Text = GetCountryList(info ?? new(), "citizenships");
        _residence.Text = GetString(info, "current_residence", "unknown");
        _languages.Text = GetCountryList(info ?? new(), "languages");
        _workRights.Text = GetCountryList(info ?? new(), "work_authorizations");
        _visaNotes.Text = GetString(info, "visa_notes", "");
        var visa = root["visa_preferences"] as JsonObject;
        _requireSponsorship.IsChecked = GetBoolean(visa, "require_sponsorship", true);
        _reviewUnknown.IsChecked = GetBoolean(visa, "review_unknown", true);
        _urgentPriority.IsChecked = GetBoolean(visa, "prioritize_urgent", true);
        _cvFallback.SelectedIndex = GetString(root["cv_policy"] as JsonObject, "fallback", "stop") == "same_cv_cache" ? 0 : 1;
        var matching = root["matching"] as JsonObject;
        _excludedLevels.Text = GetCountryList(matching ?? new(), "excluded_seniority");
        _workingLanguage.Text = GetString(matching, "working_language", "");
        _minimumFit.Text = GetInt(matching, "minimum_review_fit", 60).ToString();
        _internshipFit.Text = GetInt(matching, "internship_minimum_fit", 45).ToString();
        _includeInternships.IsChecked = GetBoolean(matching, "include_internships", true);
        foreach (var item in new[] { ("priority_roles", _priorityRoles), ("strong_role_fits", _roleGuidance),
                     ("conditional_role_fits", _conditionalGuidance), ("not_evidenced_or_poor_fit", _cautions), ("non_negotiables", _constraints) })
            item.Item2.Text = GetCountryList(root, item.Item1);
        var remote = root["remote_search"] as JsonObject;
        _remoteEnabled.IsChecked = GetBoolean(remote, "enabled", true);
        var types = GetCountryList(remote ?? new(), "employment_types");
        _remoteEmployee.IsChecked = types.Contains("employee", StringComparison.Ordinal);
        _remoteContractor.IsChecked = types.Contains("contractor", StringComparison.Ordinal);
        _worldwide.IsChecked = GetBoolean(remote, "include_worldwide", true);
        _remoteRoles.Text = GetCountryList(remote ?? new(), "role_terms");
        _remoteTracks.Text = GetCountryList(remote ?? new(), "role_tracks");
        _remoteFit.Text = GetInt(remote, "minimum_fit_score", 65).ToString();
        _remoteSlots.Text = GetInt(remote, "reserved_analysis_slots", 30).ToString();
        _remotePages.Text = GetInt(remote, "max_active_search_pages", 40).ToString();
        var settings = root["app_settings"] as JsonObject;
        _countryGuidance.Text = GetCountryList(root, "country_guidance");
        _notes.Text = GetString(root, "notes", "");
        _ranking.Text = root["ranking"]?.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) ?? "{}";
        _modelTimeout.Text = GetInt(settings, "llm_timeout_seconds", 90).ToString();
        _engineFailures.Text = GetInt(settings, "engine_failure_limit", 3).ToString();
        _engineEmpty.Text = GetInt(settings, "engine_empty_limit", 6).ToString();
        _hostFailures.Text = GetInt(settings, "detail_host_failure_limit", 3).ToString();
        var search = CandidateSearchSettings.Read(root);
        _languageSearchEnabled.IsChecked = search.LanguageEnabled;
        _searchWorkingLanguage.IsChecked = search.IncludeWorkingLanguage;
        _searchLanguages.Text = string.Join(Environment.NewLine, search.Languages);
        _languageRoleTerms.Text = string.Join(Environment.NewLine, search.RoleTerms);
        _languageQueryLimit.Text = search.RoleQueryLimit.ToString();
        _languageSearchPages.Text = search.LanguagePages.ToString();
        _languageSearchSlots.Text = search.LanguageSlots.ToString();
        _targetedBoardPages.Text = search.TargetedPages.ToString();
        _modelReviewLimit.Text = search.ModelReviews.ToString();
        _standardFit.Text = search.StandardFit.ToString();
        _standardRemoteFit.Text = search.StandardRemoteFit.ToString();
        var sources = root["source_preferences"] as JsonObject;
        _defaultSources.IsChecked = GetBoolean(sources, "use_default_sources", true);
        _additionalSources = sources?["additional_sources"]?.DeepClone() as JsonArray ?? [];
        RebuildSourceRows(ParseLines(GetCountryList(sources ?? new(), "disabled_sources")).ToHashSet());
        _autoExtractCv.IsChecked = true;
        _autoExtractCv.IsEnabled = false;
        _apiKey.Text = "";
        _progressTimer.Start();
    }

    private void RebuildSourceRows(HashSet<string> disabled)
    {
        _sourceRows.Children.Clear();
        _sourceChecks.Clear();
        foreach (var item in _sourceCatalogue.OfType<JsonObject>().Concat(_additionalSources.OfType<JsonObject>()).ToList())
        {
            var name = GetString(item, "source", "");
            var checkbox = new CheckBox { Content = name, IsChecked = SourceSelection.IsEnabled(item, disabled), MinWidth = 290 };
            if (_additionalSources.Contains(item))
            {
                checkbox.PropertyChanged += (sender, args) =>
                {
                    if (args.Property == CheckBox.IsCheckedProperty) item["enabled"] = checkbox.IsChecked == true;
                };
            }
            _sourceChecks[name] = checkbox;
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            row.Children.Add(checkbox);
            row.Children.Add(new TextBlock { Text = GetString(item, "url", ""), MaxWidth = 530, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center });
            if (_additionalSources.Contains(item))
            {
                var remove = new Button { Content = "Delete custom source" };
                remove.Click += (sender, args) =>
                {
                    var exclusions = _sourceChecks.Where(pair => pair.Value.IsChecked != true).Select(pair => pair.Key).ToHashSet();
                    _additionalSources.Remove(item);
                    RebuildSourceRows(exclusions);
                };
                row.Children.Add(remove);
            }
            _sourceRows.Children.Add(row);
        }
    }

    private void WriteCandidateSettings(JsonObject root)
    {
        root["schema_version"] = 2;
        root["display_name"] = _candidateName.Text?.Trim() ?? "";
        root["auto_extract_cv"] = true;
        root["candidate_info"] = new JsonObject { ["citizenships"] = ToJsonArray(ParseCountries(_citizenships.Text)),
            ["current_residence"] = string.IsNullOrWhiteSpace(_residence.Text) ? "unknown" : _residence.Text.Trim(),
            ["languages"] = ToJsonArray(ParseCountries(_languages.Text)), ["work_authorizations"] = ToJsonArray(ParseCountries(_workRights.Text)),
            ["visa_notes"] = _visaNotes.Text?.Trim() ?? "" };
        root["visa_preferences"] = new JsonObject { ["require_sponsorship"] = _requireSponsorship.IsChecked == true,
            ["review_unknown"] = _reviewUnknown.IsChecked == true, ["prioritize_urgent"] = _urgentPriority.IsChecked == true };
        root["cv_policy"] = new JsonObject { ["fallback"] = _cvFallback.SelectedIndex == 0 ? "same_cv_cache" : "stop" };
        var matching = root["matching"] as JsonObject ?? new JsonObject();
        matching["excluded_seniority"] = ToJsonArray(ParseCountries(_excludedLevels.Text));
        matching["working_language"] = _workingLanguage.Text?.Trim() ?? "";
        matching["minimum_review_fit"] = StrictInteger(_minimumFit, 0, 100);
        matching["internship_minimum_fit"] = StrictInteger(_internshipFit, 0, 100);
        matching["include_internships"] = _includeInternships.IsChecked == true;
        if (root["matching"] is null) root["matching"] = matching;
        root["country_guidance"] = ToJsonArray(ParseLines(_countryGuidance.Text));
        root["notes"] = _notes.Text?.Trim() ?? "";
        root["ranking"] = JsonNode.Parse(string.IsNullOrWhiteSpace(_ranking.Text) ? "{}" : _ranking.Text) as JsonObject
            ?? throw new InvalidDataException("Ranking hints must be a JSON object.");
        foreach (var item in new[] { ("priority_roles", _priorityRoles), ("strong_role_fits", _roleGuidance),
                     ("conditional_role_fits", _conditionalGuidance), ("not_evidenced_or_poor_fit", _cautions), ("non_negotiables", _constraints) })
            root[item.Item1] = ToJsonArray(ParseLines(item.Item2.Text));
        var remote = root["remote_search"] as JsonObject ?? new JsonObject();
        remote["enabled"] = _remoteEnabled.IsChecked == true;
        remote["employment_types"] = ToJsonArray(new[] { _remoteEmployee.IsChecked == true ? "employee" : "", _remoteContractor.IsChecked == true ? "contractor" : "" }.Where(value => value != ""));
        remote["work_country_scope"] = "configured_countries";
        remote["include_worldwide"] = _worldwide.IsChecked == true;
        remote["role_terms"] = ToJsonArray(ParseLines(_remoteRoles.Text));
        remote["role_tracks"] = ToJsonArray(ParseCountries(_remoteTracks.Text));
        remote["minimum_fit_score"] = StrictInteger(_remoteFit, 0, 100);
        remote["reserved_analysis_slots"] = StrictInteger(_remoteSlots, 0, 90);
        remote["max_active_search_pages"] = StrictInteger(_remotePages, 0, 160);
        root["remote_search"] = remote.DeepClone();
        new CandidateSearchSettings
        {
            LanguageEnabled = _languageSearchEnabled.IsChecked == true,
            IncludeWorkingLanguage = _searchWorkingLanguage.IsChecked == true,
            Languages = ParseLines(_searchLanguages.Text), RoleTerms = ParseLines(_languageRoleTerms.Text),
            RoleQueryLimit = StrictInteger(_languageQueryLimit, 0, 32),
            LanguagePages = StrictInteger(_languageSearchPages, 0, 64), LanguageSlots = StrictInteger(_languageSearchSlots, 0, 30),
            TargetedPages = StrictInteger(_targetedBoardPages, 0, 24), ModelReviews = StrictInteger(_modelReviewLimit, 1, 180),
            StandardFit = StrictInteger(_standardFit, 0, 100), StandardRemoteFit = StrictInteger(_standardRemoteFit, 0, 100),
        }.Write(root);
        root["source_preferences"] = new JsonObject { ["use_default_sources"] = _defaultSources.IsChecked == true,
            ["disabled_sources"] = ToJsonArray(_sourceChecks.Where(pair => pair.Value.IsChecked != true).Select(pair => pair.Key)),
            ["additional_sources"] = _additionalSources.DeepClone() };
    }

    private static int StrictInteger(TextBox box, int minimum, int maximum)
    {
        if (!int.TryParse(box.Text, out var value) || value < minimum || value > maximum)
            throw new InvalidDataException($"Enter an integer between {minimum} and {maximum}; invalid settings are not silently replaced.");
        return value;
    }

    private async Task CreateProfileAsync()
    {
        if (!_operation.TryEnter()) return;
        UpdateActionAvailability();
        var created = false;
        try
        {
            var dialog = new Window { Title = "New candidate profile", Width = 470, Height = 230, WindowStartupLocation = WindowStartupLocation.CenterOwner };
            var name = new TextBox { PlaceholderText = "Candidate display name" };
            var confirmed = false;
            var create = new Button { Content = "Create blank profile" };
            create.Click += (sender, args) => { confirmed = true; dialog.Close(); };
            dialog.Content = new StackPanel { Margin = new Thickness(20), Spacing = 12, Children = { name,
                new TextBlock { Text = "No CV, nationality, work rights, countries or role assumptions will be copied. Configure them before scanning.", TextWrapping = TextWrapping.Wrap }, create } };
            await dialog.ShowDialog(this);
            if (!confirmed || string.IsNullOrWhiteSpace(name.Text)) return;
            var identity = "candidate-" + Guid.NewGuid().ToString("N")[..12];
            var path = Path.Combine(Path.GetDirectoryName(DefaultProfilePath)!, "profiles", identity + ".json");
            var context = new CandidateOperationContext("", (_scannerPath.Text ?? "").Trim(), (_runnerPath.Text ?? "").Trim(), PythonPath, ProfileHelperPath, "", false, _profileLoadVersion);
            var result = await RunPythonAsync(context, null, context.HelperPath, "create", path, identity, name.Text.Trim());
            if (result.ExitCode != 0) throw new InvalidDataException(result.Output);
            _profilePath.Text = path;
            created = true;
        }
        catch (Exception error) { await ShowNoticeAsync("Could not create profile", error.Message); }
        finally { _operation.Exit(); UpdateActionAvailability(); }
        if (created)
        {
            await LoadSettingsAsync();
            _status.Text = "Blank candidate created. Select CV, countries, model and personal declarations before starting.";
        }
    }

    private async Task<(int ExitCode, string Output)> RunControlAsync(CandidateOperationContext context, bool includeApiKey, params string[] arguments)
    {
        CheckContext(context);
        var runner = context.RunnerPath;
        var start = new ProcessStartInfo { FileName = "/bin/zsh", WorkingDirectory = Path.GetDirectoryName(runner),
            UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
        start.ArgumentList.Add("-f");
        start.ArgumentList.Add(runner);
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        foreach (var key in start.Environment.Keys.Where(key => key.StartsWith("JOB_SEARCH_", StringComparison.Ordinal)).ToList()) start.Environment.Remove(key);
        start.Environment["JOB_SEARCH_JOB_DIR"] = Path.GetDirectoryName(runner);
        start.Environment["JOB_SEARCH_BROWSER_DIR"] = Path.GetDirectoryName(context.ScannerPath);
        start.Environment["JOB_SEARCH_SCRIPT_PATH"] = context.ScannerPath;
        start.Environment["JOB_SEARCH_PROFILE_PATH"] = context.ProfilePath;
        if (includeApiKey && context.UseApiKey)
        {
            var key = await RunSecurityCommandAsync("find-generic-password", "-s", KeychainService, "-a", context.KeychainAccount, "-w");
            if (key.ExitCode != 0 || string.IsNullOrWhiteSpace(key.Output)) throw new IOException("No API key saved for this candidate profile.");
            CheckContext(context);
            start.Environment["JOB_SEARCH_LLM_API_KEY"] = key.Output.Trim();
        }
        var seconds = arguments.Contains("--status-json") ? 10 : arguments.Contains("--check") ? 65 : 60;
        return await BoundedProcess.RunAsync(start, TimeSpan.FromSeconds(seconds));
    }

    private async Task RefreshProgressAsync()
    {
        if (_operation.IsActive || _polling || _loadedProfile is null || (_profilePath.Text ?? "").Trim() != _loadedProfilePath) return;
        _polling = true;
        var profile = _loadedProfilePath;
        try
        {
            var context = CaptureContext();
            var result = await RunControlAsync(context, false, "--status-json");
            if (_operation.IsActive || context.Generation != _profileLoadVersion || profile != _loadedProfilePath) return;
            if (result.ExitCode != 0) throw new IOException(result.Output.Trim());
            var snapshot = JsonNode.Parse(result.Output) as JsonObject ?? throw new IOException("Invalid scanner status.");
            var active = GetBoolean(snapshot, "active", false);
            var state = snapshot["state"] as JsonObject;
            var status = GetString(state, "status", active ? "starting" : "not_started");
            if (active && status.StartsWith("completed", StringComparison.Ordinal)) status = "finalizing reports";
            var hasActionError = (_status.Text ?? "").Contains("failed", StringComparison.OrdinalIgnoreCase);
            if (!hasActionError) _status.Text = $"{_candidateName.Text}: {status} | {GetString(state, "phase", "pending")}";
            _workerActive = active;
            UpdateActionAvailability();
            string Bar(string label, string done, string total, ProgressBar bar)
            {
                var count = (state?[done] as JsonArray)?.Count ?? 0;
                var maximum = GetInt(state, total, 0);
                bar.Value = maximum > 0 ? Math.Min(100, 100.0 * count / maximum) : 0;
                return $"{label}: {count}/{(maximum > 0 ? maximum.ToString() : "pending")}";
            }
            _progressText.Text = $"{Bar("Sources", "searches_done", "search_total", _sourceProgress)}    " +
                $"{Bar("Fallbacks", "fallbacks_done", "fallback_total", _fallbackProgress)}    " +
                $"{Bar("Vacancies", "details_done", "detail_total", _vacancyProgress)}\n" +
                $"Saved matches: {GetInt(state, "matching_jobs_count", 0)}. Task completion includes skipped pages; it is not match quality.";
            _reportDirectory = GetString(snapshot, "public_directory", "");
            if (!active && !string.IsNullOrEmpty(_reportDirectory))
            {
                var summaryPath = Path.Combine(_reportDirectory, "summary.txt");
                var summary = await Task.Run(() => File.Exists(summaryPath) ? File.ReadAllText(summaryPath) : null).WaitAsync(TimeSpan.FromSeconds(10));
                if (!_operation.IsActive && context.Generation == _profileLoadVersion && summary is not null) _log.Text = summary;
            }
        }
        catch (Exception error) { if (!_operation.IsActive && profile == _loadedProfilePath) _status.Text = "Status unavailable: " + error.Message; }
        finally { _polling = false; }
    }

    private sealed record ProfileChoice(string Path, string Name)
    {
        public override string ToString() => Name;
    }
}
