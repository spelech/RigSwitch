namespace RigSwitch.Infrastructure.Windows.CoreAudio;

using System.Diagnostics;
using RigSwitch.Core.Enums;
using RigSwitch.Core.Interfaces;
using RigSwitch.Core.Models;
using RigSwitch.Core.Services;

/// <summary>
/// Monitors Windows CoreAudio default playback endpoints in the background,
/// enforcing primary speaker routing and immediately reverting unauthorized shifts to blacklisted devices.
/// </summary>
public sealed class AudioEndpointWatchdogService : IAudioEndpointWatchdogService
{
    private readonly INativeAudioProvider _provider;
    private readonly IAudioEndpointDirector _director;
    private readonly ISettingsStorageService _storage;
    private readonly int _debounceMs;

    private readonly object _syncLock = new();
    private readonly SemaphoreSlim _reentrancyLock = new(1, 1);

    private CancellationTokenSource? _debounceCts;
    private string? _activeExpectedEndpointId;
    private string? _intentionalSwitchEndpointId;
    private DateTime _intentionalSwitchTimestamp = DateTime.MinValue;

    private volatile bool _isRunning;
    private bool _isProfileSwitchInProgress;
    private volatile bool _disposed;

    /// <inheritdoc/>
    public bool IsRunning => _isRunning;

    /// <summary>
    /// Initializes a new instance of the <see cref="AudioEndpointWatchdogService"/> class.
    /// </summary>
    /// <param name="provider">The native audio provider exposing CoreAudio notifications.</param>
    /// <param name="director">The audio endpoint director for routing default audio devices.</param>
    /// <param name="storage">The settings storage service to load user settings.</param>
    /// <param name="debounceMs">The debounce delay window in milliseconds (default is 200ms).</param>
    public AudioEndpointWatchdogService(
        INativeAudioProvider provider,
        IAudioEndpointDirector director,
        ISettingsStorageService storage,
        int debounceMs = 200)
    {
        _provider = provider ?? throw new ArgumentNullException(nameof(provider));
        _director = director ?? throw new ArgumentNullException(nameof(director));
        _storage = storage ?? throw new ArgumentNullException(nameof(storage));
        _debounceMs = debounceMs;
    }

    /// <inheritdoc/>
    public void Start()
    {
        lock (_syncLock)
        {
            if (_disposed || _isRunning)
            {
                return;
            }

            _isRunning = true;
            _provider.DefaultDeviceChanged += OnDefaultDeviceChanged;
            _provider.DeviceStateChanged += OnDeviceStateChanged;
            ScheduleDebouncedEvaluation(null);
        }
    }

    private void ScheduleDebouncedEvaluation(string? defaultDeviceId)
    {
        var oldCts = _debounceCts;
        _debounceCts = new CancellationTokenSource();
        var token = _debounceCts.Token;
        if (oldCts != null)
        {
            oldCts.Cancel();
            oldCts.Dispose();
        }

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(_debounceMs, token).ConfigureAwait(false);
                await EvaluateEndpointChangeAsync(defaultDeviceId, token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // Debounced by newer event or explicitly stopped
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[AudioEndpointWatchdogService] Error processing device change: {ex}");
            }
        }, token);
    }

    /// <inheritdoc/>
    public void Stop()
    {
        lock (_syncLock)
        {
            if (!_isRunning)
            {
                return;
            }

            _isRunning = false;
            _provider.DefaultDeviceChanged -= OnDefaultDeviceChanged;
            _provider.DeviceStateChanged -= OnDeviceStateChanged;

            _debounceCts?.Cancel();
            _debounceCts?.Dispose();
            _debounceCts = null;
        }
    }

    /// <inheritdoc/>
    public void BeginProfileSwitch()
    {
        lock (_syncLock)
        {
            _isProfileSwitchInProgress = true;
            _debounceCts?.Cancel();
            _debounceCts?.Dispose();
            _debounceCts = null;
        }
    }

    /// <inheritdoc/>
    public void EndProfileSwitch()
    {
        lock (_syncLock)
        {
            _isProfileSwitchInProgress = false;
        }
    }

    /// <inheritdoc/>
    public void NotifyIntentionalSwitch(string endpointId)
    {
        if (string.IsNullOrWhiteSpace(endpointId))
        {
            return;
        }

        lock (_syncLock)
        {
            _activeExpectedEndpointId = endpointId;
            _intentionalSwitchEndpointId = endpointId;
            _intentionalSwitchTimestamp = DateTime.UtcNow;

            _debounceCts?.Cancel();
            _debounceCts?.Dispose();
            _debounceCts = null;
        }
    }

    private void OnDeviceStateChanged(string deviceId, DevicePresenceState newState)
    {
        if (!_isRunning || _disposed || string.IsNullOrWhiteSpace(deviceId))
        {
            return;
        }

        lock (_syncLock)
        {
            if (!_isRunning || _disposed || _isProfileSwitchInProgress)
            {
                return;
            }

            bool isDeviceArrival = newState == DevicePresenceState.Active;
            bool isExpectedDeviceDeparture = (newState == DevicePresenceState.NotPresent || newState == DevicePresenceState.Unplugged) &&
                                             IsExpectedOrIntentional(deviceId);

            if (!isDeviceArrival && !isExpectedDeviceDeparture)
            {
                return;
            }

            ScheduleDebouncedEvaluation(null);
        }
    }

    private void OnDefaultDeviceChanged(EDataFlow flow, ERole role, string defaultDeviceId)
    {
        if (!_isRunning || _disposed)
        {
            return;
        }

        if (flow != EDataFlow.eRender || (role != ERole.eConsole && role != ERole.eMultimedia))
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(defaultDeviceId))
        {
            return;
        }

        lock (_syncLock)
        {
            if (!_isRunning || _disposed)
            {
                return;
            }

            if (IsExpectedOrIntentional(defaultDeviceId))
            {
                return;
            }

            ScheduleDebouncedEvaluation(defaultDeviceId);
        }
    }

    private async Task EvaluateEndpointChangeAsync(string? newEndpointId, CancellationToken cancellationToken)
    {
        await _reentrancyLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (cancellationToken.IsCancellationRequested || !_isRunning || _disposed)
            {
                return;
            }

            lock (_syncLock)
            {
                if (_isProfileSwitchInProgress)
                {
                    return;
                }

                if (!string.IsNullOrWhiteSpace(newEndpointId) && IsExpectedOrIntentional(newEndpointId))
                {
                    return;
                }
            }

            var settings = await _storage.LoadSettingsAsync(cancellationToken).ConfigureAwait(false);
            if (settings == null)
            {
                return;
            }

            var blacklisted = settings.BlacklistedAudioEndpointIds;
            var renderEndpoints = TryGetRenderEndpoints();
            string effectiveEndpointId = newEndpointId
                ?? renderEndpoints?.FirstOrDefault(e => e.IsDefaultPlayback)?.Id
                ?? string.Empty;

            if (string.IsNullOrWhiteSpace(effectiveEndpointId))
            {
                return;
            }

            lock (_syncLock)
            {
                if (IsExpectedOrIntentional(effectiveEndpointId))
                {
                    return;
                }
            }

            bool isBlacklisted = AudioEndpointMatcher.MatchesBlacklist(
                effectiveEndpointId,
                blacklisted,
                renderEndpoints,
                settings.CachedDeviceNames,
                settings.CustomDeviceNames);
            if (isBlacklisted)
            {
                string? targetId = null;
                lock (_syncLock)
                {
                    targetId = ResolveActiveEndpointId(
                        _activeExpectedEndpointId,
                        blacklisted,
                        renderEndpoints,
                        settings.CachedDeviceNames,
                        settings.CustomDeviceNames);
                }

                if (string.IsNullOrWhiteSpace(targetId))
                {
                    var activePreset = settings.GetActivePreset(settings.LastActiveProfile);
                    targetId = ResolveEffectiveTargetEndpoint(
                        activePreset,
                        settings.ActiveAudioOutputMode,
                        blacklisted,
                        renderEndpoints,
                        settings.CachedDeviceNames,
                        settings.CustomDeviceNames);
                }

                if (!string.IsNullOrWhiteSpace(targetId))
                {
                    lock (_syncLock)
                    {
                        _activeExpectedEndpointId = targetId;
                    }

                    await _director.SetDefaultPlaybackEndpointAsync(targetId, cancellationToken).ConfigureAwait(false);
                }

                return;
            }

            // Enforce primary audio (or its active fallback) when enabled and in Primary audio mode
            if (settings.EnforcePrimaryAudio && settings.ActiveAudioOutputMode == AudioOutputMode.Primary)
            {
                var activePreset = settings.GetActivePreset(settings.LastActiveProfile);
                var effectiveTargetId = ResolveEffectiveTargetEndpoint(
                    activePreset,
                    AudioOutputMode.Primary,
                    blacklisted,
                    renderEndpoints,
                    settings.CachedDeviceNames,
                    settings.CustomDeviceNames);

                if (!string.IsNullOrWhiteSpace(effectiveTargetId) &&
                    !AudioEndpointMatcher.MatchesEndpoint(effectiveTargetId, effectiveEndpointId))
                {
                    lock (_syncLock)
                    {
                        _activeExpectedEndpointId = effectiveTargetId;
                    }

                    await _director.SetDefaultPlaybackEndpointAsync(effectiveTargetId, cancellationToken).ConfigureAwait(false);
                    return;
                }
            }

            // Allowed human switch between valid non-blacklisted devices (or startup / state-change baseline)
            lock (_syncLock)
            {
                _activeExpectedEndpointId = effectiveEndpointId;
            }
        }
        finally
        {
            try
            {
                _reentrancyLock.Release();
            }
            catch (ObjectDisposedException)
            {
            }
        }
    }

    private IReadOnlyList<AudioEndpointInfo>? TryGetRenderEndpoints()
    {
        try
        {
            return _provider.EnumerateRenderEndpoints();
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[AudioEndpointWatchdogService] Error enumerating render endpoints: {ex}");
            return null;
        }
    }

    private static string? ResolveEffectiveTargetEndpoint(
        WorkstationPreset activePreset,
        AudioOutputMode mode,
        IReadOnlyList<string>? blacklisted,
        IReadOnlyList<AudioEndpointInfo>? renderEndpoints,
        IDictionary<string, string>? cachedNames = null,
        IDictionary<string, string>? customNames = null)
    {
        if (activePreset.AudioPriorityIds is { Count: > 0 })
        {
            foreach (var candidateId in activePreset.AudioPriorityIds)
            {
                if (renderEndpoints is { Count: > 0 })
                {
                    var match = renderEndpoints.FirstOrDefault(e => e.State == DevicePresenceState.Active &&
                        !AudioEndpointMatcher.MatchesBlacklist(e, blacklisted, cachedNames, customNames) &&
                        (AudioEndpointMatcher.MatchesEndpoint(candidateId, e.Id) ||
                         AudioEndpointMatcher.MatchesFriendlyName(candidateId, e, cachedNames, customNames)));
                    if (match != null)
                    {
                        return match.Id;
                    }
                }
                else
                {
                    var resolved = ResolveActiveEndpointId(candidateId, blacklisted, renderEndpoints, cachedNames, customNames);
                    if (!string.IsNullOrWhiteSpace(resolved))
                    {
                        return resolved;
                    }
                }
            }

            return null;
        }

        var preferredId = (mode == AudioOutputMode.Secondary && !string.IsNullOrWhiteSpace(activePreset.SecondaryAudioId))
            ? activePreset.SecondaryAudioId
            : activePreset.PrimaryAudioId;

        if (renderEndpoints is { Count: > 0 })
        {
            var matchPreferred = renderEndpoints.FirstOrDefault(e => e.State == DevicePresenceState.Active &&
                !AudioEndpointMatcher.MatchesBlacklist(e, blacklisted, cachedNames, customNames) &&
                (AudioEndpointMatcher.MatchesEndpoint(preferredId, e.Id) ||
                 AudioEndpointMatcher.MatchesFriendlyName(preferredId, e, cachedNames, customNames)));
            if (matchPreferred != null)
            {
                return matchPreferred.Id;
            }

            var matchFallback = renderEndpoints.FirstOrDefault(e => e.State == DevicePresenceState.Active &&
                !AudioEndpointMatcher.MatchesBlacklist(e, blacklisted, cachedNames, customNames) &&
                (AudioEndpointMatcher.MatchesEndpoint(activePreset.FallbackAudioId, e.Id) ||
                 AudioEndpointMatcher.MatchesFriendlyName(activePreset.FallbackAudioId, e, cachedNames, customNames)));
            if (matchFallback != null)
            {
                return matchFallback.Id;
            }
        }
        else
        {
            return ResolveActiveEndpointId(preferredId, blacklisted, renderEndpoints, cachedNames, customNames)
                ?? ResolveActiveEndpointId(activePreset.FallbackAudioId, blacklisted, renderEndpoints, cachedNames, customNames);
        }

        return null;
    }

    private static string? ResolveActiveEndpointId(
        string? candidateId,
        IReadOnlyList<string>? blacklisted,
        IReadOnlyList<AudioEndpointInfo>? renderEndpoints,
        IDictionary<string, string>? cachedNames = null,
        IDictionary<string, string>? customNames = null)
    {
        if (string.IsNullOrWhiteSpace(candidateId))
        {
            return null;
        }

        if (AudioEndpointMatcher.MatchesBlacklist(candidateId, blacklisted, renderEndpoints, cachedNames, customNames))
        {
            return null;
        }

        if (renderEndpoints is { Count: > 0 })
        {
            return renderEndpoints.FirstOrDefault(e => e.State == DevicePresenceState.Active &&
                (AudioEndpointMatcher.MatchesEndpoint(candidateId, e.Id) ||
                 AudioEndpointMatcher.MatchesFriendlyName(candidateId, e, cachedNames, customNames)))?.Id;
        }

        return candidateId;
    }

    private bool IsExpectedOrIntentional(string endpointId)
    {
        if (!string.IsNullOrWhiteSpace(_activeExpectedEndpointId) &&
            AudioEndpointMatcher.MatchesEndpoint(endpointId, _activeExpectedEndpointId))
        {
            return true;
        }

        if (!string.IsNullOrWhiteSpace(_intentionalSwitchEndpointId) &&
            AudioEndpointMatcher.MatchesEndpoint(endpointId, _intentionalSwitchEndpointId) &&
            DateTime.UtcNow - _intentionalSwitchTimestamp < TimeSpan.FromSeconds(5))
        {
            return true;
        }

        return false;
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        Stop();

        _reentrancyLock.Dispose();
    }
}
