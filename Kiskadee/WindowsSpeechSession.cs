using System.Speech.AudioFormat;
using System.Speech.Synthesis;

namespace Kiskadee;

internal interface ISpeechSynthesisSession : IAsyncDisposable
{
    string EngineDisplayName { get; }

    Task WriteWavAsync(string content, string wavPath, int chapterIndex, CancellationToken token);
}

internal sealed record WindowsVoiceInfo(string Name, string Gender, string Culture)
{
    public string Description => string.IsNullOrWhiteSpace(Culture)
        ? Gender
        : $"{Gender}, {Culture}";
}

internal sealed class WindowsSpeechSession : ISpeechSynthesisSession
{
    private readonly SpeechSynthesizer _synthesizer;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Action<string> _log;
    private bool _disposed;

    public WindowsSpeechSession(string voiceName, int rate, Action<string> log)
    {
        _log = log;
        _synthesizer = new SpeechSynthesizer();
        _synthesizer.SelectVoice(voiceName);
        _synthesizer.Rate = Math.Clamp(rate, -10, 10);
        _synthesizer.Volume = 100;
        EngineDisplayName = $"Windows TTS ({_synthesizer.Voice.Name})";
        _log($"Windows TTS ready with voice {_synthesizer.Voice.Name}; speech is generated locally.");
    }

    public string EngineDisplayName { get; }

    public static IReadOnlyList<WindowsVoiceInfo> GetInstalledVoices()
    {
        try
        {
            using var synthesizer = new SpeechSynthesizer();
            return synthesizer
                .GetInstalledVoices()
                .Where(voice => voice.Enabled)
                .Select(voice => new WindowsVoiceInfo(
                    voice.VoiceInfo.Name,
                    voice.VoiceInfo.Gender.ToString(),
                    voice.VoiceInfo.Culture?.DisplayName ?? string.Empty))
                .OrderBy(voice => voice.Name, StringComparer.CurrentCultureIgnoreCase)
                .ToList();
        }
        catch
        {
            return [];
        }
    }

    public async Task WriteWavAsync(string content, string wavPath, int chapterIndex, CancellationToken token)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        await _gate.WaitAsync(token);

        EventHandler<SpeakCompletedEventArgs>? completedHandler = null;
        CancellationTokenRegistration cancellationRegistration = default;
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        try
        {
            token.ThrowIfCancellationRequested();
            if (File.Exists(wavPath))
            {
                File.Delete(wavPath);
            }

            _synthesizer.SetOutputToWaveFile(
                wavPath,
                new SpeechAudioFormatInfo(22050, AudioBitsPerSample.Sixteen, AudioChannel.Mono));
            completedHandler = (_, args) =>
            {
                if (args.Error is not null)
                {
                    completion.TrySetException(args.Error);
                }
                else if (args.Cancelled)
                {
                    completion.TrySetCanceled(token);
                }
                else
                {
                    completion.TrySetResult();
                }
            };
            _synthesizer.SpeakCompleted += completedHandler;
            _synthesizer.SpeakAsync(content);
            cancellationRegistration = token.Register(() =>
            {
                try
                {
                    _synthesizer.SpeakAsyncCancelAll();
                }
                catch
                {
                    // Cancellation must not surface a secondary SAPI exception.
                }
            });

            await completion.Task;
            token.ThrowIfCancellationRequested();
        }
        catch
        {
            try
            {
                _synthesizer.SpeakAsyncCancelAll();
            }
            catch
            {
            }

            throw;
        }
        finally
        {
            cancellationRegistration.Dispose();
            if (completedHandler is not null)
            {
                _synthesizer.SpeakCompleted -= completedHandler;
            }

            try
            {
                _synthesizer.SetOutputToNull();
            }
            catch
            {
            }

            _gate.Release();
        }

        if (!File.Exists(wavPath))
        {
            throw new InvalidOperationException($"Windows TTS did not create a WAV file for chapter {chapterIndex}.");
        }
    }

    public ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return ValueTask.CompletedTask;
        }

        _disposed = true;
        try
        {
            _synthesizer.SpeakAsyncCancelAll();
        }
        catch
        {
        }

        _synthesizer.Dispose();
        _gate.Dispose();
        return ValueTask.CompletedTask;
    }
}
