using System.Diagnostics;
using System.Text;
using System.Text.Json;
using FbToAudio.Core.Speech;

namespace FbToAudio.Silero;

public sealed record SileroOptions(string PythonPath, string WorkerScriptPath, string ModelPath)
{
    public int Threads { get; init; } = Math.Clamp(Environment.ProcessorCount / 2, 1, 8);

    public TimeSpan StartupTimeout { get; init; } = TimeSpan.FromMinutes(3);
}

public sealed class SileroException(string message) : Exception(message);

/// <summary>
/// Runs Silero in a long-lived Python process (silero_worker.py) so the model is loaded once per session.
/// Cancelling a synthesis kills the process; the next call starts a new one.
/// </summary>
public sealed class SileroEngine(SileroOptions options) : ITtsEngine, IAsyncDisposable
{
    public static IReadOnlyList<string> DefaultSpeakers { get; } = ["aidar", "baya", "kseniya", "xenia", "eugene"];

    private const int StderrTailLines = 30;

    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Queue<string> _stderrTail = new();
    private Process? _process;

    public event Action<string>? Warning;

    public IReadOnlyList<string> Speakers { get; private set; } = DefaultSpeakers;

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            await EnsureStartedAsync(cancellationToken);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task SynthesizeAsync(
        IReadOnlyList<SpeechSegment> segments,
        VoiceSettings voice,
        string wavPath,
        IProgress<double>? progress,
        CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var process = await EnsureStartedAsync(cancellationToken);
            var request = JsonSerializer.Serialize(new
            {
                cmd = "synth",
                speaker = voice.Speaker,
                rate = voice.Rate.ToSsml(),
                @out = Path.GetFullPath(wavPath),
                segments = segments.Select(s => s.Text is null ? (object)new { pause = s.PauseMs } : new { text = s.Text }),
            });
            await process.StandardInput.WriteLineAsync(request.AsMemory(), cancellationToken);
            await process.StandardInput.FlushAsync(cancellationToken);

            while (true)
            {
                using var message = await ReadEventAsync(process, cancellationToken);
                var root = message.RootElement;
                switch (root.GetProperty("event").GetString())
                {
                    case "progress":
                        progress?.Report(root.GetProperty("done").GetDouble() / Math.Max(1, root.GetProperty("total").GetDouble()));
                        break;
                    case "warning":
                        Warning?.Invoke($"{root.GetProperty("message").GetString()}: {root.GetProperty("text").GetString()}");
                        break;
                    case "done":
                        return;
                    case "error":
                        throw new SileroException(root.GetProperty("message").GetString() ?? "Unknown Silero error");
                }
            }
        }
        catch (OperationCanceledException)
        {
            Stop();
            throw;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        var process = _process;
        _process = null;
        if (process is null)
            return;

        try
        {
            if (!process.HasExited)
            {
                await process.StandardInput.WriteLineAsync("""{"cmd": "exit"}""");
                await process.StandardInput.FlushAsync();
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                await process.WaitForExitAsync(timeout.Token);
            }
        }
        catch (Exception e) when (e is OperationCanceledException or IOException or InvalidOperationException)
        {
            Kill(process);
        }
        finally
        {
            process.Dispose();
        }
    }

    private async Task<Process> EnsureStartedAsync(CancellationToken cancellationToken)
    {
        if (_process is { HasExited: false })
            return _process;

        Stop();
        if (!File.Exists(options.ModelPath))
            throw new SileroException($"Model file not found: {options.ModelPath}");
        if (!File.Exists(options.WorkerScriptPath))
            throw new SileroException($"Worker script not found: {options.WorkerScriptPath}");

        var startInfo = new ProcessStartInfo(options.PythonPath)
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            StandardInputEncoding = new UTF8Encoding(false),
            WorkingDirectory = Path.GetDirectoryName(Path.GetFullPath(options.WorkerScriptPath))!,
        };
        foreach (var argument in new[] { "-X", "utf8", "-u", options.WorkerScriptPath, "--model", options.ModelPath, "--threads", options.Threads.ToString() })
            startInfo.ArgumentList.Add(argument);
        startInfo.Environment["PYTHONIOENCODING"] = "utf-8";

        lock (_stderrTail)
            _stderrTail.Clear();

        Process process;
        try
        {
            process = Process.Start(startInfo) ?? throw new SileroException($"Failed to start {options.PythonPath}");
        }
        catch (System.ComponentModel.Win32Exception e)
        {
            throw new SileroException($"Failed to start Python ({options.PythonPath}): {e.Message}");
        }

        process.ErrorDataReceived += (_, e) => RememberStderr(e.Data);
        process.BeginErrorReadLine();
        _process = process;

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(options.StartupTimeout);
        try
        {
            using var message = await ReadEventAsync(process, timeout.Token);
            var root = message.RootElement;
            switch (root.GetProperty("event").GetString())
            {
                case "ready":
                    Speakers = root.GetProperty("speakers").EnumerateArray().Select(s => s.GetString()!).ToList();
                    return process;
                case "error":
                    throw new SileroException(root.GetProperty("message").GetString() + StderrTail());
                default:
                    throw new SileroException("Unexpected worker response: " + root.GetRawText());
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            Stop();
            throw new SileroException($"Silero did not start within {options.StartupTimeout.TotalSeconds:F0} s." + StderrTail());
        }
        catch
        {
            Stop();
            throw;
        }
    }

    private async Task<JsonDocument> ReadEventAsync(Process process, CancellationToken cancellationToken)
    {
        while (true)
        {
            var line = await process.StandardOutput.ReadLineAsync(cancellationToken);
            if (line is null)
            {
                await process.WaitForExitAsync(CancellationToken.None);
                await Task.Delay(100, CancellationToken.None);
                throw new SileroException($"Silero worker exited with code {process.ExitCode}." + StderrTail());
            }

            if (line.StartsWith('{'))
                return JsonDocument.Parse(line);
            RememberStderr(line);
        }
    }

    private void Stop()
    {
        var process = _process;
        _process = null;
        if (process is null)
            return;
        Kill(process);
        process.Dispose();
    }

    private static void Kill(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                // Kill is asynchronous; the worker holds the output wav open until it is really gone.
                process.WaitForExit(TimeSpan.FromSeconds(3));
            }
        }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
        }
    }

    private void RememberStderr(string? line)
    {
        if (string.IsNullOrWhiteSpace(line))
            return;
        lock (_stderrTail)
        {
            _stderrTail.Enqueue(line);
            while (_stderrTail.Count > StderrTailLines)
                _stderrTail.Dequeue();
        }
    }

    private string StderrTail()
    {
        lock (_stderrTail)
            return _stderrTail.Count == 0 ? "" : Environment.NewLine + string.Join(Environment.NewLine, _stderrTail);
    }
}
