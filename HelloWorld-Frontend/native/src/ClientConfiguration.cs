using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace MSUO.Client;

// The transport endpoint and local hosting preference are independent.
// This class reads one snapshot of the frontend configuration.
internal sealed class ClientConfiguration
{
    internal Uri? Endpoint { get; private set; }
    internal int? Port { get; private set; }
    internal NetworkToEdgeConfig Edge { get; private set; } = NetworkToEdgeConfig.Disabled;
    internal Dictionary<string, string> LegacyFields { get; } = new(StringComparer.Ordinal);

    internal static ClientConfiguration Load(string path, bool requireClientSection)
    {
        JsonDocument doc;
        try
        {
            using var reader = new StreamReader(path);
            doc = JsonDocument.Parse(reader.ReadToEnd());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
            or JsonException or ArgumentException or NotSupportedException)
        {
            throw new InvalidOperationException("Cannot read a valid frontend configuration file.");
        }
        using (doc)
        {
            var root = doc.RootElement;
            var config = new ClientConfiguration { Edge = NetworkToEdgeConfig.Parse(root) };
            if (root.TryGetProperty("MSUO-Client", out var client))
            {
                if (client.ValueKind != JsonValueKind.Object)
                    throw new ArgumentException("MSUO-Client must be an object.");
                if (!client.TryGetProperty("Port", out var port) ||
                    port.ValueKind != JsonValueKind.Number ||
                    !port.TryGetInt32(out int number) || number < 0 || number > 65535)
                    throw new ArgumentException("MSUO-Client.Port must be an integer from 0 to 65535.");
                if (!client.TryGetProperty("Endpoint", out var endpoint) ||
                    endpoint.ValueKind != JsonValueKind.String ||
                    !Uri.TryCreate(endpoint.GetString(), UriKind.Absolute, out var uri) ||
                    (uri.Scheme != "http" && uri.Scheme != "https") || string.IsNullOrEmpty(uri.Host) ||
                    uri.UserInfo.Length != 0 || uri.Fragment.Length != 0)
                    throw new ArgumentException("MSUO-Client.Endpoint must be an absolute HTTP(S) URL without credentials or fragment.");
                config.Port = number;
                config.Endpoint = uri;
            }
            else if (requireClientSection)
                throw new ArgumentException("Missing MSUO-Client configuration object.");

            if (root.TryGetProperty("LegacyValueFields", out var mappings))
            {
                if (mappings.ValueKind != JsonValueKind.Object)
                    throw new ArgumentException("LegacyValueFields must be an object.");
                foreach (var mapping in mappings.EnumerateObject())
                {
                    if (mapping.Value.ValueKind != JsonValueKind.Array)
                        throw new ArgumentException("LegacyValueFields entries must be arrays of unique nonempty IDs.");
                    var ids = new HashSet<string>(StringComparer.Ordinal);
                    foreach (var field in mapping.Value.EnumerateArray())
                    {
                        if (field.ValueKind != JsonValueKind.String || string.IsNullOrEmpty(field.GetString()) ||
                            !ids.Add(field.GetString()!))
                            throw new ArgumentException("LegacyValueFields entries must be arrays of unique nonempty IDs.");
                    }
                    if (!config.LegacyFields.TryAdd(mapping.Name, mapping.Value.GetRawText()))
                        throw new ArgumentException("Duplicate LegacyValueFields mapping.");
                }
            }
            return config;
        }
    }
}
