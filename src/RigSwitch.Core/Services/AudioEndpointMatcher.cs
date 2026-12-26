namespace RigSwitch.Core.Services;

using System.Text.RegularExpressions;
using RigSwitch.Core.Models;

/// <summary>
/// Shared matching helpers for resolving audio endpoints across Windows MMDevice GUID re-enumerations.
/// </summary>
public static partial class AudioEndpointMatcher
{
    private static readonly HashSet<string> GenericRolePrefixes = new(StringComparer.OrdinalIgnoreCase)
    {
        "Speakers",
        "Headphones",
        "Headset",
        "Headset Earphone",
        "Headset Microphone",
        "Microphone",
        "Desktop Microphone",
        "Digital Audio",
        "Digital Audio (HDMI)",
        "Digital Audio (S/PDIF)",
        "Line",
        "Line In",
        "Line Volume",
        "Internal AUX Jack",
        "Stereo Mix",
        "Rear",
        "Rear Pink In",
        "Front",
        "Front Green In",
        "Front Pink In",
        "Center",
        "Side",
        "Subwoofer",
        "NVIDIA Output"
    };

    private static readonly HashSet<string> SharedBusAdapters = new(StringComparer.OrdinalIgnoreCase)
    {
        "NVIDIA High Definition Audio",
        "High Definition Audio Device",
        "Realtek(R) Audio",
        "Realtek High Definition Audio",
        "AMD High Definition Audio Device",
        "Intel(R) Display Audio",
        "SteelSeries Sonar Virtual Audio Device",
        "Oculus Virtual Audio Device",
        "Virtual Desktop Audio",
        "Steam Streaming Speakers",
        "Steam Streaming Microphone",
        "NVIDIA Virtual Audio Device (Wave Extensible) (WDM)"
    };

    [GeneratedRegex(@"(?:\{[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}\}|[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12})", RegexOptions.RightToLeft)]
    private static partial Regex GuidPattern();

    [GeneratedRegex(@"^\d+-\s*")]
    private static partial Regex WindowsEnumerationPrefixPattern();

    /// <summary>
    /// Determines whether two endpoint identifiers refer to the same MMDevice GUID or exact string.
    /// </summary>
    public static bool MatchesEndpoint(string? idA, string? idB)
    {
        if (string.IsNullOrWhiteSpace(idA) || string.IsNullOrWhiteSpace(idB))
        {
            return false;
        }

        if (string.Equals(idA, idB, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        var matchA = GuidPattern().Match(idA);
        var matchB = GuidPattern().Match(idB);

        if (matchA.Success && matchB.Success &&
            Guid.TryParse(matchA.Value, out var guidA) &&
            Guid.TryParse(matchB.Value, out var guidB))
        {
            return guidA == guidB;
        }

        return false;
    }

    /// <summary>
    /// Determines whether an endpoint matches any entry in the blacklist by GUID, cached name, custom name, or specific USB adapter.
    /// </summary>
    public static bool MatchesBlacklist(
        string? endpointId,
        IReadOnlyList<string>? blacklisted,
        IReadOnlyList<AudioEndpointInfo>? endpoints,
        IDictionary<string, string>? cachedNames = null,
        IDictionary<string, string>? customNames = null)
    {
        if (string.IsNullOrWhiteSpace(endpointId) || blacklisted == null || blacklisted.Count == 0)
        {
            return false;
        }

        var endpoint = endpoints?.FirstOrDefault(e => MatchesEndpoint(e.Id, endpointId));
        return MatchesBlacklist(endpoint, endpointId, blacklisted, cachedNames, customNames);
    }

    /// <summary>
    /// Determines whether an <see cref="AudioEndpointInfo"/> matches any entry in the blacklist.
    /// </summary>
    public static bool MatchesBlacklist(
        AudioEndpointInfo? endpoint,
        IReadOnlyList<string>? blacklisted,
        IDictionary<string, string>? cachedNames = null,
        IDictionary<string, string>? customNames = null)
    {
        if (endpoint == null || blacklisted == null || blacklisted.Count == 0)
        {
            return false;
        }

        return MatchesBlacklist(endpoint, endpoint.Id, blacklisted, cachedNames, customNames);
    }

    private static bool MatchesBlacklist(
        AudioEndpointInfo? endpoint,
        string endpointId,
        IReadOnlyList<string> blacklisted,
        IDictionary<string, string>? cachedNames,
        IDictionary<string, string>? customNames)
    {
        foreach (var b in blacklisted)
        {
            if (string.IsNullOrWhiteSpace(b))
            {
                continue;
            }

            if (MatchesEndpoint(b, endpointId))
            {
                return true;
            }

            if (endpoint != null && MatchesFriendlyName(b, endpoint, cachedNames, customNames))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Determines whether a candidate ID (or name) matches an active <see cref="AudioEndpointInfo"/> by cached/custom name,
    /// non-generic model prefix, or specific (non-shared-bus) adapter name.
    /// </summary>
    public static bool MatchesFriendlyName(
        string? candidateId,
        AudioEndpointInfo? endpoint,
        IDictionary<string, string>? cachedNames = null,
        IDictionary<string, string>? customNames = null)
    {
        if (string.IsNullOrWhiteSpace(candidateId) || endpoint == null || string.IsNullOrWhiteSpace(endpoint.Name))
        {
            return false;
        }

        if (MatchesCandidateNameAgainstEndpoint(ResolveCandidateName(candidateId, cachedNames, customNames), endpoint))
        {
            return true;
        }

        if (cachedNames != null && customNames != null &&
            cachedNames.ContainsKey(candidateId) &&
            customNames.TryGetValue(candidateId, out var customName) &&
            MatchesCandidateNameAgainstEndpoint(customName, endpoint))
        {
            return true;
        }

        return false;
    }

    /// <summary>
    /// Overload for callers that only have the endpoint's friendly name string.
    /// </summary>
    public static bool MatchesFriendlyName(
        string? candidateId,
        string? endpointName,
        IDictionary<string, string>? cachedNames = null,
        IDictionary<string, string>? customNames = null)
    {
        if (string.IsNullOrWhiteSpace(candidateId) || string.IsNullOrWhiteSpace(endpointName))
        {
            return false;
        }

        return MatchesFriendlyName(
            candidateId,
            new AudioEndpointInfo(string.Empty, endpointName, string.Empty, Enums.DevicePresenceState.Active, false, false),
            cachedNames,
            customNames);
    }

    private static string? ResolveCandidateName(
        string candidateId,
        IDictionary<string, string>? cachedNames,
        IDictionary<string, string>? customNames)
    {
        if (cachedNames != null && cachedNames.TryGetValue(candidateId, out var cached) && !string.IsNullOrWhiteSpace(cached))
        {
            return cached;
        }

        if (customNames != null && customNames.TryGetValue(candidateId, out var custom) && !string.IsNullOrWhiteSpace(custom))
        {
            return custom;
        }

        if (!GuidPattern().IsMatch(candidateId))
        {
            return candidateId;
        }

        return null;
    }

    private static bool MatchesCandidateNameAgainstEndpoint(string? candidateName, AudioEndpointInfo endpoint)
    {
        if (string.IsNullOrWhiteSpace(candidateName) || string.IsNullOrWhiteSpace(endpoint.Name))
        {
            return false;
        }

        if (string.Equals(candidateName, endpoint.Name, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        var (candidatePrefix, candidateRawAdapter) = SplitEndpointName(candidateName);
        var (endpointPrefix, endpointRawAdapter) = SplitEndpointName(endpoint.Name);

        var candidateAdapter = NormalizeAdapterName(candidateRawAdapter);
        var endpointAdapter = NormalizeAdapterName(
            !string.IsNullOrWhiteSpace(endpointRawAdapter) ? endpointRawAdapter : endpoint.AdapterDescription);

        // Full normalized name match (e.g. "Headphones (2- Arctis Nova 7X)" == "Headphones (3- Arctis Nova 7X)")
        if (string.Equals(candidatePrefix, endpointPrefix, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(candidateAdapter, endpointAdapter, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        bool candidateHasSpecificPrefix = !string.IsNullOrWhiteSpace(candidatePrefix) && !GenericRolePrefixes.Contains(candidatePrefix);
        bool endpointHasSpecificPrefix = !string.IsNullOrWhiteSpace(endpointPrefix) && !GenericRolePrefixes.Contains(endpointPrefix);

        // Specific model prefix match (e.g. "MPG341CX OLED" == "MPG341CX OLED")
        if (candidateHasSpecificPrefix && endpointHasSpecificPrefix &&
            string.Equals(candidatePrefix, endpointPrefix, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        // Bare non-parenthesized adapter name match (e.g. "USB2.0 Device" or "2- USB2.0 Device")
        if (string.IsNullOrWhiteSpace(candidateRawAdapter))
        {
            var normalizedBare = NormalizeAdapterName(candidateName);
            if (!string.IsNullOrWhiteSpace(normalizedBare) &&
                !GenericRolePrefixes.Contains(normalizedBare) &&
                !SharedBusAdapters.Contains(normalizedBare) &&
                !string.IsNullOrWhiteSpace(endpointAdapter) &&
                string.Equals(normalizedBare, endpointAdapter, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        // Adapter fallback is ONLY for renamed-custom-prefix <-> generic-reset-prefix (e.g. "Pedals - Nobsound (USB2.0 Device)" <-> "Speakers (USB2.0 Device)").
        // Reject when both have distinct specific prefixes OR both have distinct generic roles (e.g. "Headset Earphone (Arctis)" vs "Headphones (Arctis)").
        if (candidateHasSpecificPrefix == endpointHasSpecificPrefix)
        {
            return false;
        }

        return !string.IsNullOrWhiteSpace(candidateAdapter) &&
               !string.IsNullOrWhiteSpace(endpointAdapter) &&
               !SharedBusAdapters.Contains(candidateAdapter) &&
               !SharedBusAdapters.Contains(endpointAdapter) &&
               string.Equals(candidateAdapter, endpointAdapter, StringComparison.OrdinalIgnoreCase);
    }

    private static (string Prefix, string Adapter) SplitEndpointName(string name)
    {
        var trimmed = name.Trim();
        if (trimmed.EndsWith(')'))
        {
            int depth = 0;
            for (int i = trimmed.Length - 1; i >= 0; i--)
            {
                if (trimmed[i] == ')')
                {
                    depth++;
                }
                else if (trimmed[i] == '(')
                {
                    depth--;
                    if (depth == 0)
                    {
                        var prefix = trimmed[..i].Trim();
                        var adapter = trimmed[(i + 1)..^1].Trim();
                        if (!string.IsNullOrWhiteSpace(prefix))
                        {
                            return (prefix, adapter);
                        }

                        break;
                    }
                }
            }
        }

        return (trimmed, string.Empty);
    }

    private static string NormalizeAdapterName(string adapter)
    {
        if (string.IsNullOrWhiteSpace(adapter))
        {
            return string.Empty;
        }

        return WindowsEnumerationPrefixPattern().Replace(adapter.Trim(), string.Empty).Trim();
    }
}
