namespace Sovrant.Voice;

/// <summary>A speech model Sovrant can use, with the checksum published by whisper.cpp.</summary>
public sealed record VoiceModel(string Key, string Name, string FileName, string Size, string Sha1)
{
    /// <summary>Quicker, and good for short messages.</summary>
    public static readonly VoiceModel Base = new("base", "Base", "ggml-base.en.bin", "142 MB", "137c40403d78fd54d454da0f9bd998f78703390c");

    /// <summary>More accurate, and slower.</summary>
    public static readonly VoiceModel Small = new("small", "Small", "ggml-small.en.bin", "466 MB", "db8a495a91d927739e50b3fc1cc4c6b8f6c2d022");

    /// <summary>Where the model is downloaded from: the whisper.cpp model list.</summary>
    public Uri Source => new($"https://huggingface.co/ggerganov/whisper.cpp/resolve/main/{FileName}");

    /// <summary>The model with this key, or <see cref="Base"/>.</summary>
    public static VoiceModel From(string? key) => key == Small.Key ? Small : Base;
}
