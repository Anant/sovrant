using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Sovrant.Voice;

/// <summary>Whether people can speak messages on this computer.</summary>
public enum VoiceState
{
    /// <summary>No admin has set it up, or the model file is gone. The microphone offers set-up.</summary>
    NotSetUp,

    /// <summary>Ready to use.</summary>
    On,

    /// <summary>An admin turned it off. The microphone is not shown.</summary>
    Off,
}

/// <summary>Voice could not be set up or used. The message is written for the person.</summary>
public sealed class VoiceException : Exception
{
    public VoiceException() { }
    public VoiceException(string message) : base(message) { }
    public VoiceException(string message, Exception innerException) : base(message, innerException) { }
}

/// <summary>
/// Voice input for this computer: whether it is on, which model it uses, fetching that model, and
/// writing out a recording. Recordings are held in memory only. The choice is kept beside the model
/// (not in the database), because it belongs to the computer doing the work.
/// </summary>
public sealed partial class VoiceInput : IDisposable
{
    /// <summary>Samples per second of the 16-bit mono audio <see cref="TranscribeAsync"/> takes.</summary>
    public const int SampleRate = 16_000;

    /// <summary>The longest one recording can be.</summary>
    public static readonly TimeSpan MaxRecording = TimeSpan.FromMinutes(2);

    /// <summary>The most bytes a recording can hold, with a second to spare for the stop to land.</summary>
    public static readonly int MaxBytes = SampleRate * 2 * ((int)MaxRecording.TotalSeconds + 1);

    private readonly string _directory;
    private readonly ISpeechRecognizer _recognizer;
    private readonly Func<Uri, CancellationToken, Task<Stream>> _fetch;
    private readonly SemaphoreSlim _speaking = new(1, 1);
    private readonly SemaphoreSlim _downloading = new(1, 1);
    private static readonly HttpClient Http = new() { Timeout = Timeout.InfiniteTimeSpan };

    public VoiceInput(string? directory = null, ISpeechRecognizer? recognizer = null,
        Func<Uri, CancellationToken, Task<Stream>>? fetch = null)
    {
        _directory = directory ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".sovrant", "voice");
        _recognizer = recognizer ?? new WhisperRecognizer();
        _fetch = fetch ?? ((uri, ct) => Http.GetStreamAsync(uri, ct));
    }

    /// <summary>The model chosen for this computer.</summary>
    public VoiceModel Model => VoiceModel.From(Read().Model);

    public VoiceState State
    {
        get
        {
            var saved = Read();
            if (saved.Enabled == false) return VoiceState.Off;
            return saved.Enabled == true && IsDownloaded(VoiceModel.From(saved.Model)) ? VoiceState.On : VoiceState.NotSetUp;
        }
    }

    public bool IsDownloaded(VoiceModel model)
    {
        ArgumentNullException.ThrowIfNull(model);
        return File.Exists(PathOf(model));
    }

    /// <summary>Turns voice off, keeping the downloaded model.</summary>
    public void TurnOff() => Write(new Saved(false, Model.Key));

    /// <summary>
    /// Turns voice on with <paramref name="model"/>, downloading it first if it is not here.
    /// <paramref name="progress"/> hears how many bytes have arrived.
    /// </summary>
    public async Task SetUpAsync(VoiceModel model, IProgress<long>? progress = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(model);
        await _downloading.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!IsDownloaded(model))
                await DownloadAsync(model, progress, cancellationToken).ConfigureAwait(false);
            Write(new Saved(true, model.Key));
        }
        finally
        {
            _downloading.Release();
        }
    }

    /// <summary>Writes out a recording: 16 kHz, mono, 16-bit little-endian. Empty when nothing was said.</summary>
    public async Task<string> TranscribeAsync(ReadOnlyMemory<byte> audio, CancellationToken cancellationToken = default)
    {
        if (State != VoiceState.On) throw new VoiceException("Voice isn’t set up.");
        if (audio.Length > MaxBytes) throw new VoiceException("That recording is longer than 2 minutes.");

        // Under a third of a second is a double click, and Whisper invents words for it.
        if (audio.Length < SampleRate * 2 / 3) return string.Empty;

        var samples = ToSamples(audio.Span);
        await _speaking.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var text = await _recognizer.RecognizeAsync(PathOf(Model), samples, cancellationToken).ConfigureAwait(false);
            return Clean(text);
        }
        catch (Exception ex) when (ex is not (OperationCanceledException or VoiceException))
        {
            // Whisper's own errors name native libraries and model files; keep them as the cause.
            throw new VoiceException("Sovrant couldn’t write that out. The speech engine didn’t start on this computer.", ex);
        }
        finally
        {
            _speaking.Release();
        }
    }

    internal static float[] ToSamples(ReadOnlySpan<byte> audio)
    {
        var samples = new float[audio.Length / 2];
        for (var i = 0; i < samples.Length; i++)
            samples[i] = (short)(audio[2 * i] | (audio[(2 * i) + 1] << 8)) / 32768f;
        return samples;
    }

    // Whisper marks silence and noises as [BLANK_AUDIO], (wind blowing) and the like.
    [GeneratedRegex(@"\[[^\]]*\]|\([^)]*\)|\*[^*]*\*")]
    private static partial Regex Noises();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();

    private static string Clean(string text) => Spaces().Replace(Noises().Replace(text, " "), " ").Trim();

    private async Task DownloadAsync(VoiceModel model, IProgress<long>? progress, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(_directory);
        var part = PathOf(model) + ".part";
        try
        {
            using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA1);
            {
                var source = await _fetch(model.Source, cancellationToken).ConfigureAwait(false);
                await using var sourceScope = source.ConfigureAwait(false);
                var target = File.Create(part);
                await using var targetScope = target.ConfigureAwait(false);
                var buffer = new byte[128 * 1024];
                long total = 0;
                int read;
                while ((read = await source.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
                {
                    await target.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                    sha.AppendData(buffer, 0, read);
                    progress?.Report(total += read);
                }
            }

            if (!Convert.ToHexString(sha.GetHashAndReset()).Equals(model.Sha1, StringComparison.OrdinalIgnoreCase))
                throw new VoiceException("The downloaded model didn’t match its checksum, so it was thrown away. Try again.");
            File.Move(part, PathOf(model), overwrite: true);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or UnauthorizedAccessException)
        {
            throw new VoiceException($"Couldn’t download the speech model: {ex.Message}", ex);
        }
        finally
        {
            if (File.Exists(part)) File.Delete(part);
        }
    }

    private string PathOf(VoiceModel model) => Path.Combine(_directory, model.FileName);

    private string SettingsPath => Path.Combine(_directory, "voice.json");

    private Saved Read()
    {
        try
        {
            return File.Exists(SettingsPath)
                ? JsonSerializer.Deserialize<Saved>(File.ReadAllText(SettingsPath)) ?? new Saved(null, null)
                : new Saved(null, null);
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            return new Saved(null, null);
        }
    }

    private void Write(Saved saved)
    {
        try
        {
            Directory.CreateDirectory(_directory);
            File.WriteAllText(SettingsPath, JsonSerializer.Serialize(saved));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new VoiceException($"Couldn’t save the voice setting: {ex.Message}", ex);
        }
    }

    public void Dispose()
    {
        _recognizer.Dispose();
        _speaking.Dispose();
        _downloading.Dispose();
    }

    private sealed record Saved(bool? Enabled, string? Model);
}
