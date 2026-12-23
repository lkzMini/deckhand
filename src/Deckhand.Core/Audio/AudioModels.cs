namespace Deckhand.Core.Audio;

public enum MediaKey
{
    PlayPause,
    Next,
    Previous,
    Stop,
}

public sealed record OutputVolume(int Percent, bool Muted);

/// <summary>Null parts mean that the PC has no such default device.</summary>
public sealed record AudioState(OutputVolume? Output, bool? MicrophoneMuted);

/// <summary>Controls the default Windows audio devices. Implementations throw when a device is missing.</summary>
public interface IAudioRuntime
{
    AudioState GetState();

    void SetVolume(int percent);

    void SetOutputMuted(bool muted);

    void SetMicrophoneMuted(bool muted);

    void PressMediaKey(MediaKey key);
}

/// <summary>There is no default device of the requested kind.</summary>
public sealed class AudioDeviceMissingException() : Exception("The PC has no such audio device.");
