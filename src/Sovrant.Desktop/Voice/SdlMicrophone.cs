using SDL;
using Sovrant.Voice;

namespace Sovrant.Desktop.Voice;

/// <summary>The default recording device through SDL3, which covers Windows, macOS and Linux.</summary>
public sealed unsafe class SdlMicrophone : IMicrophone, IDisposable
{
    private SDL_AudioStream* _stream;
    private MemoryStream? _audio;

    public bool Start()
    {
        Cancel();
        try
        {
            if (!SDL3.SDL_InitSubSystem(SDL_InitFlags.SDL_INIT_AUDIO)) return false;

            var spec = new SDL_AudioSpec { format = SDL_AudioFormat.SDL_AUDIO_S16LE, channels = 1, freq = VoiceInput.SampleRate };
            _stream = SDL3.SDL_OpenAudioDeviceStream(SDL3.SDL_AUDIO_DEVICE_DEFAULT_RECORDING, &spec, null, 0);
            if (_stream is null || !SDL3.SDL_ResumeAudioStreamDevice(_stream))
            {
                Close();
                return false;
            }

            _audio = new MemoryStream();
            return true;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            return false;
        }
    }

    public double Poll()
    {
        if (_stream is null || _audio is null) return 0;

        var buffer = stackalloc byte[4096];
        var peak = 0;
        int read;
        while (_audio.Length < VoiceInput.MaxBytes && (read = SDL3.SDL_GetAudioStreamData(_stream, (nint)buffer, 4096)) > 0)
        {
            _audio.Write(new ReadOnlySpan<byte>(buffer, (int)Math.Min(read, VoiceInput.MaxBytes - _audio.Length)));
            for (var i = 0; i + 1 < read; i += 2)
                peak = Math.Max(peak, Math.Abs((int)(short)(buffer[i] | (buffer[i + 1] << 8))));
        }

        return Math.Min(1, Math.Sqrt(peak / 32768.0) * 1.4);
    }

    public byte[] Stop()
    {
        Poll();
        var recording = _audio?.ToArray() ?? [];
        Close();
        return recording;
    }

    public void Cancel() => Close();

    private void Close()
    {
        _audio?.Dispose();
        _audio = null;
        if (_stream is null) return;

        SDL3.SDL_DestroyAudioStream(_stream); // also closes the device it opened
        _stream = null;
        SDL3.SDL_QuitSubSystem(SDL_InitFlags.SDL_INIT_AUDIO);
    }

    public void Dispose() => Close();
}
