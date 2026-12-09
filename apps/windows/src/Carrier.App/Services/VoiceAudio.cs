using Carrier.Core.Messaging;
using Carrier.Voice;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI.Dispatching;
using NAudio.Wave;

namespace Carrier.App.Services;

/// <summary>
/// Records the default microphone as 8 kHz mono 16-bit PCM, the input Codec 2 expects
/// (PROTOCOL.md §5.5). Windows converts from the device's own format. Properties change on the UI thread.
/// </summary>
public sealed partial class VoiceRecorder : ObservableObject, IDisposable
{
    private readonly DispatcherQueue _dispatcher;
    private readonly List<short> _samples = [];
    private readonly object _gate = new();
    private WaveInEvent? _input;
    private int _maxSamples;
    private Action? _onLimit;

    public VoiceRecorder(DispatcherQueue dispatcher)
    {
        _dispatcher = dispatcher;
    }

    [ObservableProperty]
    public partial bool IsRecording { get; private set; }

    /// <summary>Recorded length so far.</summary>
    [ObservableProperty]
    public partial TimeSpan Elapsed { get; private set; }

    /// <summary>Input level of the last buffer, 0–1.</summary>
    [ObservableProperty]
    public partial double Level { get; private set; }

    /// <summary>Starts recording; returns an error message in Portuguese, or <c>null</c>.</summary>
    public string? Start(int maxSeconds, Action onLimit)
    {
        if (IsRecording)
        {
            return null;
        }

        if (WaveInEvent.DeviceCount == 0)
        {
            return "Nenhum microfone encontrado. Conecte um microfone e tente de novo.";
        }

        lock (_gate)
        {
            _samples.Clear();
            _samples.Capacity = Math.Max(_samples.Capacity, maxSeconds * VoiceContent.SampleRate);
        }

        _maxSamples = maxSeconds * VoiceContent.SampleRate;
        _onLimit = onLimit;
        var input = new WaveInEvent
        {
            WaveFormat = new WaveFormat(VoiceContent.SampleRate, 16, 1),
            BufferMilliseconds = 100,
        };
        input.DataAvailable += OnDataAvailable;
        try
        {
            input.StartRecording();
        }
        catch (NAudio.MmException ex)
        {
            input.Dispose();
            return ex.Result == NAudio.MmResult.BadDeviceId
                ? "Nenhum microfone encontrado. Conecte um microfone e tente de novo."
                : "O Windows não liberou o microfone. Confira em Configurações → Privacidade e segurança → Microfone se aplicativos da área de trabalho podem usá-lo.";
        }

        _input = input;
        Elapsed = TimeSpan.Zero;
        Level = 0;
        IsRecording = true;
        return null;
    }

    /// <summary>Stops and returns the recording.</summary>
    public short[] Stop()
    {
        StopInput();
        lock (_gate)
        {
            return [.. _samples];
        }
    }

    /// <summary>Stops and discards the recording.</summary>
    public void Cancel()
    {
        StopInput();
        lock (_gate)
        {
            _samples.Clear();
        }
    }

    public void Dispose() => Cancel();

    private void StopInput()
    {
        if (_input is not { } input)
        {
            return;
        }

        _input = null;
        input.DataAvailable -= OnDataAvailable;
        input.StopRecording();
        input.Dispose();
        IsRecording = false;
        Level = 0;
    }

    private void OnDataAvailable(object? sender, WaveInEventArgs e)
    {
        int count = e.BytesRecorded / 2;
        double sum = 0;
        int total;
        lock (_gate)
        {
            for (int i = 0; i < count && _samples.Count < _maxSamples; i++)
            {
                short sample = BitConverter.ToInt16(e.Buffer, i * 2);
                _samples.Add(sample);
                sum += (double)sample * sample;
            }

            total = _samples.Count;
        }

        double rms = count == 0 ? 0 : Math.Sqrt(sum / count) / 32768;
        bool full = total >= _maxSamples;
        _dispatcher.TryEnqueue(() =>
        {
            if (!IsRecording)
            {
                return;
            }

            Elapsed = TimeSpan.FromSeconds((double)total / VoiceContent.SampleRate);
            Level = Math.Min(1, rms * 4);
            if (full)
            {
                _onLimit?.Invoke();
            }
        });
    }
}

/// <summary>Plays one voice message at a time. Properties change on the UI thread.</summary>
public sealed partial class VoicePlayer : ObservableObject, IDisposable
{
    private readonly DispatcherQueue _dispatcher;
    private readonly DispatcherQueueTimer _timer;
    private WaveOutEvent? _output;
    private RawSourceWaveStream? _stream;

    public VoicePlayer(DispatcherQueue dispatcher)
    {
        _dispatcher = dispatcher;
        _timer = dispatcher.CreateTimer();
        _timer.Interval = TimeSpan.FromMilliseconds(100);
        _timer.Tick += (_, _) => UpdateProgress();
    }

    /// <summary>The message playing now, or <c>null</c>.</summary>
    [ObservableProperty]
    public partial Guid? Playing { get; private set; }

    /// <summary>Position in the message playing, 0–1.</summary>
    [ObservableProperty]
    public partial double Progress { get; private set; }

    /// <summary>Plays <paramref name="voice"/>, or stops it when it is already playing.</summary>
    public void Toggle(Guid id, VoiceContent voice)
    {
        bool same = Playing == id;
        Stop();
        if (same)
        {
            return;
        }

        short[] samples = VoiceCodec.Decode(voice);
        byte[] pcm = new byte[samples.Length * 2];
        Buffer.BlockCopy(samples, 0, pcm, 0, pcm.Length);
        _stream = new RawSourceWaveStream(new MemoryStream(pcm), new WaveFormat(VoiceContent.SampleRate, 16, 1));
        var output = new WaveOutEvent();
        output.Init(_stream);
        output.PlaybackStopped += OnPlaybackStopped;
        _output = output;
        Playing = id;
        Progress = 0;
        output.Play();
        _timer.Start();
    }

    public void Dispose() => Stop();

    public void Stop()
    {
        _timer.Stop();
        if (_output is { } output)
        {
            _output = null;
            output.PlaybackStopped -= OnPlaybackStopped;
            output.Stop();
            output.Dispose();
        }

        _stream?.Dispose();
        _stream = null;
        Playing = null;
        Progress = 0;
    }

    private void OnPlaybackStopped(object? sender, StoppedEventArgs e) => _dispatcher.TryEnqueue(() =>
    {
        if (ReferenceEquals(sender, _output))
        {
            Stop();
        }
    });

    private void UpdateProgress()
    {
        if (_stream is { Length: > 0 } stream)
        {
            Progress = Math.Min(1, (double)stream.Position / stream.Length);
        }
    }
}
