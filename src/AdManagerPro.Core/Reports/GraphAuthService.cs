using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using AdManagerPro.Core.Configuration;

namespace AdManagerPro.Core.Reports;

public sealed class GraphAuthService
{
    private static readonly HttpClient Http = new();

    public async Task<string> GetTokenAsync(CloudCredentialProfile cred, CancellationToken ct)
    {
        var secret = ProfileStore.Unprotect(cred.EncryptedClientSecret);
        var body = new Dictionary<string, string>
        {
            ["client_id"] = cred.ClientId,
            ["client_secret"] = secret,
            ["scope"] = "https://graph.microsoft.com/.default",
            ["grant_type"] = "client_credentials"
        };

        var resp = await Http.PostAsync($"https://login.microsoftonline.com/{cred.TenantId}/oauth2/v2.0/token", new FormUrlEncodedContent(body), ct);
        resp.EnsureSuccessStatusCode();

        var json = await resp.Content.ReadFromJsonAsync<JsonElement>(ct);
        return json.GetProperty("access_token").GetString()!;
    }
}