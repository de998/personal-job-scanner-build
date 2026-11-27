using System.Diagnostics;
using Avalonia.Controls;

namespace JobSearchControlPanelMac;

public partial class MainWindow
{
    private readonly OperationGate _operation = new();
    private StackPanel _interactive = null!;
    private string _keychainAccount = "";
    private string _loadedScannerPath = "";
    private string _loadedRunnerPath = "";
    private bool _workerActive;

    private void RefreshCandidateLabel()
    {
        var choices = (_profiles.ItemsSource as IEnumerable<ProfileChoice>)?.Select(choice => choice.Path == _loadedProfilePath
            ? new ProfileChoice(choice.Path, _candidateName.Text ?? choice.Name) : choice).ToList();
        _loadingProfiles = true;
        try
        {
            _profiles.ItemsSource = choices;
            _profiles.SelectedItem = choices?.FirstOrDefault(choice => choice.Path == _loadedProfilePath);
        }
        finally { _loadingProfiles = false; }
        _profileLoadStatus.Text = $"Selected candidate: {_candidateName.Text}. Changes affect this profile only.";
    }

    private CandidateOperationContext CaptureContext()
    {
        if (_loadedProfile is null || (_profilePath.Text ?? "").Trim() != _loadedProfilePath || string.IsNullOrEmpty(_keychainAccount))
            throw new InvalidDataException("Load the selected candidate before running an action.");
        if ((_scannerPath.Text ?? "").Trim() != _loadedScannerPath || (_runnerPath.Text ?? "").Trim() != _loadedRunnerPath)
            throw new InvalidDataException("Scanner or runner path changed. Click Load JSON path to refresh this candidate's runtime and Keychain identity before saving or running.");
        return new(_loadedProfilePath, (_scannerPath.Text ?? "").Trim(), (_runnerPath.Text ?? "").Trim(),
            PythonPath, ProfileHelperPath, _keychainAccount, _provider.SelectedIndex == 1, _profileLoadVersion);
    }

    private void CheckContext(CandidateOperationContext context)
    {
        if (context.Generation != _profileLoadVersion || context.ProfilePath != _loadedProfilePath)
            throw new InvalidOperationException("Candidate changed; the previous action was cancelled.");
    }

    private void UpdateActionAvailability()
    {
        _interactive.IsEnabled = !_operation.IsActive;
        _startButton.IsEnabled = !_operation.IsActive && _loadedProfile is not null && !_workerActive;
        _stopButton.IsEnabled = !_operation.IsActive && _loadedProfile is not null && _workerActive;
    }

    private async Task WithCandidateOperationAsync(string action, Func<CandidateOperationContext, Task> work)
    {
        if (!_operation.TryEnter()) return;
        UpdateActionAvailability();
        try { await work(CaptureContext()); }
        catch (Exception error) { _status.Text = $"{action} failed: {error.Message}"; }
        finally { _operation.Exit(); UpdateActionAvailability(); }
    }

    private static Task<(int ExitCode, string Output)> RunPythonAsync(CandidateOperationContext context,
        string? input, params string[] arguments)
    {
        var start = new ProcessStartInfo { FileName = context.PythonPath };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        return BoundedProcess.RunAsync(start, TimeSpan.FromSeconds(20), input);
    }
}
