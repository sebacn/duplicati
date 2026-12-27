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

using System;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading;
using System.Threading.Tasks;

namespace Duplicati.Library
{
    public class OAuthHttpMessageHandler : HttpClientHandler
    {
        /// <summary>
        /// Requests which contain a property with this name (in 'request.Properties') will not have the authentication header automatically added.
        /// </summary>
        public const string DISABLE_AUTHENTICATION_PROPERTY = "OAuthHttpMessageHandler_DisableAuthentication";

        private readonly OAuthHelperHttpClient? m_oauth;

        public OAuthHttpMessageHandler(string authid, string protocolKey, string oauthurl)
        {
            this.m_oauth = new OAuthHelperHttpClient(authid, protocolKey, oauthurl);
        }

        /// <summary>
        /// Creates the handler with the given token client, so tests do not depend on the shared http client factory
        /// </summary>
        /// <param name="oauth">The client that fetches the access tokens</param>
        protected OAuthHttpMessageHandler(OAuthHelperHttpClient oauth)
        {
            this.m_oauth = oauth;
        }

        /// <summary>
        /// Creates the handler without a token client, for handlers that get the access tokens without an AuthID.
        /// These must override <see cref="SendAsync"/>
        /// </summary>
        protected OAuthHttpMessageHandler()
        {
        }

        private static readonly HttpRequestOptionsKey<bool> PreventAuthenticationOption = new HttpRequestOptionsKey<bool>("PreventAuthentication");

        /// <summary>
        /// Prevents authentication from being applied on the given request
        /// </summary>
        /// <param name="request">Request to not authenticate</param>
        /// <returns>Request to not authenticate</returns>
        public HttpRequestMessage PreventAuthentication(HttpRequestMessage request)
        {
            request.Options.Set(PreventAuthenticationOption, true);
            return request;
        }

        /// <summary>
        /// Checks if the request was given to <see cref="PreventAuthentication"/>
        /// </summary>
        /// <param name="request">The request to check</param>
        /// <returns><c>true</c> if the request must be sent without authentication; <c>false</c> otherwise</returns>
        protected static bool IsAuthenticationPrevented(HttpRequestMessage request)
            => request.Options.TryGetValue(PreventAuthenticationOption, out var preventAuth) && preventAuth;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (!IsAuthenticationPrevented(request))
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await (this.m_oauth ?? throw new InvalidOperationException("The handler has no token client")).GetAccessTokenAsync(cancellationToken).ConfigureAwait(false));
            return await base.SendAsync(request, cancellationToken).ConfigureAwait(false);
        }
    }
}
