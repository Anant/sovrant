namespace Sovrant.Voice;

/// <summary>Turns speech into text on this computer.</summary>
public interface ISpeechRecognizer : IDisposable
{
    /// <summary>Writes out 16 kHz mono samples using the model at <paramref name="modelPath"/>.</summary>
    Task<string> RecognizeAsync(string modelPath, float[] samples, CancellationToken cancellationToken);
}
