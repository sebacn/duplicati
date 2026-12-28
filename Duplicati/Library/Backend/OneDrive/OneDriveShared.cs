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
using Duplicati.Library.Backend.MicrosoftGraph;
using Duplicati.Library.Interface;

namespace Duplicati.Library.Backend
{
    /// <summary>
    /// Stores files in one folder of a drive that belongs to someone else. The backend signs in as an app
    /// registration in the tenant of the owner, so the computer that runs the backup needs no account there,
    /// and the app can be limited to the folder with the Files.SelectedOperations.Selected permission.
    /// Without the ID of a folder, it uses the app folder of the app registration, with the Files.ReadWrite.AppFolder permission.
    /// </summary>
    /// <remarks>
    /// Such an app is denied access to the root of the drive, so all items are addressed from the ID of the folder.
    /// </remarks>
    public class OneDriveShared : MicrosoftGraphBackend
    {
        private const string TENANT_ID_OPTION = "tenant-id";
        private const string CLIENT_ID_OPTION = "client-id";
        private const string CLIENT_SECRET_OPTION = "client-secret";
        private const string DRIVE_ID_OPTION = "drive-id";
        private const string FOLDER_ID_OPTION = "folder-id";
        private const string PROTOCOL_KEY = "onedriveshared";

        private readonly string driveId;
        private readonly SemaphoreSlim appFolderLock = new SemaphoreSlim(1, 1);

        /// <summary>
        /// The ID of the folder, or <c>null</c> until the app folder is found
        /// </summary>
        private string? folderId;

        public OneDriveShared()
        {
            // Constructor needed for dynamic loading to find it
            driveId = null!;
        }

        public OneDriveShared(string url, Dictionary<string, string?> options)
            : this(url, options, CreateHandler(options))
        {
        }

        internal OneDriveShared(string url, Dictionary<string, string?> options, OAuthHttpMessageHandler handler)
            : base(url, PROTOCOL_KEY, options, handler)
        {
            driveId = GetIdOption(options, DRIVE_ID_OPTION);
            folderId = string.IsNullOrWhiteSpace(options.GetValueOrDefault(FOLDER_ID_OPTION))
                ? null
                : GetIdOption(options, FOLDER_ID_OPTION);
        }

        public override string ProtocolKey => PROTOCOL_KEY;

        public override string DisplayName => Strings.OneDriveShared.DisplayName;

        protected override async Task<string> GetDrivePath(CancellationToken cancelToken)
        {
            var drivePath = $"/drives/{driveId}";
            if (Volatile.Read(ref folderId) == null)
                await FindAppFolderAsync(drivePath, cancelToken).ConfigureAwait(false);

            return drivePath;
        }

        protected override string BaseItemId => folderId ?? throw new InvalidOperationException("The app folder is not found yet");

        /// <summary>
        /// Finds the ID of the app folder. OneDrive creates the folder if it does not exist.
        /// </summary>
        private async Task FindAppFolderAsync(string drivePath, CancellationToken cancelToken)
        {
            // Only one request at a time, so the first use does not try to create the folder more than once
            await appFolderLock.WaitAsync(cancelToken).ConfigureAwait(false);
            try
            {
                if (folderId != null)
                    return;

                var folder = await Utility.Utility.WithTimeout(m_timeouts.ShortTimeout, cancelToken,
                    ct => GetAsync<DriveItem>($"{ApiVersion}{drivePath}/special/approot", ct)
                ).ConfigureAwait(false);

                Volatile.Write(ref folderId, folder.Id);
            }
            catch (MicrosoftGraphException ex) when (ex.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.NotFound)
            {
                throw new UserInformationException(Strings.OneDriveShared.AppFolderFailed(FOLDER_ID_OPTION), "OneDriveSharedAppFolderFailed", ex);
            }
            finally
            {
                appFolderLock.Release();
            }
        }

        protected override DescriptionTemplateDelegate DescriptionTemplate => Strings.OneDriveShared.Description;

        protected override IList<ICommandLineArgument> AuthenticationCommands => [
            new CommandLineArgument(TENANT_ID_OPTION, CommandLineArgument.ArgumentType.String, Strings.OneDriveShared.TenantIdShort, Strings.OneDriveShared.TenantIdLong),
            new CommandLineArgument(CLIENT_ID_OPTION, CommandLineArgument.ArgumentType.String, Strings.OneDriveShared.ClientIdShort, Strings.OneDriveShared.ClientIdLong),
            new CommandLineArgument(CLIENT_SECRET_OPTION, CommandLineArgument.ArgumentType.Password, Strings.OneDriveShared.ClientSecretShort, Strings.OneDriveShared.ClientSecretLong),
        ];

        protected override IList<ICommandLineArgument> AdditionalSupportedCommands => [
            new CommandLineArgument(DRIVE_ID_OPTION, CommandLineArgument.ArgumentType.String, Strings.OneDriveShared.DriveIdShort, Strings.OneDriveShared.DriveIdLong),
            new CommandLineArgument(FOLDER_ID_OPTION, CommandLineArgument.ArgumentType.String, Strings.OneDriveShared.FolderIdShort, Strings.OneDriveShared.FolderIdLong),
        ];

        /// <inheritdoc/>
        public override async Task<IQuotaInfo?> GetQuotaInfoAsync(CancellationToken cancelToken)
        {
            try
            {
                return await base.GetQuotaInfoAsync(cancelToken).ConfigureAwait(false);
            }
            catch (MicrosoftGraphException ex) when (ex.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.NotFound)
            {
                // The quota is on the drive, which an app with access to only a shared folder may not read
                return null;
            }
        }

        private static OAuthHttpMessageHandler CreateHandler(Dictionary<string, string?> options)
            => new ClientCredentialsHttpMessageHandler(
                GetIdOption(options, TENANT_ID_OPTION),
                GetIdOption(options, CLIENT_ID_OPTION),
                GetRequiredOption(options, CLIENT_SECRET_OPTION));

        private static string GetRequiredOption(Dictionary<string, string?> options, string name)
        {
            var value = options.GetValueOrDefault(name);
            if (string.IsNullOrWhiteSpace(value))
                throw new UserInformationException(Strings.OneDriveShared.MissingOption(name), "OneDriveSharedMissingOption");
            return value.Trim();
        }

        /// <summary>
        /// Gets an option that is used as a segment of a request url, so it cannot have characters that change which url it is
        /// </summary>
        private static string GetIdOption(Dictionary<string, string?> options, string name)
        {
            var value = GetRequiredOption(options, name);
            if (value is "." or ".." || !value.All(x => char.IsAsciiLetterOrDigit(x) || x is '!' or '-' or '_' or '.'))
                throw new UserInformationException(Strings.OneDriveShared.InvalidOption(name), "OneDriveSharedInvalidOption");
            return value;
        }
    }
}
