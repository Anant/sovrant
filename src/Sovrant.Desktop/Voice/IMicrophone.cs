namespace Sovrant.Desktop.Voice;

/// <summary>This computer's microphone, giving 16 kHz, 16-bit mono audio held in memory.</summary>
public interface IMicrophone
{
    /// <summary>Starts recording. Returns false when there is no microphone Sovrant may use.</summary>
    bool Start();

    /// <summary>Collects what has arrived and returns how loud it was, from 0 to 1.</summary>
    double Poll();

    /// <summary>Stops and returns the recording.</summary>
    byte[] Stop();

    /// <summary>Stops and throws the recording away.</summary>
    void Cancel();
}
