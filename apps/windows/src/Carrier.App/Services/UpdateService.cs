using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI.Dispatching;
using Velopack;
using Velopack.Sources;

namespace Carrier.App.Services;

public enum UpdateState
{
    /// <summary>Running from a build folder, not from an installed copy: updates are off.</summary>
    NotInstalled,
    Idle,
    Checking,
    UpToDate,
    Downloading,
    /// <summary>Downloaded and staged: installs on restart, or on the next start.</summary>
    Ready,
    Failed,
}

/// <summary>
/// Keeps the app up to date from GitHub Releases (docs/UPDATES.md). It checks shortly after start
/// and then every few hours, downloads a new version in the background and stages it. Velopack
/// installs a staged version on the next start, and the user can also restart right away.
/// </summary>
/// <remarks>
/// Releases are beta for now, so pre-releases are included. The <c>CARRIER_UPDATE_URL</c>
/// environment variable points the app at another feed (an http(s) URL or a local folder with
/// <c>releases.*.json</c>), which is how the update flow is tested without publishing.
/// </remarks>
public sealed partial class UpdateService : ObservableObject
{
    public const string RepositoryUrl = "https://github.com/BirdRa1n/Carrier";

    private static readonly TimeSpan FirstCheckDelay = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan CheckInterval = TimeSpan.FromHours(6);

    private readonly SettingsStore _settings;
    private readonly UpdateManager? _manager;
    private DispatcherQueue? _dispatcher;
    private DispatcherQueueTimer? _timer;
    private VelopackAsset? _staged;

    public UpdateService(SettingsStore settings)
    {
        _settings = settings;
        try
        {
            var manager = new UpdateManager(CreateSource());
            if (manager.IsInstalled)
            {
                _manager = manager;
                _staged = manager.UpdatePendingRestart;
            }
        }
        catch (Exception)
        {
            // A broken install or locator leaves updates off; the app itself keeps working.
        }

        CurrentVersion = _manager?.CurrentVersion?.ToString() ?? typeof(UpdateService).Assembly
            .GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
            .OfType<System.Reflection.AssemblyInformationalVersionAttribute>()
            .FirstOrDefault()?.InformationalVersion.Split('+')[0] ?? "0.0.0";

        State = _manager is null ? UpdateState.NotInstalled : _staged is null ? UpdateState.Idle : UpdateState.Ready;
        AvailableVersion = _staged?.Version?.ToString();
    }

    /// <summary>Installed version, e.g. "0.2.0-beta.1".</summary>
    public string CurrentVersion { get; }

    public bool IsInstalled => _manager is not null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusText), nameof(IsBusy), nameof(CanRestart), nameof(CanCheck))]
    public partial UpdateState State { get; private set; }

    /// <summary>Version found on the feed, once one newer than <see cref="CurrentVersion"/> exists.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusText), nameof(ReleaseNotesUrl))]
    public partial string? AvailableVersion { get; private set; }

    /// <summary>Download progress, 0–100.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusText))]
    public partial int Progress { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusText))]
    public partial DateTimeOffset? LastChecked { get; private set; }

    public bool AutoUpdate
    {
        get => _settings.Current.AutoUpdate;
        set
        {
            if (value != AutoUpdate)
            {
                _settings.Update(s => s with { AutoUpdate = value });
                OnPropertyChanged();
                if (value)
                {
                    _ = CheckAsync();
                }
            }
        }
    }

    public bool IsBusy => State is UpdateState.Checking or UpdateState.Downloading;

    public bool CanCheck => IsInstalled && !IsBusy && State != UpdateState.Ready;

    public bool CanRestart => State == UpdateState.Ready;

    public string ReleaseNotesUrl => AvailableVersion is { } v ? $"{RepositoryUrl}/releases/tag/v{v}" : $"{RepositoryUrl}/releases";

    /// <summary>One line for the Settings card.</summary>
    public string StatusText => State switch
    {
        UpdateState.NotInstalled => "Atualizações automáticas só funcionam na versão instalada.",
        UpdateState.Checking => "Procurando atualizações…",
        UpdateState.Downloading => $"Baixando a versão {AvailableVersion}… {Progress} %",
        UpdateState.Ready => $"A versão {AvailableVersion} está pronta. Ela é instalada ao reiniciar o Carrier.",
        UpdateState.UpToDate => $"Você está na versão mais recente.{Checked()}",
        UpdateState.Failed => $"Não foi possível procurar atualizações agora. Sem internet, tudo bem: o Carrier funciona sem ela.{Checked()}",
        _ => AutoUpdate
            ? "As atualizações são baixadas sozinhas e instaladas ao reiniciar."
            : "Atualização automática desligada.",
    };

    /// <summary>Raised on the UI thread when a new version has been downloaded and staged.</summary>
    public event EventHandler? UpdateReady;

    public void Attach(DispatcherQueue dispatcher)
    {
        _dispatcher = dispatcher;
        if (_manager is null)
        {
            return;
        }

        _timer = dispatcher.CreateTimer();
        _timer.Interval = FirstCheckDelay;
        _timer.Tick += (_, _) =>
        {
            _timer.Interval = CheckInterval;
            if (AutoUpdate)
            {
                _ = CheckAsync();
            }
        };
        _timer.Start();
    }

    /// <summary>Checks the feed and, when there is a newer version, downloads and stages it.</summary>
    public async Task CheckAsync()
    {
        if (_manager is null || IsBusy || State == UpdateState.Ready)
        {
            return;
        }

        State = UpdateState.Checking;
        try
        {
            UpdateInfo? update = await _manager.CheckForUpdatesAsync();
            LastChecked = DateTimeOffset.Now;
            if (update is null)
            {
                State = UpdateState.UpToDate;
                return;
            }

            AvailableVersion = update.TargetFullRelease.Version.ToString();
            Progress = 0;
            State = UpdateState.Downloading;
            await _manager.DownloadUpdatesAsync(update, p => Post(() => Progress = p));

            _staged = update.TargetFullRelease;
            State = UpdateState.Ready;
            UpdateReady?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception)
        {
            // No internet is the normal case for a LoRa messenger: report it quietly and retry later.
            LastChecked = DateTimeOffset.Now;
            State = UpdateState.Failed;
        }
    }

    /// <summary>Closes the app, installs the staged version and opens it again with the same arguments.</summary>
    public void RestartToUpdate()
    {
        if (_manager is null || _staged is null)
        {
            return;
        }

        string[] args = Environment.GetCommandLineArgs().Skip(1).ToArray();
        _manager.ApplyUpdatesAndRestart(_staged, args);
    }

    private string Checked() => LastChecked is { } at
        ? $" Última verificação às {at.ToLocalTime().ToString("HH:mm", CultureInfo.GetCultureInfo("pt-BR"))}."
        : string.Empty;

    private void Post(Action action)
    {
        if (_dispatcher is null || _dispatcher.HasThreadAccess)
        {
            action();
        }
        else
        {
            _dispatcher.TryEnqueue(() => action());
        }
    }

    private static IUpdateSource CreateSource()
    {
        string? feed = Environment.GetEnvironmentVariable("CARRIER_UPDATE_URL");
        if (string.IsNullOrWhiteSpace(feed))
        {
            return new GithubSource(RepositoryUrl, accessToken: null, prerelease: true);
        }

        return feed.StartsWith("http", StringComparison.OrdinalIgnoreCase)
            ? new SimpleWebSource(feed)
            : new SimpleFileSource(new DirectoryInfo(feed));
    }
}
