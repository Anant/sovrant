using System.Text;
using Whisper.net;

namespace Sovrant.Voice;

/// <summary>Whisper (whisper.cpp) through Whisper.net. The model stays loaded between messages.</summary>
public sealed class WhisperRecognizer : ISpeechRecognizer
{
    private WhisperFactory? _factory;
    private string? _loaded;

    public async Task<string> RecognizeAsync(string modelPath, float[] samples, CancellationToken cancellationToken)
    {
        if (_factory is null || _loaded != modelPath)
        {
            _factory?.Dispose();
            _factory = await Task.Run(() => WhisperFactory.FromPath(modelPath), cancellationToken).ConfigureAwait(false);
            _loaded = modelPath;
        }

        var processor = _factory.CreateBuilder().WithLanguage("en").Build();
        await using var processorScope = processor.ConfigureAwait(false);
        var text = new StringBuilder();
        await foreach (var segment in processor.ProcessAsync(samples, cancellationToken).ConfigureAwait(false))
            text.Append(segment.Text);
        return text.ToString();
    }

    public void Dispose() => _factory?.Dispose();
}
