# Microsoft OneDrive Shared Folder (`onedriveshared`)

Stores backups in **one folder** of a OneDrive for Business or SharePoint drive. Duplicati signs in as an app registration in Microsoft Entra, and that app only gets access to this folder. The computer that makes the backup needs no Microsoft account, AuthID or OAuth server.

Use it when one person or organization owns the storage and gives other people a backup folder each. To back up to your own OneDrive, use the normal OneDrive destination (`onedrivev2`).

It does not work with a personal OneDrive, because app registrations cannot sign in to one by themselves.

## Parameters

```
onedriveshared://<path>?tenant-id=<tenant>&client-id=<client>&client-secret=<secret>&drive-id=<drive>&folder-id=<folder>
```

All five options are required. They can be in the URL, or given as options such as `--tenant-id=<tenant>`.

| Option | Value | Where to find it |
|---|---|---|
| `tenant-id` | Directory (tenant) ID, or a verified domain | Entra: overview of the app registration |
| `client-id` | Application (client) ID | Entra: overview of the app registration |
| `client-secret` | **Value** of a client secret, not the Secret ID | Entra: Certificates & secrets. Only shown once, when it is created |
| `drive-id` | ID of the drive that has the folder | Graph: `parentReference.driveId` of the folder |
| `folder-id` | Item ID of the shared folder | Graph: `id` of the folder |

`<path>` is optional. It is a path **inside** the shared folder, and Duplicati creates it if it does not exist. Use a different path for each backup job.

Values in the URL must be URL encoded. This matters most for the client secret, so it is easier to give it as an option.

## Set up the access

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

In the web interface, choose **Microsoft OneDrive Shared Folder**. If it shows no fields for the five values, add them as advanced options.

## Good to know

- **The client secret gives access to all backups in the folder**, including deleting them. Do not use one app for several people.
- **Client secrets expire.** Backups fail from that day, so create a new secret and update the backup job before then.
- **Free space is not reported**, because the app cannot read the quota of the drive. Set `--quota-size=200GB` on the backup job to get a warning when the backup comes close to a size that you choose.
- The folder can be renamed or moved in the same drive, because it is found by its ID.

## Problems

| Message | Likely cause |
|---|---|
| `The option --... is required` | One of the five options is missing |
| `AADSTS7000215` | Wrong client secret. Check that it is the value and not the Secret ID |
| `AADSTS7000222` | The client secret has expired |
| `AADSTS700016` | Wrong client ID or tenant ID |
| `401 Unauthorized` | The permission is delegated and not application, or has no admin consent |
| `403 Forbidden` or `404 Not Found` | The app has no access to the folder, or the drive ID or folder ID is wrong |
