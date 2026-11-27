using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;

namespace JobSearchControlPanelMac;

public partial class MainWindow : Window
{
    private static readonly UiStateWriter UiStateFiles = new();
    private static readonly string DefaultProfilePath = Environment.GetEnvironmentVariable("JOB_SEARCH_UI_DEFAULT_PROFILE") ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Desktop/Job_Search/candidate_profile.json");
    private static readonly string DefaultScannerPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "default/vw_job_scan.py");
    private static readonly string DefaultRunnerPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Desktop/Job_Search/run_browser_use_job_scan.sh");
    private const string KeychainService = "com.example.jobsearchcontrolpanel";
    private const string KeychainAccount = "llm-api-key";

    private readonly TextBox _profilePath = new() { PlaceholderText = "Candidate profile JSON path" };
    private readonly TextBox _scannerPath = new() { PlaceholderText = "Python scanner path" };
    private readonly TextBox _runnerPath = new() { PlaceholderText = "Run/stop wrapper path" };
    private readonly TextBox _cvPath = new() { PlaceholderText = "PDF CV path" };
    private readonly CheckBox _autoExtractCv = new() { IsChecked = true };
    private readonly TextBox _primaryCountries = CountryBox();
    private readonly TextBox _secondaryCountries = CountryBox();
    private readonly TextBox _conditionalCountries = CountryBox();
    private readonly TextBox _lowCountries = CountryBox();
    private readonly CheckBox _activeDiscovery = new() { IsChecked = true };
    private readonly TextBox _activePages = NumericBox("80");
    private readonly TextBox _fallbackPages = NumericBox("64");
    private readonly TextBox _minimumLinks = NumericBox("2");
    private readonly ComboBox _provider = new() { ItemsSource = new[] { "Ollama (local or cloud model)", "OpenAI-compatible API" }, SelectedIndex = 0 };
    private readonly TextBox _model = new() { PlaceholderText = "Model name" };
    private readonly TextBox _baseUrl = new() { PlaceholderText = "API or local server base URL" };
    private readonly TextBox _apiKey = new() { PlaceholderText = "Leave blank to keep the Keychain key", PasswordChar = '•' };
    private readonly TextBlock _keyStatus = new() { Text = "API key: checking Keychain", FontSize = 12 };
    private readonly CheckBox _remoteConsent = new();
    private readonly StackPanel _apiFields = new() { Spacing = 8 };
    private readonly StackPanel _consentSection = new() { Spacing = 6 };
    private readonly StackPanel _engineRows = new() { Spacing = 10 };
    private readonly TextBox _newEngineName = new() { PlaceholderText = "Search engine name" };
    private readonly TextBox _newEngineTemplate = new() { PlaceholderText = "https://example.com/search?q={query}" };
    private readonly CheckBox _newEngineActive = new() { IsChecked = true, Content = "Primary discovery" };
    private readonly CheckBox _newEngineFallback = new() { Content = "Fallback" };
    private readonly TextBox _log = new() { IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, Height = 220 };
    private readonly TextBlock _status = new() { Text = "Ready", FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap };
    private readonly Button _startButton = new() { Content = "Start fresh scan" };
    private readonly Button _stopButton = new() { Content = "Stop search", IsEnabled = false };
    private readonly List<SearchEngineSetting> _searchEngines = [];


    public MainWindow()
    {
        InitializeComponent();
        Width = 1180;
        Height = 930;
        MinWidth = 980;
        MinHeight = 720;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Background = Brush.Parse("#F2F5F3");
        BuildPage();
        Opened += async (sender, args) => await LoadSettingsAsync();
    }

    private void BuildPage()
    {
        var main = new StackPanel { Spacing = 14, Margin = new Thickness(24), MaxWidth = 1120, HorizontalAlignment = HorizontalAlignment.Center };
        _interactive = main;
        main.Children.Add(new TextBlock { Text = "Job Search Control Panel", FontSize = 28, FontWeight = FontWeight.Bold, Foreground = Brush.Parse("#183A33") });
        main.Children.Add(new TextBlock
        {
            Text = "Independent candidate profiles · grounded CV evidence · configurable visa, career and source preferences. Existing scheduled commands continue to use the default profile.",
            TextWrapping = TextWrapping.Wrap,
            Foreground = Brush.Parse("#52635D"),
        });
        main.Children.Add(BuildProfilePicker());
        main.Children.Add(_profileLoadStatus);
        Control Page(params Control[] controls) { var page = new StackPanel { Spacing = 12 }; foreach (var control in controls) page.Children.Add(control); return page; }
        var tabs = new TabControl();
        tabs.Items.Add(new TabItem { Header = "Candidate & CV", Content = Page(BuildCandidateCard(), BuildFilesCard()) });
        tabs.Items.Add(new TabItem { Header = "Preferences", Content = Page(BuildCountriesCard(), BuildMatchingCard()) });
        tabs.Items.Add(new TabItem { Header = "Search strategy", Content = BuildCandidateSearchCard() });
        tabs.Items.Add(new TabItem { Header = "Sources & fallback", Content = Page(BuildSourcesCard(), BuildSearchCard()) });
        tabs.Items.Add(new TabItem { Header = "Model", Content = BuildModelCard() });
        tabs.Items.Add(new TabItem { Header = "Run & reports", Content = BuildRunCard() });
        main.Children.Add(tabs);
        Content = new ScrollViewer { Content = main, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    }

    private Control BuildFilesCard()
    {
        var body = new StackPanel { Spacing = 10 };
        body.Children.Add(FieldRow("Settings profile", _profilePath, () => PickFileAsync(_profilePath, "Choose candidate profile JSON")));
        body.Children.Add(FieldRow("Python scanner", _scannerPath, () => PickFileAsync(_scannerPath, "Choose Python scanner")));
        body.Children.Add(FieldRow("Run/stop wrapper", _runnerPath, () => PickFileAsync(_runnerPath, "Choose run/stop wrapper")));
        body.Children.Add(FieldRow("CV document", _cvPath, () => PickFileAsync(_cvPath, "Choose CV document")));
        body.Children.Add(CheckRow(_autoExtractCv, "Read this CV at each run and refresh evidence-based role families"));
        body.Children.Add(new TextBlock
        {
            Text = "CV evidence is refreshed through your selected model. Ollama may route cloud models remotely: a loopback server does not guarantee local inference. Check your model/provider data policies.",
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            Foreground = Brush.Parse("#52635D"),
        });
        return Card("Files and CV", body);
    }

    private Control BuildCountriesCard()
    {
        var body = new StackPanel { Spacing = 9 };
        body.Children.Add(new TextBlock
        {
            Text = "Enter one country per line or use commas. Only countries in these four tiers are eligible; the app never expands the list automatically.",
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            Foreground = Brush.Parse("#52635D"),
        });
        body.Children.Add(TierField("Primary", _primaryCountries));
        body.Children.Add(TierField("Secondary", _secondaryCountries));
        body.Children.Add(TierField("Conditional", _conditionalCountries));
        body.Children.Add(TierField("Low", _lowCountries));
        return Card("Country priorities", body);
    }

    private Control BuildSearchCard()
    {
        var body = new StackPanel { Spacing = 10 };
        body.Children.Add(CheckRow(_activeDiscovery, "Run active web discovery in addition to the fixed job-board sources"));
        body.Children.Add(new TextBlock
        {
            Text = "Add or remove search engines below. Use {query} in the HTTPS URL template; {country} is optional. Job boards are managed in the source catalogue section above.",
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            Foreground = Brush.Parse("#52635D"),
        });
        body.Children.Add(_engineRows);

        var addRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,2*,Auto"), ColumnSpacing = 8 };
        addRow.Children.Add(_newEngineName);
        Grid.SetColumn(_newEngineTemplate, 1);
        addRow.Children.Add(_newEngineTemplate);
        var addButton = new Button { Content = "Add engine" };
        addButton.Click += OnAddEngine;
        Grid.SetColumn(addButton, 2);
        addRow.Children.Add(addButton);
        body.Children.Add(addRow);
        body.Children.Add(_newEngineActive);
        body.Children.Add(_newEngineFallback);

        var limits = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*,*"), ColumnSpacing = 12, Margin = new Thickness(0, 8, 0, 0) };
        limits.Children.Add(Labeled("Active pages (max 240)", _activePages));
        var fallbackLimit = Labeled("Fallback pages (max 240)", _fallbackPages);
        Grid.SetColumn(fallbackLimit, 1);
        limits.Children.Add(fallbackLimit);
        var minimumLimit = Labeled("Minimum links before fallback", _minimumLinks);
        Grid.SetColumn(minimumLimit, 2);
        limits.Children.Add(minimumLimit);
        body.Children.Add(limits);
        return Card("Search engines and fallback", body);
    }

    private Control BuildModelCard()
    {
        var body = new StackPanel { Spacing = 9 };
        _provider.SelectionChanged += (sender, args) => UpdateProviderVisibility();
        body.Children.Add(Labeled("Provider", _provider));
        body.Children.Add(Labeled("Model", _model));
        body.Children.Add(Labeled("Server / API base URL", _baseUrl));
        body.Children.Add(Labeled("Vacancy-model request timeout in seconds (30–300; not the background worker lifetime)", _modelTimeout));

        _apiFields.Children.Add(Labeled("API key (stored in macOS Keychain, never in the profile)", _apiKey));
        _apiFields.Children.Add(_keyStatus);
        var removeKey = new Button { Content = "Remove saved API key" };
        removeKey.Click += OnRemoveKey;
        _apiFields.Children.Add(removeKey);
        body.Children.Add(_apiFields);

        _consentSection.Children.Add(CheckRow(_remoteConsent, "I explicitly allow the API provider to receive vacancy text and CV-derived profile data"));
        _consentSection.Children.Add(new TextBlock
        {
            Text = "Remote calls are blocked unless checked. The provider may receive candidate facts, role preferences, and job text; review its data policies before enabling.",
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            Foreground = Brush.Parse("#8B3D28"),
        });
        body.Children.Add(_consentSection);
        UpdateProviderVisibility();
        return Card("Language model", body);
    }

    private Control BuildRunCard()
    {
        var body = new StackPanel { Spacing = 9 };
        body.Children.Add(_status);
        body.Children.Add(_progressText);
        body.Children.Add(Labeled("Source discovery", _sourceProgress));
        body.Children.Add(Labeled("Fallback discovery", _fallbackProgress));
        body.Children.Add(Labeled("Vacancy analysis", _vacancyProgress));
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        var saveButton = new Button { Content = "Save settings" };
        saveButton.Click += OnSave;
        _startButton.Click += OnStart;
        _stopButton.Click += OnStop;
        buttons.Children.Add(saveButton);
        buttons.Children.Add(_startButton);
        buttons.Children.Add(_stopButton);
        var check = new Button { Content = "Check CV & runtime" };
        check.Click += async (sender, args) =>
        {
            await WithCandidateOperationAsync("Preflight", async context =>
            {
                if (!await SaveSettingsAsync(context)) return;
                var result = await RunControlAsync(context, false, "--check");
                CheckContext(context);
                _log.Text = result.Output;
                _status.Text = result.ExitCode == 0 ? "CV/browser/workbook preflight passed; no model or job search called" : "Preflight failed; see output";
            });
        };
        var refresh = new Button { Content = "Refresh progress" };
        refresh.Click += async (sender, args) => await RefreshProgressAsync();
        var reports = new Button { Content = "Open report folder" };
        reports.Click += async (sender, args) =>
        {
            await RefreshProgressAsync();
            if (!string.IsNullOrEmpty(_reportDirectory) && Directory.Exists(_reportDirectory))
                Process.Start(new ProcessStartInfo { FileName = "/usr/bin/open", ArgumentList = { _reportDirectory }, UseShellExecute = false });
            else await ShowNoticeAsync("No report yet", "This candidate has no published run. Each completed day exposes report.xlsx and summary.txt.");
        };
        body.Children.Add(buttons);
        body.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { check, refresh, reports } });
        body.Children.Add(new TextBlock { Text = "Live output", FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 5, 0, 0) });
        body.Children.Add(new ScrollViewer { Content = _log, Height = 220, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        return Card("Run scanner", body);
    }

    private static TextBox CountryBox() => new()
    {
        AcceptsReturn = true,
        TextWrapping = TextWrapping.Wrap,
        Height = 92,
        PlaceholderText = "One country per line",
    };

    private static TextBox NumericBox(string text) => new() { Text = text, Width = 110 };

    private static Control FieldRow(string title, TextBox editor, Func<Task> browse)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 8 };
        grid.Children.Add(Labeled(title, editor));
        var button = new Button { Content = "Browse…", VerticalAlignment = VerticalAlignment.Bottom };
        button.Click += async (sender, args) => await browse();
        Grid.SetColumn(button, 1);
        grid.Children.Add(button);
        return grid;
    }

    private static Control TierField(string title, TextBox editor) => Labeled(title, editor);

    private static Control Labeled(string title, Control editor)
    {
        var layout = new StackPanel { Spacing = 4 };
        layout.Children.Add(new TextBlock { Text = title, FontWeight = FontWeight.SemiBold, FontSize = 12, TextWrapping = TextWrapping.Wrap });
        layout.Children.Add(editor);
        return layout;
    }

    private static Control CheckRow(CheckBox checkbox, string label)
    {
        checkbox.Content = label;
        return checkbox;
    }

    private static Border Card(string title, Control content)
    {
        var layout = new StackPanel { Spacing = 10 };
        layout.Children.Add(new TextBlock { Text = title, FontSize = 19, FontWeight = FontWeight.Bold, Foreground = Brush.Parse("#183A33") });
        layout.Children.Add(content);
        return new Border
        {
            Child = layout,
            Padding = new Thickness(16),
            CornerRadius = new CornerRadius(12),
            BorderThickness = new Thickness(1),
            BorderBrush = Brush.Parse("#D7E0DA"),
            Background = Brushes.White,
        };
    }

    private async Task LoadSettingsAsync()
    {
        if (!_operation.TryEnter()) return;
        UpdateActionAvailability();
        try { await LoadSettingsCoreAsync(); }
        finally { _operation.Exit(); UpdateActionAvailability(); }
        await RefreshProgressAsync();
    }

    private async Task LoadSettingsCoreAsync()
    {
        var loadVersion = ++_profileLoadVersion;
        _keychainAccount = "";
        _reportDirectory = null;
        _workerActive = false;
        _loadedProfile = null;
        _log.Text = "";
        _progressText.Text = "No worker status loaded for this candidate yet.";
        _sourceProgress.Value = _fallbackProgress.Value = _vacancyProgress.Value = 0;
        foreach (var field in new[] { _candidateName, _profileId, _citizenships, _residence, _languages, _workRights,
            _visaNotes, _priorityRoles, _roleGuidance, _conditionalGuidance, _cautions, _constraints, _countryGuidance,
            _notes, _ranking, _apiKey, _remoteRoles, _remoteTracks, _excludedLevels, _workingLanguage }) field.Text = "";
        _sourceRows.Children.Clear();
        _sourceChecks.Clear();
        _engineRows.Children.Clear();
        _startButton.IsEnabled = false;
        _profileLoadStatus.Text = "Loading candidate files… macOS may request Desktop access. No scan is starting.";
        if (!_loadedUiState)
        {
            var uiState = await LoadUiStateAsync();
            if (loadVersion != _profileLoadVersion) return;
            _profilePath.Text = uiState.ProfilePath;
            _scannerPath.Text = uiState.ScannerPath;
            _runnerPath.Text = uiState.RunnerPath;
            _loadedUiState = true;
        }
        _loadedProfile = null;
        _cvPath.Text = "";
        _primaryCountries.Text = "";
        _secondaryCountries.Text = "";
        _conditionalCountries.Text = "";
        _lowCountries.Text = "";
        _model.Text = "";
        _baseUrl.Text = "http://127.0.0.1:11434";

        try
        {
            var path = (_profilePath.Text ?? DefaultProfilePath).Trim();
            var scannerDirectory = Path.GetDirectoryName((_scannerPath.Text ?? DefaultScannerPath).Trim())!;
            var snapshot = await Task.Run(() =>
            {
                var bytes = File.ReadAllBytes(path);
                var root = JsonNode.Parse(bytes) as JsonObject
                    ?? throw new InvalidDataException("The profile JSON root must be an object.");
                var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes));
                var catalogue = JsonNode.Parse(File.ReadAllText(Path.Combine(scannerDirectory, "job_scan_sources.json")))?["sources"] as JsonArray
                    ?? throw new InvalidDataException("The source catalogue must contain a sources array.");
                return (Root: root, Hash: hash, Catalogue: catalogue);
            }).WaitAsync(TimeSpan.FromSeconds(20));
            if (loadVersion != _profileLoadVersion) return;
            var context = new CandidateOperationContext(path, (_scannerPath.Text ?? "").Trim(), (_runnerPath.Text ?? "").Trim(),
                PythonPath, ProfileHelperPath, "", false, loadVersion);
            var validated = await RunPythonAsync(context, null, context.HelperPath, "validate", path);
            if (validated.ExitCode != 0) throw new InvalidDataException(validated.Output);
            var identity = await RunPythonAsync(context, null, context.HelperPath, "identity", path, "--job-dir", Path.GetDirectoryName(context.RunnerPath)!);
            if (identity.ExitCode != 0) throw new InvalidDataException(identity.Output);
            var identityRoot = JsonNode.Parse(identity.Output) as JsonObject ?? throw new InvalidDataException("Invalid candidate identity.");
            _keychainAccount = GetString(identityRoot, "keychain_account", "");
            _loadedScannerPath = context.ScannerPath;
            _loadedRunnerPath = context.RunnerPath;
            {
                var root = JsonNode.Parse(validated.Output) as JsonObject ?? throw new InvalidDataException("Invalid normalized candidate profile.");
                LoadCandidateSettings(root, path, snapshot.Hash, snapshot.Catalogue);
                var appSettings = root["app_settings"] as JsonObject;
                _cvPath.Text = GetString(root, "cv_path", "");
                _autoExtractCv.IsChecked = GetBoolean(root, "auto_extract_cv", true);
                _activeDiscovery.IsChecked = GetBoolean(appSettings, "active_web_discovery", GetBoolean(root, "active_web_discovery", true));
                _remoteConsent.IsChecked = GetBoolean(appSettings, "allow_remote_data", false);
                _model.Text = GetString(appSettings, "llm_model", "");
                _baseUrl.Text = GetString(appSettings, "llm_base_url", "http://127.0.0.1:11434");
                _provider.SelectedIndex = GetString(appSettings, "llm_provider", "ollama") == "openai_compatible" ? 1 : 0;
                _activePages.Text = GetInt(appSettings, "max_active_search_pages", 80).ToString();
                _fallbackPages.Text = GetInt(appSettings, "max_fallback_search_pages", 64).ToString();
                _minimumLinks.Text = GetInt(appSettings, "min_links_before_fallback", 2).ToString();
                if (root["country_priorities"] is JsonObject priorities)
                {
                    _primaryCountries.Text = GetCountryList(priorities, "primary");
                    _secondaryCountries.Text = GetCountryList(priorities, "secondary");
                    _conditionalCountries.Text = GetCountryList(priorities, "conditional");
                    _lowCountries.Text = GetCountryList(priorities, "low");
                }

                if (appSettings?["search_engines"] is JsonArray configuredEngines)
                {
                    _searchEngines.Clear();
                    foreach (var node in configuredEngines.OfType<JsonObject>())
                    {
                        _searchEngines.Add(new SearchEngineSetting
                        {
                            Id = GetString(node, "id", ""),
                            Name = GetString(node, "name", ""),
                            UrlTemplate = GetString(node, "url_template", ""),
                            Enabled = GetBoolean(node, "enabled", false),
                            Fallback = GetBoolean(node, "fallback", false),
                        });
                    }
                }
            }
            await RefreshProfileChoicesAsync();
            if (loadVersion != _profileLoadVersion) return;
            RebuildEngineRows();
            UpdateProviderVisibility();
            _keyStatus.Text = "Keychain is isolated to this profile path. Enter a key here if needed; it is read only when starting an API scan.";
            if (loadVersion != _profileLoadVersion) return;
            _profileLoadStatus.Text = $"Selected candidate: {_candidateName.Text}. Changes affect this profile only.";
            _status.Text = $"Loaded {_candidateName.Text}; this profile's settings are independent.";
            _startButton.IsEnabled = true;
        }
        catch (Exception error)
        {
            if (loadVersion != _profileLoadVersion) return;
            _loadedProfile = null;
            _startButton.IsEnabled = false;
            _profileLoadStatus.Text = $"Could not load candidate files: {error.Message}";
            _status.Text = $"Could not load profile: {error.Message}";
        }
    }

    private async Task<bool> SaveSettingsAsync(CandidateOperationContext context)
    {
        try
        {
            if (_loadedProfile is null || (_profilePath.Text ?? "").Trim() != _loadedProfilePath)
                throw new InvalidDataException("Load the selected profile before saving; one candidate's form cannot overwrite another profile.");
            CheckContext(context);
            var expectedHash = _loadedHash;
            var typedKey = _apiKey.Text;
            var countryTiers = new Dictionary<string, List<string>>
            {
                ["primary"] = ParseCountries(_primaryCountries.Text),
                ["secondary"] = ParseCountries(_secondaryCountries.Text),
                ["conditional"] = ParseCountries(_conditionalCountries.Text),
                ["low"] = ParseCountries(_lowCountries.Text),
            };
            var duplicate = countryTiers.Values.SelectMany(names => names)
                .GroupBy(name => name, StringComparer.OrdinalIgnoreCase)
                .FirstOrDefault(group => group.Count() > 1);
            if (duplicate is not null)
            {
                await ShowNoticeAsync("Duplicate country", $"{duplicate.Key} appears more than once. Each country can appear in only one tier.");
                return false;
            }
            foreach (var engine in _searchEngines)
            {
                if (!IsValidEngineTemplate(engine.UrlTemplate))
                {
                    await ShowNoticeAsync("Invalid search URL", $"{engine.Name} must use an HTTPS URL containing {{query}}.");
                    return false;
                }
            }
            if (_activeDiscovery.IsChecked == true && !_searchEngines.Any(engine => engine.Enabled))
            {
                await ShowNoticeAsync("No active search engine", "Enable at least one search engine or turn off active web discovery.");
                return false;
            }
            if (_provider.SelectedIndex == 1 && !IsSafeApiBaseUrl(_baseUrl.Text ?? ""))
            {
                await ShowNoticeAsync("Unsafe API URL", "Remote API endpoints must use HTTPS. Plain HTTP is allowed only for a local loopback server.");
                return false;
            }

            var profilePath = (_profilePath.Text ?? "").Trim();
            if (string.IsNullOrWhiteSpace(profilePath))
            {
                await ShowNoticeAsync("Profile path required", "Choose a candidate profile JSON file.");
                return false;
            }
            var root = _loadedProfile.DeepClone() as JsonObject;
            if (root is null)
            {
                await ShowNoticeAsync("Invalid profile", "The profile JSON root must be an object.");
                return false;
            }

            WriteCandidateSettings(root);
            root["cv_path"] = (_cvPath.Text ?? "").Trim();
            root["auto_extract_cv"] = _autoExtractCv.IsChecked == true;
            root["active_web_discovery"] = _activeDiscovery.IsChecked == true;
            root["country_priorities"] = new JsonObject
            {
                ["primary"] = ToJsonArray(countryTiers["primary"]),
                ["secondary"] = ToJsonArray(countryTiers["secondary"]),
                ["conditional"] = ToJsonArray(countryTiers["conditional"]),
                ["low"] = ToJsonArray(countryTiers["low"]),
            };
            var appSettings = root["app_settings"] as JsonObject ?? new JsonObject();
            appSettings["engine_failure_limit"] = StrictInteger(_engineFailures, 1, 20);
            appSettings["engine_empty_limit"] = StrictInteger(_engineEmpty, 1, 40);
            appSettings["detail_host_failure_limit"] = StrictInteger(_hostFailures, 1, 20);
            appSettings["llm_timeout_seconds"] = StrictInteger(_modelTimeout, 30, 300);
            appSettings["llm_provider"] = _provider.SelectedIndex == 1 ? "openai_compatible" : "ollama";
            appSettings["llm_model"] = (_model.Text ?? "").Trim();
            appSettings["llm_base_url"] = (_baseUrl.Text ?? "").Trim();
            appSettings["allow_remote_data"] = _remoteConsent.IsChecked == true;
            appSettings["active_web_discovery"] = _activeDiscovery.IsChecked == true;
            appSettings["max_active_search_pages"] = StrictInteger(_activePages, 1, 240);
            appSettings["max_fallback_search_pages"] = StrictInteger(_fallbackPages, 0, 240);
            appSettings["min_links_before_fallback"] = StrictInteger(_minimumLinks, 0, 12);
            var engineArray = new JsonArray();
            foreach (var engine in _searchEngines)
            {
                engineArray.Add((JsonNode?)new JsonObject
                {
                    ["id"] = engine.Id,
                    ["name"] = engine.Name.Trim(),
                    ["url_template"] = engine.UrlTemplate.Trim(),
                    ["enabled"] = engine.Enabled,
                    ["fallback"] = engine.Fallback,
                });
            }
            appSettings["search_engines"] = engineArray;
            root["app_settings"] = appSettings;

            var validation = await RunPythonAsync(context, root.ToJsonString(), context.HelperPath, "save", context.ProfilePath, "--expected-sha", expectedHash);
            if (validation.ExitCode != 0) throw new InvalidDataException(validation.Output);
            CheckContext(context);
            _loadedHash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(validation.Output)));
            _loadedProfile = JsonNode.Parse(validation.Output) as JsonObject;
            RefreshCandidateLabel();
            await SaveUiStateAsync(new UiState
            {
                ProfilePath = profilePath,
                ScannerPath = (_scannerPath.Text ?? "").Trim(),
                RunnerPath = (_runnerPath.Text ?? "").Trim(),
                CvPath = (_cvPath.Text ?? "").Trim(),
            });

            if (!string.IsNullOrWhiteSpace(typedKey))
            {
                var result = await RunSecurityCommandAsync("add-generic-password", "-U", "-s", KeychainService, "-a", context.KeychainAccount, "-w", typedKey);
                if (result.ExitCode != 0)
                {
                    await ShowNoticeAsync("Keychain error", "The API key could not be saved to macOS Keychain.");
                    return false;
                }
                _apiKey.Text = string.Empty;
                _keyStatus.Text = "API key: saved in macOS Keychain";
            }
            _status.Text = "Settings saved";
            return true;
        }
        catch (Exception error)
        {
            _status.Text = $"Save failed: {error.Message}";
            return false;
        }
    }

    private async void OnSave(object? sender, RoutedEventArgs args) => await WithCandidateOperationAsync("Save", async context => { await SaveSettingsAsync(context); });

    private async void OnStart(object? sender, RoutedEventArgs args)
    {
        await WithCandidateOperationAsync("Start", async context =>
        {
            if (context.UseApiKey && _remoteConsent.IsChecked != true)
                throw new InvalidDataException("Enable explicit data-sharing consent for this candidate before calling an API provider.");
            if (!await SaveSettingsAsync(context)) return;
            var validation = await RunPythonAsync(context, null, context.HelperPath, "validate", context.ProfilePath, "--ready");
            if (validation.ExitCode != 0) throw new InvalidDataException(validation.Output);
            CheckContext(context);
            var result = await RunControlAsync(context, true, "--background", "--fresh", "--no-progress-window");
            CheckContext(context);
            _log.Text = result.Output;
            if (result.ExitCode != 0) throw new IOException(result.Output);
            _status.Text = result.Output.Contains("SCAN_READY", StringComparison.Ordinal) ? "Worker ready; scan continues independently" : "Worker readiness unconfirmed; check progress";
        });
    }

    private async void OnStop(object? sender, RoutedEventArgs args)
    {
        await WithCandidateOperationAsync("Stop", async context =>
        {
            var result = await RunControlAsync(context, false, "--stop");
            CheckContext(context);
            AppendLog(result.Output);
            if (result.ExitCode != 0) throw new IOException(result.Output);
            _status.Text = "Stop requested; refresh progress to confirm the worker has exited.";
        });
    }





    private void AppendLog(string line)
    {
        var combined = string.IsNullOrEmpty(_log.Text) ? line : $"{_log.Text}\n{line}";
        _log.Text = combined.Length > 28000 ? combined[^28000..] : combined;
    }

    private async void OnAddEngine(object? sender, RoutedEventArgs args)
    {
        var name = (_newEngineName.Text ?? "").Trim();
        var template = (_newEngineTemplate.Text ?? "").Trim();
        if (string.IsNullOrWhiteSpace(name) || !IsValidEngineTemplate(template))
        {
            await ShowNoticeAsync("Search engine details needed", "Enter a name and a valid HTTPS search URL containing {query}.");
            return;
        }
        _searchEngines.Add(new SearchEngineSetting
        {
            Id = MakeEngineId(name),
            Name = name,
            UrlTemplate = template,
            Enabled = _newEngineActive.IsChecked == true,
            Fallback = _newEngineFallback.IsChecked == true,
        });
        _newEngineName.Text = string.Empty;
        _newEngineTemplate.Text = string.Empty;
        RebuildEngineRows();
    }

    private void RebuildEngineRows()
    {
        _engineRows.Children.Clear();
        foreach (var engine in _searchEngines)
        {
            var nameBox = new TextBox { Text = engine.Name, PlaceholderText = "Engine name" };
            nameBox.PropertyChanged += (sender, args) =>
            {
                if (args.Property == TextBox.TextProperty)
                {
                    engine.Name = nameBox.Text ?? string.Empty;
                }
            };
            var urlBox = new TextBox { Text = engine.UrlTemplate, PlaceholderText = "HTTPS URL template" };
            urlBox.PropertyChanged += (sender, args) =>
            {
                if (args.Property == TextBox.TextProperty)
                {
                    engine.UrlTemplate = urlBox.Text ?? string.Empty;
                }
            };
            var remove = new Button { Content = "Remove" };
            remove.Click += (sender, args) =>
            {
                _searchEngines.Remove(engine);
                RebuildEngineRows();
            };
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,2*,Auto"), ColumnSpacing = 8 };
            row.Children.Add(nameBox);
            Grid.SetColumn(urlBox, 1);
            row.Children.Add(urlBox);
            Grid.SetColumn(remove, 2);
            row.Children.Add(remove);

            var active = new CheckBox { Content = "Primary discovery", IsChecked = engine.Enabled };
            active.PropertyChanged += (sender, args) =>
            {
                if (args.Property == CheckBox.IsCheckedProperty)
                {
                    engine.Enabled = active.IsChecked == true;
                }
            };
            var fallback = new CheckBox { Content = "Fallback", IsChecked = engine.Fallback };
            fallback.PropertyChanged += (sender, args) =>
            {
                if (args.Property == CheckBox.IsCheckedProperty)
                {
                    engine.Fallback = fallback.IsChecked == true;
                }
            };
            var roles = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 14, Margin = new Thickness(0, 4, 0, 0) };
            roles.Children.Add(active);
            roles.Children.Add(fallback);
            var content = new StackPanel { Spacing = 4 };
            content.Children.Add(row);
            content.Children.Add(roles);
            _engineRows.Children.Add(new Border
            {
                Child = content,
                Padding = new Thickness(9),
                BorderThickness = new Thickness(1),
                BorderBrush = Brush.Parse("#E0E6E1"),
                CornerRadius = new CornerRadius(8),
            });
        }
    }

    private async Task PickFileAsync(TextBox destination, string title)
    {
        var storage = TopLevel.GetTopLevel(this)?.StorageProvider;
        if (storage is null)
        {
            _status.Text = "File picker is unavailable";
            return;
        }
        var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions { Title = title, AllowMultiple = false });
        if (files.Count > 0)
        {
            destination.Text = files[0].Path.LocalPath;
        }
    }

    private void UpdateProviderVisibility()
    {
        var remote = _provider.SelectedIndex == 1;
        _apiFields.IsVisible = remote;
        _consentSection.IsVisible = remote;
        _baseUrl.PlaceholderText = remote ? "https://api.example.com/v1" : "http://127.0.0.1:11434";
    }

    private async void OnRemoveKey(object? sender, RoutedEventArgs args)
    {
        await WithCandidateOperationAsync("Remove key", async context =>
        {
            if (!await ConfirmAsync("Remove API key", $"Delete the saved API key for {_candidateName.Text} at {context.ProfilePath}?")) return;
            CheckContext(context);
            var result = await RunSecurityCommandAsync("delete-generic-password", "-s", KeychainService, "-a", context.KeychainAccount);
            _keyStatus.Text = result.ExitCode == 0 ? "API key: removed from macOS Keychain" : "API key: not found or could not be removed";
        });
    }

    private static async Task<(int ExitCode, string Output)> RunSecurityCommandAsync(params string[] arguments)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = "/usr/bin/security",
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }
        return await BoundedProcess.RunAsync(startInfo, TimeSpan.FromSeconds(10), includeError: false);
    }

    private static async Task<UiState> LoadUiStateAsync()
    {
        try
        {
            var path = GetUiStatePath();
            if (await Task.Run(() => File.Exists(path)).WaitAsync(TimeSpan.FromSeconds(10)))
            {
                if (JsonNode.Parse(await Task.Run(() => File.ReadAllText(path)).WaitAsync(TimeSpan.FromSeconds(10))) is JsonObject settings)
                {
                    return new UiState
                    {
                        ProfilePath = GetString(settings, "ProfilePath", DefaultProfilePath),
                        ScannerPath = GetString(settings, "ScannerPath", DefaultScannerPath),
                        RunnerPath = GetString(settings, "RunnerPath", DefaultRunnerPath),
                        CvPath = GetString(settings, "CvPath", ""),
                    };
                }
            }
        }
        catch
        {
        }
        return new UiState();
    }

    private static async Task SaveUiStateAsync(UiState state)
    {
        var path = GetUiStatePath();
        var settings = new JsonObject
        {
            ["ProfilePath"] = state.ProfilePath,
            ["ScannerPath"] = state.ScannerPath,
            ["RunnerPath"] = state.RunnerPath,
            ["CvPath"] = state.CvPath,
        };
        var payload = settings.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
        await UiStateFiles.WriteAsync(path, payload, TimeSpan.FromSeconds(10));
    }

    private static string GetUiStatePath() => Environment.GetEnvironmentVariable("JOB_SEARCH_UI_STATE_PATH") ?? Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "JobSearchControlPanel",
        "ui-settings.json");

    private async Task ShowNoticeAsync(string title, string message)
    {
        var dialog = new Window { Title = title, Width = 440, Height = 190, CanResize = false, WindowStartupLocation = WindowStartupLocation.CenterOwner };
        var body = new StackPanel { Margin = new Thickness(18), Spacing = 12 };
        body.Children.Add(new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center });
        var close = new Button { Content = "OK", HorizontalAlignment = HorizontalAlignment.Right, MinWidth = 80 };
        close.Click += (sender, args) => dialog.Close();
        body.Children.Add(close);
        dialog.Content = body;
        await dialog.ShowDialog(this);
    }

    private async Task<bool> ConfirmAsync(string title, string message)
    {
        var answer = false;
        var dialog = new Window { Title = title, Width = 440, Height = 190, CanResize = false, WindowStartupLocation = WindowStartupLocation.CenterOwner };
        var body = new StackPanel { Margin = new Thickness(18), Spacing = 12 };
        body.Children.Add(new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center });
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
        var cancel = new Button { Content = "Cancel", MinWidth = 80 };
        cancel.Click += (sender, args) => dialog.Close();
        var confirm = new Button { Content = "Confirm", MinWidth = 80 };
        confirm.Click += (sender, args) =>
        {
            answer = true;
            dialog.Close();
        };
        buttons.Children.Add(cancel);
        buttons.Children.Add(confirm);
        body.Children.Add(buttons);
        dialog.Content = body;
        await dialog.ShowDialog(this);
        return answer;
    }

    private static bool IsValidEngineTemplate(string template)
    {
        if (!template.StartsWith("https://", StringComparison.OrdinalIgnoreCase) || !template.Contains("{query}", StringComparison.Ordinal))
        {
            return false;
        }
        var sample = template.Replace("{query}", "sample+query", StringComparison.Ordinal)
            .Replace("{country}", "SampleCountry", StringComparison.Ordinal);
        return Uri.TryCreate(sample, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps;
    }

    private static bool IsSafeApiBaseUrl(string value)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) || !string.IsNullOrEmpty(uri.Query) || !string.IsNullOrEmpty(uri.Fragment))
        {
            return false;
        }
        return uri.Scheme == Uri.UriSchemeHttps
            || (uri.Scheme == Uri.UriSchemeHttp && (uri.IsLoopback || uri.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase)));
    }

    private static string MakeEngineId(string name)
    {
        var id = new string(name.Trim().ToLowerInvariant().Select(character => char.IsLetterOrDigit(character) ? character : '-').ToArray());
        while (id.Contains("--", StringComparison.Ordinal))
        {
            id = id.Replace("--", "-", StringComparison.Ordinal);
        }
        return id.Trim('-');
    }

    private static List<string> ParseCountries(string? text) => (text ?? "")
        .Split([',', '\n', '\r', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .Where(country => !string.IsNullOrWhiteSpace(country))
        .ToList();

    private static JsonArray ToJsonArray(IEnumerable<string> values)
    {
        var array = new JsonArray();
        foreach (var value in values)
        {
            array.Add((JsonNode?)JsonValue.Create(value));
        }
        return array;
    }

    private static string GetCountryList(JsonObject parent, string name) => parent[name] is JsonArray array
        ? string.Join(Environment.NewLine, array.Select(item => item?.GetValue<string>() ?? "").Where(item => !string.IsNullOrWhiteSpace(item)))
        : "";

    private static string GetString(JsonObject? parent, string name, string fallback)
    {
        try
        {
            return parent?[name]?.GetValue<string>() ?? fallback;
        }
        catch (InvalidOperationException)
        {
            return fallback;
        }
    }

    private static bool GetBoolean(JsonObject? parent, string name, bool fallback)
    {
        try
        {
            return parent?[name]?.GetValue<bool>() ?? fallback;
        }
        catch (InvalidOperationException)
        {
            return fallback;
        }
    }

    private static int GetInt(JsonObject? parent, string name, int fallback)
    {
        try
        {
            return parent?[name]?.GetValue<int>() ?? fallback;
        }
        catch (InvalidOperationException)
        {
            return fallback;
        }
    }

    private static int BoundedInteger(string? text, int fallback, int minimum, int maximum)
    {
        if (!int.TryParse(text, out var value))
        {
            value = fallback;
        }
        return Math.Clamp(value, minimum, maximum);
    }

    private sealed class SearchEngineSetting
    {
        public string Id { get; set; } = "";
        public string Name { get; set; } = "";
        public string UrlTemplate { get; set; } = "";
        public bool Enabled { get; set; }
        public bool Fallback { get; set; }
    }

    private sealed class UiState
    {
        public string ProfilePath { get; set; } = DefaultProfilePath;
        public string ScannerPath { get; set; } = DefaultScannerPath;
        public string RunnerPath { get; set; } = DefaultRunnerPath;
        public string CvPath { get; set; } = "";
    }
}
