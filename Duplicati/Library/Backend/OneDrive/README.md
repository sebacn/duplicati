# Microsoft OneDrive Shared Folder (`onedriveshared`)

Stores backups in a folder of a OneDrive for Business or SharePoint drive: a **shared folder** that you choose, or the **app folder** that OneDrive makes for the app. Duplicati signs in as an app registration in Microsoft Entra, which cannot read your other files. The computer that makes the backup needs no Microsoft account, AuthID or OAuth server.

Use it when one person or organization owns the storage and gives other people a backup folder each. To back up to your own OneDrive, use the normal OneDrive destination (`onedrivev2`).

It does not work with a personal OneDrive, because app registrations cannot sign in to one by themselves.

## Choose a setup

| | Shared folder | App folder |
|---|---|---|
| Where the backups are | Any folder that you choose | `Apps/<name of the app>`, made by OneDrive |
| Application permission | `Files.SelectedOperations.Selected` | `Files.ReadWrite.AppFolder` |
| Give access to the folder | Yes, once for each folder | Not needed |
| `folder-id` | Required | Leave it out |
| What the app can reach | Only this folder | Its own app folder, in **every** OneDrive and SharePoint library of the organization |
| Free space in Duplicati | Not reported | Reported |
| Set it up by hand | [Shared folder](#set-up-a-shared-folder-by-hand) | [App folder](#set-up-the-app-folder-by-hand) |

Use a **shared folder** if you are not sure. Its access is limited to one folder, and Microsoft recommends app folders for settings and temporary files, not for large files.

In both setups, make one app registration for each person or computer, so that each one can only reach its own backups. Do not give one app both permissions unless it needs both.

## Parameters

```
onedriveshared://<path>?tenant-id=<tenant>&client-id=<client>&client-secret=<secret>&drive-id=<drive>&folder-id=<folder>
```

The first four options are required. Without `folder-id`, the app folder is used. The options can be in the URL, or given as options such as `--tenant-id=<tenant>`.

| Option | Value | Where to find it |
|---|---|---|
| `tenant-id` | Directory (tenant) ID, or a verified domain | Entra: overview of the app registration |
| `client-id` | Application (client) ID | Entra: overview of the app registration |
| `client-secret` | **Value** of a client secret, not the Secret ID | Entra: Certificates & secrets. Only shown once, when it is created |
| `drive-id` | ID of the drive that has the folder | Graph: `parentReference.driveId` of the folder, or `id` of the drive |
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

For the app folder, add `-AppFolder` and a name, which is also the name of the folder. The address can then be of any folder in the OneDrive:

```powershell
./setup.ps1 -FolderUrl "<address of the OneDrive>" -AppFolder -AppName "Backup Anna"
```

To renew a client secret, run the script again with `-ClientId <client-id>`, and paste the new line in the backup. If you used `-BackupPath`, give the same path again. Other options are described in the script.

## Set up a shared folder by hand

The app gets access to one folder that you choose.

### Shared folder, step 1: create the folder

Create the folder in OneDrive, such as `Backup/Anna`. Do not use the root of the drive, because the app would then get access to everything in it.

### Shared folder, step 2: register the app

In the [Microsoft Entra admin center](https://entra.microsoft.com), as an administrator who can grant admin consent:

1. Open **App registrations** and select **New registration**. Enter a name, choose accounts in this organization only, and leave the redirect URI empty.
2. From **Overview**, copy the **Application (client) ID** and the **Directory (tenant) ID**.
3. Under **API permissions**, select **Add a permission**, **Microsoft Graph**, **Application permissions**, and add `Files.SelectedOperations.Selected`. A delegated permission does not work.
4. Select **Grant admin consent**, and check that the status of the permission is **Granted**.
5. Under **Certificates & secrets**, create a client secret. Copy its **Value** now, because it is only shown once. Also note when it expires.

Do not add permissions such as `Files.ReadWrite.All`. They give the app access to every drive in the organization.

At this point, the app has no access to any folder yet.

### Shared folder, step 3: find the drive and the folder

Open [Graph Explorer](https://developer.microsoft.com/graph/graph-explorer) and sign in as the owner of the OneDrive. Run this with the path of your folder:

```
GET https://graph.microsoft.com/v1.0/me/drive/root:/Backup/Anna
```

From the response, copy:

- `id`, which is the `folder-id`
- `parentReference.driveId`, which is the `drive-id`

If the request is refused, open **Modify permissions** in Graph Explorer and consent to `Files.Read`.

### Shared folder, step 4: give the app access to the folder

In Graph Explorer, still as the owner, choose **POST** and use the IDs from the steps before:

```
POST https://graph.microsoft.com/v1.0/drives/<drive-id>/items/<folder-id>/permissions
```

Request body:

```json
{
  "grantedToV2": { "application": { "id": "<client-id>" } },
  "roles": ["write"]
}
```

The response must be `201 Created`. The `write` role is needed to make backups and to delete old versions.

If the request is refused, consent to `Files.ReadWrite` under **Modify permissions**. If that is not enough, consent to `Sites.FullControl.All`, which needs an administrator. These permissions are for you in Graph Explorer, and not for the backup app.

After this, the folder has permissions of its own, so later changes to the permissions of the folder above it do not apply to it. To remove the access of the app, delete this permission or the app registration.

### Shared folder, step 5: connect Duplicati

Fill in the values. `laptop` is an optional path inside the folder:

```
onedriveshared://laptop?tenant-id=<tenant-id>&client-id=<client-id>&client-secret=<encoded-secret>&drive-id=<drive-id>&folder-id=<folder-id>
```

The client secret must be URL encoded. This asks for it in PowerShell and prints the encoded value:

```powershell
[uri]::EscapeDataString((Read-Host "Client secret"))
```

In Duplicati, open the destination step of a backup, select **Set target URL**, paste the URL, and select **Override target URL**. Then select **Test now**. The URL contains the client secret, so treat it as a password.

New access can take some minutes to work. If the test fails with `403` or `404`, wait and try again.

## Set up the app folder by hand

The app uses a folder of its own, `Apps/<name of the app>`. You do not create this folder or give access to it.

### App folder, step 1: register the app

The name of the app is also the name of the folder, so choose it with care. Do not use any of these characters: `" * : < > ? / \ |`

In the [Microsoft Entra admin center](https://entra.microsoft.com), as an administrator who can grant admin consent:

1. Open **App registrations** and select **New registration**. Enter a name, choose accounts in this organization only, and leave the redirect URI empty.
2. From **Overview**, copy the **Application (client) ID** and the **Directory (tenant) ID**.
3. Under **API permissions**, select **Add a permission**, **Microsoft Graph**, **Application permissions**, and add `Files.ReadWrite.AppFolder`. A delegated permission does not work.
4. Select **Grant admin consent**, and check that the status of the permission is **Granted**.
5. Under **Certificates & secrets**, create a client secret. Copy its **Value** now, because it is only shown once. Also note when it expires.

Do not add permissions such as `Files.ReadWrite.All`. They give the app access to every drive in the organization.

### App folder, step 2: find the drive

Open [Graph Explorer](https://developer.microsoft.com/graph/graph-explorer) and sign in as the owner of the OneDrive:

```
GET https://graph.microsoft.com/v1.0/me/drive?$select=id,webUrl
```

From the response, copy `id`, which is the `drive-id`. Check in `webUrl` that it is the right OneDrive. If the request is refused, open **Modify permissions** and consent to `Files.Read`.

### App folder, step 3: connect Duplicati

Fill in the values, **without** `folder-id`. `laptop` is an optional path inside the app folder:

```
onedriveshared://laptop?tenant-id=<tenant-id>&client-id=<client-id>&client-secret=<encoded-secret>&drive-id=<drive-id>
```

The client secret must be URL encoded. This asks for it in PowerShell and prints the encoded value:

```powershell
[uri]::EscapeDataString((Read-Host "Client secret"))
```

In Duplicati, open the destination step of a backup, select **Set target URL**, paste the URL, and select **Override target URL**. Then select **Test now**. The URL contains the client secret, so treat it as a password.

OneDrive creates the folder `Apps/<name of the app>` when Duplicati uses it for the first time. New permissions can take some minutes to work. If the test fails, wait and try again.

## Example

```
Duplicati.CommandLine backup "onedriveshared://laptop" "C:\Users\Anna\Documents" --tenant-id=<tenant> --client-id=<client> --client-secret=<secret> --drive-id=<drive> --folder-id=<folder> --passphrase=<passphrase>
```

This is for a shared folder. For the app folder, leave out `--folder-id`.

In the web interface, select **Set target URL** in the destination step and paste the URL. It fills in the path and the other values. The interface can show the type as `onedriveshared` and "Unknown destination type", which does not affect the backup.

## Good to know

- **The client secret gives access to all backups in the folder**, including deleting them. Do not use one app for several people.
- **Client secrets expire.** Backups fail from that day, so create a new secret and update the backup job before then.
- **Free space is not reported for a shared folder**, because the app cannot read the quota of the drive. Set `--quota-size=200GB` on the backup job to get a warning when the backup comes close to a size that you choose. With the app folder, Duplicati can read the free space of the drive, and warns when it is less than 10% of the size of the backup. Change this with `--quota-warning-threshold`.
- A shared folder can be renamed or moved in the same drive, because it is found by its ID.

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
