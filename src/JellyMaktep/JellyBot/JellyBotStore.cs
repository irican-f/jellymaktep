namespace JellyMaktep.JellyBot;

/// <summary>Where JellyBot is, and the access token of the gate in front of it.</summary>
public sealed class JellyBotSettings
{
    public string? Url { get; set; }

    public string? AccessTokenId { get; set; }

    public string? AccessToken { get; set; }
}

/// <summary>One file for the server, not Jellyfin's plugin configuration: that one is sent whole to the dashboard.</summary>
public sealed class JellyBotStore(string path)
{
    private readonly Lock _gate = new();

    public JellyBotSettings Load()
    {
        lock (_gate)
        {
            return JsonFile.Read<JellyBotSettings>(path) ?? new();
        }
    }

    /// <summary>
    /// Saves <paramref name="input"/>: a token left out (null) is kept, an empty one is cleared, and without an address
    /// there is no token. Returns why it was refused, never repeating a value, or null.
    /// </summary>
    public string? Save(JellyBotSettings input)
    {
        lock (_gate)
        {
            var url = input.Url?.Trim().TrimEnd('/') ?? string.Empty;
            if (url.Length == 0)
            {
                JsonFile.Write(path, new JellyBotSettings());
                return null;
            }

            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https")
                || uri.UserInfo.Length > 0 || uri.Query.Length > 0 || uri.Fragment.Length > 0)
            {
                return "The address must start with http:// or https://, without a user, a query or a fragment.";
            }

            var saved = JsonFile.Read<JellyBotSettings>(path) ?? new();
            var id = Token(input.AccessTokenId, saved.AccessTokenId);
            var token = Token(input.AccessToken, saved.AccessToken);
            if (id == null != (token == null))
            {
                return "The access token and its id go together: give both, or neither.";
            }

            if (id != null && uri.Scheme != "https")
            {
                return "With an access token the address must start with https://, or anyone in between could read the token. Use https, or clear the token.";
            }

            if ($"{id}{token}".Any(c => c is <= ' ' or > '~'))
            {
                return "The access token or its id has a character that can not be sent in a header.";
            }

            JsonFile.Write(path, new JellyBotSettings { Url = url, AccessTokenId = id, AccessToken = token });
            return null;
        }
    }

    private static string? Token(string? input, string? saved) =>
        input == null ? saved : input.Trim() is { Length: > 0 } value ? value : null;
}
