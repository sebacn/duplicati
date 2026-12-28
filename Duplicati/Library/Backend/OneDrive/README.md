# Microsoft OneDrive Shared Folder (`onedriveshared`)

Stores backups in **one folder** of a OneDrive for Business or SharePoint drive. Duplicati signs in as an app registration in Microsoft Entra, and that app only gets access to this folder. The computer that makes the backup needs no Microsoft account, AuthID or OAuth server.

Use it when one person or organization owns the storage and gives other people a backup folder each. To back up to your own OneDrive, use the normal OneDrive destination (`onedrivev2`).

It does not work with a personal OneDrive, because app registrations cannot sign in to one by themselves.

## Parameters

```
onedriveshared://<path>?tenant-id=<tenant>&client-id=<client>&client-secret=<secret>&drive-id=<drive>&folder-id=<folder>
```

The first four options are required. Without `folder-id`, the [app folder](#use-the-app-folder) is used. The options can be in the URL, or given as options such as `--tenant-id=<tenant>`.

| Option | Value | Where to find it |
|---|---|---|
| `tenant-id` | Directory (tenant) ID, or a verified domain | Entra: overview of the app registration |
| `client-id` | Application (client) ID | Entra: overview of the app registration |
| `client-secret` | **Value** of a client secret, not the Secret ID | Entra: Certificates & secrets. Only shown once, when it is created |
| `drive-id` | ID of the drive that has the folder | Graph: `parentReference.driveId` of the folder |
| `folder-id` | Item ID of the shared folder. Leave it out to use the app folder | Graph: `id` of the folder |

`<path>` is optional. It is a path **inside** the shared folder or app folder, and Duplicati creates it if it does not exist. Use a different path for each backup job.

Values in the URL must be URL encoded. This matters most for the client secret, so it is easier to give it as an option.

## Quick setup with a script

[`New-OneDriveSharedDestination.ps1`](../../../../Tools/OneDriveSharedSetup/New-OneDriveSharedDestination.ps1) does the whole setup from the address of a folder, and prints the target URL for Duplicati. Run it once for each person or computer.

You need to be an administrator who can grant admin consent for Microsoft Graph application permissions, such as a Privileged Role Administrator or Global Administrator, and an owner of the folder.

1. Create the folder in OneDrive, open it in the browser, and copy the address.
2. Open [Azure Cloud Shell](https://shell.azure.com) and choose PowerShell, or use PowerShell on your computer.
3. Download the script and run it:

   ```powershell
   Invoke-WebRequest https://raw.githubusercontent.com/sebacn/duplicati/master/Tools/OneDriveSharedSetup/New-OneDriveSharedDestination.ps1 -OutFile setup.ps1
   ./setup.ps1 -FolderUrl "<address of the folder>"
   ```

4. Sign in, and accept the permissions that the script asks for. They are for you as the administrator, and not for the backup app.
5. Copy the line that starts with `onedriveshared://`.
6. In Duplicati, open the destination step of a backup, select **Set target URL**, paste the line, and select **Override target URL**. Then select **Test now**.

The line contains the client secret, so treat it as a password.

To renew a client secret, run the script again with `-ClientId <client-id>`, and paste the new line in the backup. If you used `-BackupPath`, give the same path again. Other options are described in the script.

## Use the app folder

Every app registration can have a folder of its own, `Apps/<name of the app>`, which OneDrive creates when it is first used. This needs no access to another folder, and no `folder-id`.

- Give the app the **application** permission `Files.ReadWrite.AppFolder`, grant admin consent, and leave out `folder-id`.
- With the script, add `-AppFolder` and a name. The name of the app is also the name of the folder:

  ```powershell
  ./setup.ps1 -FolderUrl "<address of the OneDrive>" -AppFolder -AppName "Backup Anna"
  ```

Compared with a shared folder:

- Duplicati can read how much space is free in the drive, and warn when it is low.
- You cannot choose where the folder is.
- The app can use its own app folder in **every** OneDrive and SharePoint library of the organization, and not only in this one. It cannot read other files there.
- Microsoft recommends app folders for settings and temporary files, and not for large files. Use a shared folder if you are not sure.
- Do not give one app both permissions unless it needs both.

## Set up the access by hand

Do this once for each person or computer. With an app registration of its own, each one can only reach its own folder.

### 1. Register the app

In the [Microsoft Entra admin center](https://entra.microsoft.com), as an administrator:

1. Create an app registration for accounts in this organization only. It needs no redirect URI.
2. Under **API permissions**, add the Microsoft Graph **application** permission `Files.SelectedOperations.Selected`. A delegated permission does not work.
3. Select **Grant admin consent**.
4. Under **Certificates & secrets**, create a client secret and copy its value.

Do not add permissions such as `Files.ReadWrite.All`. They give the app access to every drive in the organization.

### 2. Find the drive and the folder

In [Graph Explorer](https://developer.microsoft.com/graph/graph-explorer), signed in as the owner of the OneDrive:

```
GET https://graph.microsoft.com/v1.0/me/drive/root:/Backup/Anna
```

Use `id` as `folder-id`, and `parentReference.driveId` as `drive-id`.

### 3. Give the app access to the folder

```
POST https://graph.microsoft.com/v1.0/drives/<drive-id>/items/<folder-id>/permissions

{
  "grantedToV2": { "application": { "id": "<client-id>" } },
  "roles": ["write"]
}
```

The `write` role is needed to make backups and to delete old versions. To remove the access, delete this permission or the app registration.

## Example

```
Duplicati.CommandLine backup "onedriveshared://laptop" "C:\Users\Anna\Documents" --tenant-id=<tenant> --client-id=<client> --client-secret=<secret> --drive-id=<drive> --folder-id=<folder> --passphrase=<passphrase>
```

In the web interface, select **Set target URL** in the destination step and paste the URL. It fills in the path and the other values. The interface can show the type as `onedriveshared` and "Unknown destination type", which does not affect the backup.

## Build a Windows package

The official Duplicati packages do not have this destination. To build a package of this fork:

1. Open **Actions**, then **Build Windows package**, and choose **Run workflow**.
2. Enter a version, such as `2.4.2.10201`. Use a higher last number for each build. A version that has a tag already is refused.
3. When the run is done, download the ZIP file from **Artifacts** at the bottom of the page of the run. It is kept for 30 days.

The package is portable: extract it and start `Duplicati.GUI.TrayIcon.exe`. It is not code signed, so Windows can show a warning. It does not accept updates, so build a new package to get the latest fixes. The modules in the `proprietary` folder (Office 365 and Google Workspace) are left out, because their license does not allow passing them on.

## Good to know

- **The client secret gives access to all backups in the folder**, including deleting them. Do not use one app for several people.
- **Client secrets expire.** Backups fail from that day, so create a new secret and update the backup job before then.
- **Free space is not reported for a shared folder**, because the app cannot read the quota of the drive. Set `--quota-size=200GB` on the backup job to get a warning when the backup comes close to a size that you choose. With the app folder, Duplicati can read the free space of the drive, and warns when it is less than 10% of the size of the backup. Change this with `--quota-warning-threshold`.
- The folder can be renamed or moved in the same drive, because it is found by its ID.

## Problems

| Message | Likely cause |
|---|---|
| `The option --... is required` | One of the required options is missing |
| `The app registration has no access to an app folder` | `folder-id` is missing, or the app does not have the permission `Files.ReadWrite.AppFolder` |
| `AADSTS7000215` | Wrong client secret. Check that it is the value and not the Secret ID |
| `AADSTS7000222` | The client secret has expired |
| `AADSTS700016` | Wrong client ID or tenant ID |
| `401 Unauthorized` | The permission is delegated and not application, or has no admin consent |
| `403 Forbidden` or `404 Not Found` | The app has no access to the folder, or the drive ID or folder ID is wrong |
