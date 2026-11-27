using System.Diagnostics;
using System.Text.Json.Nodes;

namespace JobSearchControlPanelMac;

public sealed record CandidateOperationContext(string ProfilePath, string ScannerPath, string RunnerPath,
    string PythonPath, string HelperPath, string KeychainAccount, bool UseApiKey, int Generation);

public sealed class OperationGate
{
    private int _active;
    public bool IsActive => Volatile.Read(ref _active) != 0;
    public bool TryEnter() => Interlocked.CompareExchange(ref _active, 1, 0) == 0;
    public void Exit() => Interlocked.Exchange(ref _active, 0);
}

public static class SourceSelection
{
    public static bool IsEnabled(JsonObject source, ISet<string> disabled) =>
        source["enabled"]?.GetValue<bool>() != false && !disabled.Contains(source["source"]?.GetValue<string>() ?? "");
}

public sealed class UiStateWriter(Action<string, string>? write = null)
{
    private readonly Action<string, string> _write = write ?? File.WriteAllText;
    private readonly object _commit = new();
    private long _revision;

    public async Task WriteAsync(string path, string payload, TimeSpan timeout)
    {
        var revision = Interlocked.Increment(ref _revision);
        using var deadline = new CancellationTokenSource(timeout);
        var cancellation = deadline.Token;
        try
        {
            await Task.Run(() =>
            {
                cancellation.ThrowIfCancellationRequested();
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
                try
                {
                    _write(temporary, payload);
                    lock (_commit)
                    {
                        cancellation.ThrowIfCancellationRequested();
                        if (revision != Volatile.Read(ref _revision)) return;
                        File.Move(temporary, path, true);
                    }
                }
                finally { File.Delete(temporary); }
            }).WaitAsync(cancellation);
        }
        catch (OperationCanceledException)
        {
            throw new TimeoutException("Saving the app's last-used paths timed out. Candidate profile settings were not rolled back.");
        }
    }
}

public static class BoundedProcess
{
    public static async Task<(int ExitCode, string Output)> RunAsync(ProcessStartInfo start, TimeSpan timeout,
        string? input = null, bool includeError = true)
    {
        start.UseShellExecute = false;
        start.RedirectStandardOutput = true;
        start.RedirectStandardError = true;
        start.RedirectStandardInput = input is not null;
        using var deadline = new CancellationTokenSource(timeout);
        using var process = Process.Start(start) ?? throw new IOException("Could not start the requested helper.");
        try
        {
            var output = process.StandardOutput.ReadToEndAsync(deadline.Token);
            var error = process.StandardError.ReadToEndAsync(deadline.Token);
            async Task SendInputAsync()
            {
                if (input is null) return;
                await process.StandardInput.WriteAsync(input.AsMemory(), deadline.Token);
                process.StandardInput.Close();
            }
            await Task.WhenAll(process.WaitForExitAsync(deadline.Token), SendInputAsync(), output, error).WaitAsync(deadline.Token);
            var stderr = await error;
            return (process.ExitCode, await output + (includeError && !string.IsNullOrWhiteSpace(stderr) ? "\n" + stderr : ""));
        }
        catch (OperationCanceledException)
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: false); }
            catch (InvalidOperationException) { }
            throw new TimeoutException($"Control request timed out after {timeout.TotalSeconds:0} seconds. Worker state is unknown; refresh progress before retrying. A managed scan worker was not stopped.");
        }
    }
}
