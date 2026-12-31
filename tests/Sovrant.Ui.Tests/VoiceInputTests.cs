using Sovrant.Voice;
using Xunit;

namespace Sovrant.Ui.Tests;

/// <summary>Voice input: set-up, the checksum, and what comes out of a recording.</summary>
public sealed class VoiceInputTests : IDisposable
{
    private static readonly byte[] ModelBytes = "not really a model"u8.ToArray();
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "sovrant-voice-" + Guid.NewGuid().ToString("N"));

    // The SHA-1 of ModelBytes, standing in for the published checksum.
    private static readonly VoiceModel Model = VoiceModel.Base with
    {
        Sha1 = Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(ModelBytes)),
    };

    private sealed class Recognizer(string says) : ISpeechRecognizer
    {
        public int Samples { get; private set; }

        public Task<string> RecognizeAsync(string modelPath, float[] samples, CancellationToken cancellationToken)
        {
            Samples = samples.Length;
            return Task.FromResult(says);
        }

        public void Dispose() { }
    }

    private VoiceInput Voice(ISpeechRecognizer? recognizer = null, byte[]? download = null) =>
        new(_directory, recognizer ?? new Recognizer("hello"),
            (_, _) => Task.FromResult<Stream>(new MemoryStream(download ?? ModelBytes)));

    [Fact]
    public void Voice_Is_Not_Set_Up_Until_Someone_Sets_It_Up()
    {
        using var voice = Voice();
        Assert.Equal(VoiceState.NotSetUp, voice.State);
    }

    [Fact]
    public async Task SetUp_Downloads_The_Model_And_Is_Remembered()
    {
        using (var voice = Voice())
            await voice.SetUpAsync(Model, cancellationToken: TestContext.Current.CancellationToken);

        using var later = Voice();
        Assert.Equal(VoiceState.On, later.State);
        later.TurnOff();
        Assert.Equal(VoiceState.Off, later.State);
        Assert.True(later.IsDownloaded(Model));
    }

    [Fact]
    public async Task A_Download_With_The_Wrong_Checksum_Is_Thrown_Away()
    {
        using var voice = Voice(download: "something else"u8.ToArray());
        await Assert.ThrowsAsync<VoiceException>(() => voice.SetUpAsync(Model, cancellationToken: TestContext.Current.CancellationToken));
        Assert.Equal(VoiceState.NotSetUp, voice.State);
        Assert.Empty(Directory.GetFiles(_directory));
    }

    [Fact]
    public async Task A_Recording_Is_Written_Out_Without_Noise_Marks()
    {
        using var recognizer = new Recognizer(" [BLANK_AUDIO] Check the  build. (wind blowing)");
        using var voice = Voice(recognizer);
        await voice.SetUpAsync(Model, cancellationToken: TestContext.Current.CancellationToken);

        var words = await voice.TranscribeAsync(new byte[VoiceInput.SampleRate * 2], TestContext.Current.CancellationToken);

        Assert.Equal("Check the build.", words);
        Assert.Equal(VoiceInput.SampleRate, recognizer.Samples);
    }

    [Fact]
    public async Task Too_Short_Says_Nothing_And_Too_Long_Is_Refused()
    {
        using var voice = Voice();
        await voice.SetUpAsync(Model, cancellationToken: TestContext.Current.CancellationToken);

        Assert.Empty(await voice.TranscribeAsync(new byte[100], TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<VoiceException>(() => voice.TranscribeAsync(new byte[VoiceInput.MaxBytes + 2], TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData("", 0, "hello", "hello", 5)]
    [InlineData("Check this", 10, "please", "Check this please", 17)]
    [InlineData("Check this", 5, "all of", "Check all of this", 12)]
    [InlineData("Done.", 4, "now", "Done now.", 8)]
    [InlineData("Keep", 99, "  ", "Keep", 4)]
    public void Spoken_Words_Go_In_At_The_Cursor(string current, int caret, string spoken, string text, int after)
    {
        var (result, at) = VoiceText.Insert(current, caret, spoken);
        Assert.Equal(text, result);
        Assert.Equal(after, at);
    }

    public void Dispose()
    {
        if (Directory.Exists(_directory))
            Directory.Delete(_directory, recursive: true);
    }
}
