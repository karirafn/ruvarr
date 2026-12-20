namespace Ruvarr.Settings.Queries.TestRadarrConnection;

public sealed record TestRadarrConnectionQuery(string RadarrBaseAddress, string RadarrApiKey, bool UseStoredApiKey);
