namespace RigSwitch.Tests.Unit;

using NSubstitute;
using RigSwitch.Core.Enums;
using RigSwitch.Core.Interfaces;
using RigSwitch.Core.Models;
using RigSwitch.Core.Services;
using RigSwitch.Infrastructure.Windows.CoreAudio;
using Xunit;

public sealed class AudioEndpointMatcherTests
{
    [Fact]
    public void RenamedShakerBlacklist_MatchesReenumeratedGenericUsbEndpoint()
    {
        const string oldId = "{0.0.0.00000000}.{a93d1563-1db8-4f4f-b4ef-1620d6e3ac2c}";
        const string newId = "{0.0.0.00000000}.{6cffcb3d-8a49-4967-a5f4-9788327b7d9a}";
        var cachedNames = new Dictionary<string, string>
        {
            [oldId] = "Pedals - Nobsound (USB2.0 Device)"
        };

        var endpoints = new List<AudioEndpointInfo>
        {
            new(newId, "Speakers (USB2.0 Device)", "USB2.0 Device", DevicePresenceState.Active, true, false),
            new("{0.0.0.00000000}.{82a06123-b553-4c48-9299-e47b62cb13e5}", "Speakers (Pebble V3)", "Pebble V3", DevicePresenceState.Active, false, false)
        };

        Assert.True(AudioEndpointMatcher.MatchesBlacklist(newId, [oldId], endpoints, cachedNames));
        Assert.False(AudioEndpointMatcher.MatchesBlacklist("{0.0.0.00000000}.{82a06123-b553-4c48-9299-e47b62cb13e5}", [oldId], endpoints, cachedNames));
    }

    [Fact]
    public void GenericSpeakersPrefix_DoesNotMatchDifferentSpeakerDevice()
    {
        const string shakerId = "{0.0.0.00000000}.{718d54a1-7f58-429a-9e33-1c16d427b48b}";
        const string pebbleId = "{0.0.0.00000000}.{82a06123-b553-4c48-9299-e47b62cb13e5}";
        var cachedNames = new Dictionary<string, string>
        {
            [shakerId] = "Speakers (USB2.0 Device)"
        };

        var pebbleEndpoint = new AudioEndpointInfo(pebbleId, "Speakers (Pebble V3)", "Pebble V3", DevicePresenceState.Active, false, false);

        Assert.False(AudioEndpointMatcher.MatchesBlacklist(pebbleEndpoint, [shakerId], cachedNames));
    }

    [Fact]
    public void WindowsEnumerationNumberPrefix_StillMatchesSameWirelessHeadset()
    {
        const string oldId = "{0.0.0.00000000}.{3e6b3331-831c-4109-bbf4-4a009ab4dfe5}";
        const string newId = "{0.0.0.00000000}.{5cd3eb80-cf8d-414a-b639-91106f1f151d}";
        var cachedNames = new Dictionary<string, string>
        {
            [oldId] = "Headphones (2- Arctis Nova 7X)"
        };

        var newEndpoint = new AudioEndpointInfo(newId, "Headphones (3- Arctis Nova 7X)", "Arctis Nova 7X", DevicePresenceState.Active, false, false);

        Assert.True(AudioEndpointMatcher.MatchesFriendlyName(oldId, newEndpoint, cachedNames));
    }

    [Fact]
    public void MultiEndpointDeviceWithDifferentGenericRoles_DoesNotCrossMatch()
    {
        const string chatId = "{0.0.0.00000000}.{11111111-1111-1111-1111-111111111111}";
        const string gameId = "{0.0.0.00000000}.{22222222-2222-2222-2222-222222222222}";
        var cachedNames = new Dictionary<string, string>
        {
            [chatId] = "Headset Earphone (Arctis Nova 7X)"
        };

        var headphonesEndpoint = new AudioEndpointInfo(gameId, "Headphones (Arctis Nova 7X)", "Arctis Nova 7X", DevicePresenceState.Active, false, false);

        Assert.False(AudioEndpointMatcher.MatchesBlacklist(headphonesEndpoint, [chatId], cachedNames));
    }

    [Fact]
    public void NestedParenthesesInAdapterName_HandlesRealtekIntelAndNvidiaWdm()
    {
        const string realtekOld = "{0.0.0.00000000}.{33333333-3333-3333-3333-333333333333}";
        const string intelId = "{0.0.0.00000000}.{44444444-4444-4444-4444-444444444444}";
        const string wdmId = "{0.0.0.00000000}.{55555555-5555-5555-5555-555555555555}";

        var cachedNames = new Dictionary<string, string>
        {
            [realtekOld] = "Speakers (Realtek(R) Audio)",
            [intelId] = "MSI G274QPF (Intel(R) Display Audio)",
            [wdmId] = "Speakers (NVIDIA Virtual Audio Device (Wave Extensible) (WDM))"
        };

        var realtekNew = new AudioEndpointInfo("{0.0.0.00000000}.{66666666-6666-6666-6666-666666666666}", "Speakers (2- Realtek(R) Audio)", "Realtek(R) Audio", DevicePresenceState.Active, false, false);
        var otherIntelMonitor = new AudioEndpointInfo("{0.0.0.00000000}.{77777777-7777-7777-7777-777777777777}", "Dell U2723QE (Intel(R) Display Audio)", "Intel(R) Display Audio", DevicePresenceState.Active, false, false);
        var wdmOther = new AudioEndpointInfo("{0.0.0.00000000}.{88888888-8888-8888-8888-888888888888}", "NVIDIA HDMI Out (NVIDIA Virtual Audio Device (Wave Extensible) (WDM))", "NVIDIA Virtual Audio Device (Wave Extensible) (WDM)", DevicePresenceState.Active, false, false);

        Assert.True(AudioEndpointMatcher.MatchesFriendlyName(realtekOld, realtekNew, cachedNames));
        Assert.False(AudioEndpointMatcher.MatchesFriendlyName(intelId, otherIntelMonitor, cachedNames));
        Assert.False(AudioEndpointMatcher.MatchesBlacklist(wdmOther, [wdmId], cachedNames));
    }

    [Fact]
    public void CustomDeviceNamesAndBareAdapterNames_MatchWithAdapterDescriptionFallback()
    {
        const string oldId = "{0.0.0.00000000}.{99999999-9999-9999-9999-999999999999}";
        const string newId = "{0.0.0.00000000}.{aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa}";
        var cachedNames = new Dictionary<string, string>
        {
            [oldId] = "Speakers (2- USB Audio Adapter)"
        };
        var customNames = new Dictionary<string, string>
        {
            [oldId] = "Chassis - Fosi BST-1"
        };

        var endpointWithoutParens = new AudioEndpointInfo(newId, "Chassis - Fosi BST-1", "USB Audio Adapter", DevicePresenceState.Active, false, false);

        Assert.True(AudioEndpointMatcher.MatchesFriendlyName(oldId, endpointWithoutParens, cachedNames, customNames));
        Assert.True(AudioEndpointMatcher.MatchesBlacklist(endpointWithoutParens, ["2- USB Audio Adapter"], cachedNames, customNames));
    }

    [Fact]
    public void SharedNvidiaBus_DoesNotCrossMatchDifferentMonitors()
    {
        const string oledId = "{0.0.0.00000000}.{07d8ca11-7c35-4b1d-9f24-ee998cc5e183}";
        const string rigMonitorId = "{0.0.0.00000000}.{42a467a0-2b1c-49f1-8364-338604f756b5}";
        var cachedNames = new Dictionary<string, string>
        {
            [oledId] = "MPG341CX OLED (NVIDIA High Definition Audio)"
        };

        var rigMonitor = new AudioEndpointInfo(rigMonitorId, "VG34VQL3A (NVIDIA High Definition Audio)", "NVIDIA High Definition Audio", DevicePresenceState.Active, false, false);

        Assert.False(AudioEndpointMatcher.MatchesFriendlyName(oledId, rigMonitor, cachedNames));
    }

    [Fact]
    public async Task WatchdogStart_RevertsWhenDefaultIsAlreadyBlacklistedByNameOnStartup()
    {
        const string oldShakerId = "{0.0.0.00000000}.{a93d1563-1db8-4f4f-b4ef-1620d6e3ac2c}";
        const string newShakerId = "{0.0.0.00000000}.{6cffcb3d-8a49-4967-a5f4-9788327b7d9a}";
        const string oldPebbleId = "{0.0.0.00000000}.{d2b56b79-f353-4fb0-81b6-ecef8e95e57a}";
        const string newPebbleId = "{0.0.0.00000000}.{82a06123-b553-4c48-9299-e47b62cb13e5}";

        var settings = new UserSettings
        {
            BlacklistedAudioEndpointIds = [oldShakerId],
            CachedDeviceNames = new Dictionary<string, string>
            {
                [oldShakerId] = "Pedals - Nobsound (USB2.0 Device)",
                [oldPebbleId] = "Speakers (Pebble V3)"
            },
            DeskPresets =
            [
                new WorkstationPreset { PrimaryAudioId = oldPebbleId }
            ]
        };

        var provider = Substitute.For<INativeAudioProvider>();
        var director = Substitute.For<IAudioEndpointDirector>();
        var storage = Substitute.For<ISettingsStorageService>();
        storage.LoadSettingsAsync(Arg.Any<CancellationToken>()).Returns(settings);
        provider.EnumerateRenderEndpoints().Returns(
        [
            new AudioEndpointInfo(newShakerId, "Speakers (USB2.0 Device)", "USB2.0 Device", DevicePresenceState.Active, true, false),
            new AudioEndpointInfo(newPebbleId, "Speakers (Pebble V3)", "Pebble V3", DevicePresenceState.Active, false, false)
        ]);

        using var watchdog = new AudioEndpointWatchdogService(provider, director, storage, debounceMs: 50);
        watchdog.Start();

        for (var i = 0; i < 40 && !director.ReceivedCalls().Any(); i++)
        {
            await Task.Delay(25);
        }

        await director.Received(1).SetDefaultPlaybackEndpointAsync(newPebbleId, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Watchdog_RevertsToNewActiveGuidWhenExpectedEndpointReenumerated()
    {
        const string oldPebbleId = "{0.0.0.00000000}.{d2b56b79-f353-4fb0-81b6-ecef8e95e57a}";
        const string newPebbleId = "{0.0.0.00000000}.{82a06123-b553-4c48-9299-e47b62cb13e5}";
        const string shakerId = "{0.0.0.00000000}.{6cffcb3d-8a49-4967-a5f4-9788327b7d9a}";

        var settings = new UserSettings
        {
            BlacklistedAudioEndpointIds = [shakerId],
            CachedDeviceNames = new Dictionary<string, string>
            {
                [oldPebbleId] = "Speakers (Pebble V3)",
                [shakerId] = "Speakers (USB2.0 Device)"
            },
            DeskPresets =
            [
                new WorkstationPreset { PrimaryAudioId = oldPebbleId }
            ]
        };

        var provider = Substitute.For<INativeAudioProvider>();
        var director = Substitute.For<IAudioEndpointDirector>();
        var storage = Substitute.For<ISettingsStorageService>();
        storage.LoadSettingsAsync(Arg.Any<CancellationToken>()).Returns(settings);
        provider.EnumerateRenderEndpoints().Returns(
        [
            new AudioEndpointInfo(newPebbleId, "Speakers (Pebble V3)", "Pebble V3", DevicePresenceState.Active, false, false),
            new AudioEndpointInfo(shakerId, "Speakers (USB2.0 Device)", "USB2.0 Device", DevicePresenceState.Active, true, false)
        ]);

        using var watchdog = new AudioEndpointWatchdogService(provider, director, storage, debounceMs: 50);
        watchdog.Start();
        watchdog.NotifyIntentionalSwitch(oldPebbleId);

        provider.DefaultDeviceChanged += Raise.Event<Action<EDataFlow, ERole, string>>(
            EDataFlow.eRender, ERole.eConsole, shakerId);

        for (var i = 0; i < 40 && !director.ReceivedCalls().Any(); i++)
        {
            await Task.Delay(25);
        }

        await director.Received(1).SetDefaultPlaybackEndpointAsync(newPebbleId, Arg.Any<CancellationToken>());
        await director.DidNotReceive().SetDefaultPlaybackEndpointAsync(oldPebbleId, Arg.Any<CancellationToken>());
    }
}
