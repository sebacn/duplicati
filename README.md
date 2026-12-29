# Duplicati

**English** | [中文](./README.zh-CN.md) | [日本語](./README.ja-JP.md)

Store securely encrypted backups on cloud storage services!

[![License](<https://img.shields.io/badge/license-MIT%20(core)-blue.svg>)](https://github.com/duplicati/duplicati/blob/master/LICENSE)
[![Gurubase](https://img.shields.io/badge/Gurubase-Ask%20Duplicati%20Guru-006BFF)](https://gurubase.io/g/duplicati)
[![Plumber Score](https://score.getplumber.io/github.com/duplicati/duplicati.svg)](https://score.getplumber.io/github.com/duplicati/duplicati)

Duplicati is a free, open-source backup client that securely stores encrypted, incremental, and compressed backups on cloud storage services and remote file servers. It supports:

&nbsp;&nbsp; _Amazon S3, [IDrive e2](https://www.idrive.com/e2/duplicati "Using Duplicati with IDrive e2"), [Backblaze (B2)](https://www.backblaze.com/blog/duplicati-backups-cloud-storage/ "Duplicati with Backblaze B2 Cloud Storage"), Box, Dropbox, FTP, Google Cloud and Drive, MEGA, Microsoft Azure and OneDrive, Rackspace Cloud Files, OpenStack Storage (Swift), Storj DCS, SSH (SFTP), WebDAV, Tencent Cloud Object Storage (COS), Aliyun OSS, [and more!](https://docs.duplicati.com/backup-destinations/destination-overview)_

The Duplicati core is licensed under the MIT license. The contents of the `proprietary/` folder are covered by the [Duplicati Inc Software license](proprietary/LICENSE) instead. Duplicati is available for Windows, macOS, and Linux.

# Download

[Click here to download the latest Duplicati release.](https://duplicati.com/download)

The beta release will automatically notify you of updates and allows you to upgrade with a single click (or command in the terminal). For even more [bleeding edge access, check the latest releases](https://github.com/duplicati/duplicati/releases) or choose another update channel in the UI or on the commandline.

All releases are GPG-signed with the public key [3DAC703D](https://keys.openpgp.org/search?q=0xC20E90473DAC703D). The latest signature file and ASCII signature file are available on [the Duplicati download page](https://github.com/duplicati/duplicati/releases).

# Support

Duplicati is supported by an [active community and you can reach them via our forum](https://forum.duplicati.com).

We also provide a comprehensive [Duplicati manual](https://docs.duplicati.com), which you can [contribute to](https://github.com/duplicati/documentation).

# Features

- Duplicati uses AES-256 encryption (or GNU Privacy Guard) to secure all data before uploading.
- Only initial backup is with full contents, all additional backups are differential to save bandwidth and storage
- Built-in scheduler ensures backups stay up-to-date automatically.
- An integrated updater notifies you of new releases.
- Encrypted backups can be transferred to destinations like FTP, WebDAV, SSH (SFTP), Amazon S3, and more.
- Flexible backup options: back up folders, specific file types (e.g., documents or images), or use custom filters.
- Available as a user-friendly application or a command-line tool.
- Supports backing up open or locked files using Volume Snapshot Service (VSS) on Windows or Logical Volume Manager (LVM) on Linux.
- Advanced options for filters, deletion rules, transfer settings, bandwidth limits, and more.

# Added in This Fork: Microsoft OneDrive Shared Folder and App Folder

This fork adds the destination `onedriveshared` for OneDrive for Business and SharePoint. It covers two options:

| Option | Where the backups are | Use it when | Set up by hand |
|---|---|---|---|
| **Shared folder** | A folder that you choose | You want the app to reach only this one folder. Recommended for most backups | [Steps](./Duplicati/Library/Backend/OneDrive/README.md#set-up-a-shared-folder-by-hand) |
| **App folder** | `Apps/<name of the app>`, made by OneDrive | You want a simpler setup, and to see the free space in Duplicati | [Steps](./Duplicati/Library/Backend/OneDrive/README.md#set-up-the-app-folder-by-hand) |

Both options:

- Give each person or computer a backup folder of its own, without access to the other files in the drive.
- Sign in as an app registration in Microsoft Entra, without an AuthID, an OAuth server, or an account for the person who makes the backup.
- Need the parameters `tenant-id`, `client-id`, `client-secret`, and `drive-id`. The shared folder also needs `folder-id`. Without it, Duplicati uses the app folder.

**[How to set up and use `onedriveshared`](./Duplicati/Library/Backend/OneDrive/README.md)**

The official Duplicati releases do not have this destination, so it needs a [build of this fork](#build-the-package).

## Build the Package

These steps build the portable Windows package (ZIP) in PowerShell. You need Git, the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) and [Node.js](https://nodejs.org/).

1. **Create a key, only once.** The build signs its update information with this key. Choose a password for it, and keep the key file outside the repository. Do not use `testfile.key1` from the repository, because its password is public.

   ```powershell
   git clone https://github.com/sebacn/duplicati.git C:\Temp\duplicati-release
   cd C:\Temp\duplicati-release\ReleaseBuilder
   mkdir C:\Keys
   dotnet run -- create-key C:\Keys\duplicati-fork.key
   ```

2. **Build the package.** Use a fresh clone for each build, because the build changes files in it.

   ```powershell
   $env:UPDATER_KEYFILE = "C:\Keys\duplicati-fork.key"
   "## Added the onedriveshared destination" | Set-Content changelog-news.txt

   dotnet run -- build debug --version=2.4.2.10201 --targets win-x64-gui.zip `
     --git-stash-push=false --disable-docker-push=true `
     --disable-authenticode=true --disable-signcode=true --disable-notarize-signing=true `
     --disable-gpg-signing=true --disable-s3-upload=true --disable-github-upload=true `
     --disable-github-pr-merge=true --disable-update-server-reload=true `
     --disable-discourse-announce=true --disable-clean-source=true
   ```

   - Enter the password of the key when asked. If Docker is not running, answer `Y` to continue without it.
   - Use a higher version for each build. `2.4.2.10201` means version `2.4.2.102`, build `01` of this fork. A version that has a tag already is refused.

3. **Get the package** from `ReleaseBuilder\build-temp\packages`. Extract it and start `Duplicati.GUI.TrayIcon.exe`.

The package is not code signed, so Windows can show a warning. It does not accept the official Duplicati updates, so build a new package to get the latest fixes.

## Publish the Package

> **Check the license first.** The package has the modules from the [`proprietary`](./proprietary) folder (Office 365, Google Workspace and their license check). [Their license](./proprietary/LICENSE) does not allow publishing or distributing them, and needs a Duplicati subscription for use in production. Only publish the package with permission from Duplicati Inc., or after these modules are removed from the build. Everyone can download a release of a public repository.

With the [GitHub CLI](https://cli.github.com/), in the `ReleaseBuilder` folder after the build:

```powershell
gh auth login
gh release create v2.4.2.10201-onedriveshared (Get-Item build-temp\packages\*.zip).FullName `
  --repo sebacn/duplicati --target master --draft --prerelease `
  --title "2.4.2.10201 with onedriveshared" --notes "Unofficial build of a fork. Not code signed."
```

This creates a draft that only people with write access can see. Check it under **Releases** on GitHub, then choose **Edit** and **Publish release**.

Without the GitHub CLI, open **Releases**, choose **Draft a new release**, enter the tag, and drag the ZIP file into the page.

# Why Use Duplicati?

Keep your data safe, store it remotely, and back it up regularly! Many backup solutions fail to meet these essential requirements, but Duplicati excels at all three:

- **Keep your data safe:** Duplicati uses strong encryption to ensure your data remains private. With a secure password, your backup files are safer on a public web server than unencrypted files at home.
- **Store your backup remotely:** Protect your data from local disasters like fires by storing backups on remote servers. Duplicati supports incremental backups, making it efficient to use distant storage destinations.
- **Backup regularly:** Outdated backups are as good as no backups. Duplicati's built-in scheduler ensures your backups are always current. It also uses compression and incremental backups to save storage and bandwidth.

# Contributing

## Reporting Bugs

We use GitHub for bug tracking. Please search existing issues before creating a new one:
<https://github.com/duplicati/duplicati/issues>.

## Contributing Translations

Want to help translate Duplicati? Contributions are welcome on Transifex:
<https://explore.transifex.com/duplicati/duplicati/>.

## Contributing Code

Instructions for setting up your development environment and building Duplicati are available in the [documentation](https://docs.duplicati.com/installation-details/developer). Pull requests for bug fixes or improvements are highly appreciated.

Looking for something to work on? Check out [minor change issues](https://github.com/duplicati/duplicati/issues?q=is%3Aissue+is%3Aopen+label%3A%22minor+change%22) or [UI-related issues](https://github.com/duplicati/ngclient/issues). The web UI now lives in the separate [duplicati/ngclient](https://github.com/duplicati/ngclient) repository.
