// Copyright (C) 2026, The Duplicati Team
// https://duplicati.com, hello@duplicati.com
// 
// Permission is hereby granted, free of charge, to any person obtaining a 
// copy of this software and associated documentation files (the "Software"), 
// to deal in the Software without restriction, including without limitation 
// the rights to use, copy, modify, merge, publish, distribute, sublicense, 
// and/or sell copies of the Software, and to permit persons to whom the 
// Software is furnished to do so, subject to the following conditions:
// 
// The above copyright notice and this permission notice shall be included in 
// all copies or substantial portions of the Software.
// 
// THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS 
// OR IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY, 
// FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE 
// AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER 
// LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING 
// FROM, OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER 
// DEALINGS IN THE SOFTWARE.

using System.Net;
using System.Net.Http.Headers;
using Duplicati.Library.Interface;
using Newtonsoft.Json;

namespace Duplicati.Library.Backend
{
    /// <summary>
    /// Authenticates Graph requests as an app registration, with the OAuth client credentials flow.
    /// The client secret is only sent to the Microsoft sign-in server, and not to a Duplicati OAuth server.
    /// </summary>
    internal class ClientCredentialsHttpMessageHandler : OAuthHttpMessageHandler
    {
        private const string LOGIN_ADDRESS = "https://login.microsoftonline.com";
        private const string GRAPH_SCOPE = "https://graph.microsoft.com/.default";

        /// <summary>
        /// Timeout for the sign-in requests
        /// </summary>
        private static readonly TimeSpan SIGN_IN_TIMEOUT = TimeSpan.FromSeconds(25);

        /// <summary>
        /// How long before it expires a token is replaced
        /// </summary>
        private static readonly TimeSpan EXPIRY_MARGIN = TimeSpan.FromMinutes(5);

        private readonly string tenantId;
        private readonly string clientId;
        private readonly string clientSecret;

        private readonly SemaphoreSlim tokenLock = new SemaphoreSlim(1, 1);
        private string? token;
        private DateTime tokenExpires;

        public ClientCredentialsHttpMessageHandler(string tenantId, string clientId, string clientSecret)
        {
            this.tenantId = tenantId;
            this.clientId = clientId;
            this.clientSecret = clientSecret;
        }

        /// <summary>
        /// Sends a request as it is, overridden by tests to answer without a network
        /// </summary>
        protected virtual Task<HttpResponseMessage> SendUnauthenticatedAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => base.SendAsync(PreventAuthentication(request), cancellationToken);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (IsAuthenticationPrevented(request))
                return await SendUnauthenticatedAsync(request, cancellationToken).ConfigureAwait(false);

            var accessToken = await GetAccessTokenAsync(cancellationToken).ConfigureAwait(false);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);

            var response = await SendUnauthenticatedAsync(request, cancellationToken).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.Unauthorized)
                // The content may not be possible to send again, so the caller retries, and then gets a new token
                Interlocked.CompareExchange(ref token, null, accessToken);

            return response;
        }

        private async Task<string> GetAccessTokenAsync(CancellationToken cancellationToken)
        {
            await tokenLock.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                var current = Volatile.Read(ref token);
                if (current != null && DateTime.UtcNow < tokenExpires)
                    return current;

                using var request = new HttpRequestMessage(HttpMethod.Post, $"{LOGIN_ADDRESS}/{tenantId}/oauth2/v2.0/token");
                request.Content = new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["grant_type"] = "client_credentials",
                    ["client_id"] = clientId,
                    ["client_secret"] = clientSecret,
                    ["scope"] = GRAPH_SCOPE,
                });

                var (status, body) = await Utility.Utility.WithTimeout(SIGN_IN_TIMEOUT, cancellationToken, async ct =>
                {
                    using var response = await SendUnauthenticatedAsync(request, ct).ConfigureAwait(false);
                    return (response.StatusCode, await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
                }).ConfigureAwait(false);

                // The sign-in server is busy or failing, which a later attempt can get past
                if ((int)status >= 500 || status is HttpStatusCode.TooManyRequests or HttpStatusCode.RequestTimeout)
                    throw new HttpRequestException(Strings.OneDriveShared.SignInFailed($"{(int)status} {status}"), null, status);

                TokenResponse? result = null;
                try
                {
                    result = JsonConvert.DeserializeObject<TokenResponse>(body);
                }
                catch (JsonException)
                {
                    // Reported below, from the status or the missing token
                }

                if (status != HttpStatusCode.OK)
                    throw new UserInformationException(Strings.OneDriveShared.SignInFailed(result?.ErrorDescription ?? result?.Error ?? $"{(int)status} {status}"), "OneDriveSharedSignInFailed");
                if (string.IsNullOrWhiteSpace(result?.AccessToken))
                    throw new UserInformationException(Strings.OneDriveShared.MissingAccessToken, "OneDriveSharedMissingAccessToken");

                tokenExpires = DateTime.UtcNow.AddSeconds(result.ExpiresIn) - EXPIRY_MARGIN;
                Volatile.Write(ref token, result.AccessToken);
                return result.AccessToken;
            }
            finally
            {
                tokenLock.Release();
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
                tokenLock.Dispose();
            base.Dispose(disposing);
        }

        private sealed class TokenResponse
        {
            [JsonProperty("access_token")]
            public string? AccessToken { get; set; }

            [JsonProperty("expires_in")]
            public int ExpiresIn { get; set; }

            [JsonProperty("error")]
            public string? Error { get; set; }

            [JsonProperty("error_description")]
            public string? ErrorDescription { get; set; }
        }
    }
}
