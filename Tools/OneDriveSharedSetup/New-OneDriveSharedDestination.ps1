<#
.SYNOPSIS
    Sets up the access for the Duplicati destination "onedriveshared" and prints its connection string.

.DESCRIPTION
    Creates an app registration in Microsoft Entra that can only access one folder of a OneDrive for Business
    or SharePoint drive, creates a client secret for it, tests the access, and prints the target URL for Duplicati.

    Run it as an administrator, in Azure Cloud Shell or in PowerShell. You also need to be an owner of the folder,
    for example because it is in your own OneDrive. Use one app for each person or computer.

    With -AppFolder, the app uses its own folder Apps/<name of the app>, which OneDrive creates. The app then needs
    no access to another folder.

    If a step fails, an app registration that was created by this run is deleted again.

.PARAMETER FolderUrl
    The URL of the folder: the address in the browser when the folder is open, or a sharing link to it.
    With -AppFolder, the address of the OneDrive or library, or of any folder in it.

.PARAMETER AppFolder
    Uses the app folder of the app, and not the folder in FolderUrl. Requires -AppName or -ClientId.

.PARAMETER AppName
    The name of the new app registration. The default is made from the name of the folder.
    With -AppFolder, this is also the name of the folder.

.PARAMETER ClientId
    Uses this app registration and does not create one. It gets a new client secret, so this also renews an expired one.

.PARAMETER SecretMonths
    How many months the client secret is valid. The default is 12.

.PARAMETER BackupPath
    An optional path inside the folder for the backup. Duplicati creates it.

.PARAMETER TenantId
    The tenant to sign in to, if your account can access more than one.

.PARAMETER UseDeviceCode
    Signs in with a code in any browser. This is always used in Azure Cloud Shell.

.EXAMPLE
    ./New-OneDriveSharedDestination.ps1 -FolderUrl "https://contoso-my.sharepoint.com/personal/anna_contoso_com/Documents/Backup/Laptop"

.EXAMPLE
    ./New-OneDriveSharedDestination.ps1 -FolderUrl "https://..." -ClientId "11111111-2222-3333-4444-555555555555"

    Creates a new client secret for an app registration that exists.

.EXAMPLE
    ./New-OneDriveSharedDestination.ps1 -FolderUrl "https://contoso-my.sharepoint.com/my" -AppFolder -AppName "Backup Anna"

    Uses the folder Apps/Backup Anna in your OneDrive.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][string]$FolderUrl,
    [switch]$AppFolder,
    [string]$AppName,
    [string]$ClientId,
    [ValidateRange(1, 24)][int]$SecretMonths = 12,
    [string]$BackupPath = "",
    [string]$TenantId,
    [switch]$UseDeviceCode
)

$ErrorActionPreference = "Stop"

$graph = "https://graph.microsoft.com/v1.0"
$graphAppId = "00000003-0000-0000-c000-000000000000"
# The app folder needs no permission on a folder, so then the script only needs to read which drive it is
$permission = if ($AppFolder) { "Files.ReadWrite.AppFolder" } else { "Files.SelectedOperations.Selected" }
$scopes = @("Application.ReadWrite.All", "AppRoleAssignment.ReadWrite.All") + $(if ($AppFolder) { "Sites.Read.All" } else { "Sites.FullControl.All" })

function Invoke-Graph([string]$Method, [string]$Path, $Body) {
    $arguments = @{ Method = $Method; Uri = "$graph$Path"; OutputType = "PSObject" }
    if ($null -ne $Body) {
        $arguments.Body = ConvertTo-Json -InputObject $Body -Depth 8 -Compress
        $arguments.ContentType = "application/json"
    }
    Invoke-MgGraphRequest @arguments
}

# A new app is not known everywhere at once, so the steps that use it are tried again for a while
function Invoke-WithRetry([scriptblock]$Action, [string]$Waiting, [int]$Attempts = 12, [int]$Seconds = 10) {
    for ($i = 1; ; $i++) {
        try { return & $Action }
        catch {
            if ($i -ge $Attempts) { throw }
            Write-Host "  $Waiting ($i of $Attempts)"
            Start-Sleep -Seconds $Seconds
        }
    }
}

# Gives the path on the server for the address of a folder, or nothing for a sharing link
function Get-ServerPath([uri]$Url) {
    foreach ($pair in $Url.Query.TrimStart("?").Split("&")) {
        $name, $value = $pair.Split("=", 2)
        if ($value -and ($name -eq "id" -or $name -eq "RootFolder")) {
            $path = [uri]::UnescapeDataString($value.Replace("+", " "))
            if ($path.StartsWith("/")) { return $path.TrimEnd("/") }
        }
    }
    $path = [uri]::UnescapeDataString($Url.AbsolutePath).TrimEnd("/")
    if ($path -match "^/:\w:/" -or $path -match "/_layouts/" -or $path -match "\.aspx$" -or $path -eq "/my") { return $null }
    return $path
}

# Finds the folder in one of the drives by its path
function Find-InDrives($Drives, [uri]$Url, [string]$ServerPath) {
    foreach ($drive in $Drives) {
        if (-not $drive.webUrl) { continue }
        $driveUrl = [uri]$drive.webUrl
        $drivePath = [uri]::UnescapeDataString($driveUrl.AbsolutePath).TrimEnd("/")
        if ($driveUrl.Host -ne $Url.Host) { continue }
        if ($ServerPath -eq $drivePath) { return Invoke-Graph GET "/drives/$($drive.id)/root" }
        if ($ServerPath.StartsWith("$drivePath/", [StringComparison]::OrdinalIgnoreCase)) {
            $relative = $ServerPath.Substring($drivePath.Length + 1)
            $escaped = ($relative.Split("/") | ForEach-Object { [uri]::EscapeDataString($_) }) -join "/"
            return Invoke-Graph GET "/drives/$($drive.id)/root:/$escaped"
        }
    }
}

function Find-Folder([uri]$Url) {
    $serverPath = Get-ServerPath $Url
    if ($serverPath) {
        # Your own OneDrive
        $own = $null
        try { $own = Invoke-Graph GET '/me/drive?$select=id,webUrl' } catch { Write-Verbose "No OneDrive of your own: $_" }
        if ($own) {
            $item = Find-InDrives @($own) $Url $serverPath
            if ($item) { return $item }
        }

        # The OneDrive of someone else, or a SharePoint site
        $segments = $serverPath.Trim("/").Split("/")
        $site = "/sites/$($Url.Host)"
        if ($segments.Count -ge 2 -and $segments[0] -in "personal", "sites", "teams") {
            $site += ":/$($segments[0])/$([uri]::EscapeDataString($segments[1]))"
        }
        $siteId = (Invoke-Graph GET $site).id
        $drives = (Invoke-Graph GET ("/sites/$siteId/drives" + '?$select=id,webUrl')).value
        return Find-InDrives $drives $Url $serverPath
    }

    # A sharing link
    $token = [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes($Url.AbsoluteUri)).TrimEnd("=").Replace("/", "_").Replace("+", "-")
    return Invoke-Graph GET "/shares/u!$token/driveItem"
}

# Finds the drive that an address belongs to, also when the address is only the start page of a OneDrive
function Find-DriveId([uri]$Url) {
    if (-not (Get-ServerPath $Url)) {
        $path = [uri]::UnescapeDataString($Url.AbsolutePath).TrimEnd("/")
        if ($path -match "^/personal/([^/]+)") {
            $site = Invoke-Graph GET "/sites/$($Url.Host):/personal/$([uri]::EscapeDataString($Matches[1]))"
            return (Invoke-Graph GET "/sites/$($site.id)/drive").id
        }
        if ($path -eq "" -or $path -eq "/my" -or $path -match "^/_layouts/") {
            $own = Invoke-Graph GET '/me/drive?$select=id,webUrl'
            if (([uri]$own.webUrl).Host -ne $Url.Host) { throw "This address does not show which drive it is. Open a folder in it, and copy the address again." }
            return $own.id
        }
    }
    return (Find-Folder $Url).parentReference.driveId
}

$url = $null
if (-not [uri]::TryCreate($FolderUrl.Trim(), [UriKind]::Absolute, [ref]$url) -or $url.Scheme -ne "https" -or $url.Host -notlike "*.sharepoint.com") {
    throw "FolderUrl must be an https address on sharepoint.com. A personal OneDrive does not work with this destination."
}
if ($AppFolder -and -not $ClientId) {
    if (-not $AppName) { throw "-AppFolder needs -AppName, which is also the name of the folder." }
    if ($AppName -match '["*:<>?/\\|]') { throw 'The app name is also the name of the folder, so it cannot have any of these characters: " * : < > ? / \ |' }
}

Write-Host "1. Signing in"
if (-not (Get-Command Invoke-MgGraphRequest -ErrorAction SilentlyContinue)) {
    Write-Host "  Installing the PowerShell module Microsoft.Graph.Authentication for your account"
    Install-Module Microsoft.Graph.Authentication -Scope CurrentUser -Force -AllowClobber
}
$connect = @{ Scopes = $scopes; NoWelcome = $true; ContextScope = "Process" }
if ($TenantId) { $connect.TenantId = $TenantId }
if ($UseDeviceCode -or $env:ACC_CLOUD) { $connect.UseDeviceCode = $true }
Connect-MgGraph @connect
$tenant = (Get-MgContext).TenantId

$createdApp = $null
try {
    if ($AppFolder) {
        Write-Host "2. Finding the drive"
        $driveId = Find-DriveId $url
        if (-not $driveId) { throw "The drive was not found. Open a folder in it, and copy the address again." }
    }
    else {
        Write-Host "2. Finding the folder"
        $folder = Find-Folder $url
        if (-not $folder) { throw "The folder was not found. Open it in the browser and copy the address again." }
        if (-not $folder.folder) { throw "'$($folder.name)' is not a folder." }
        if ($folder.root -or -not $folder.parentReference.id) { throw "This is the root of the drive. Choose a folder in it, so the app does not get access to everything." }
        $driveId = $folder.parentReference.driveId
        $folderId = $folder.id
        Write-Host "  $($folder.webUrl)"
    }

    Write-Host "3. Preparing the app registration"
    $graphPrincipal = (Invoke-Graph GET ("/servicePrincipals?" + '$filter=' + "appId eq '$graphAppId'" + '&$select=id,appRoles')).value[0]
    $role = $graphPrincipal.appRoles | Where-Object { $_.value -eq $permission -and $_.allowedMemberTypes -contains "Application" }
    if (-not $role) { throw "The permission $permission is not available in this tenant." }

    if ($ClientId) {
        $app = (Invoke-Graph GET ("/applications?" + '$filter=' + "appId eq '$ClientId'")).value | Select-Object -First 1
        if (-not $app) { throw "There is no app registration with the client ID $ClientId." }
        $broader = @($app.requiredResourceAccess | ForEach-Object { $_.resourceAccess } | Where-Object { $_.type -eq "Role" -and $_.id -ne $role.id })
        if ($broader) { Write-Warning "The app has other application permissions too, which can give access to more than this folder." }
    }
    else {
        if (-not $AppName) { $AppName = "Duplicati backup - $($folder.name)" }
        $quoted = [uri]::EscapeDataString($AppName.Replace("'", "''"))
        if ((Invoke-Graph GET ("/applications?" + '$filter=' + "displayName eq '$quoted'")).value) {
            throw "There already is an app registration with the name '$AppName'. Use -AppName for another name, or -ClientId to use the existing one."
        }
        $app = Invoke-Graph POST "/applications" @{
            displayName            = $AppName
            signInAudience         = "AzureADMyOrg"
            requiredResourceAccess = @(@{ resourceAppId = $graphAppId; resourceAccess = @(@{ id = $role.id; type = "Role" }) })
        }
        $createdApp = $app
    }
    Write-Host "  $($app.displayName), client ID $($app.appId)"

    $principal = (Invoke-Graph GET ("/servicePrincipals?" + '$filter=' + "appId eq '$($app.appId)'")).value | Select-Object -First 1
    if (-not $principal) {
        $principal = Invoke-WithRetry { Invoke-Graph POST "/servicePrincipals" @{ appId = $app.appId } } "Waiting for the new app"
    }

    Write-Host "4. Granting admin consent for $permission"
    $assigned = Invoke-WithRetry { Invoke-Graph GET "/servicePrincipals/$($principal.id)/appRoleAssignments" } "Waiting for the new app"
    if (-not ($assigned.value | Where-Object { $_.appRoleId -eq $role.id -and $_.resourceId -eq $graphPrincipal.id })) {
        $null = Invoke-WithRetry {
            Invoke-Graph POST "/servicePrincipals/$($graphPrincipal.id)/appRoleAssignedTo" @{
                principalId = $principal.id; resourceId = $graphPrincipal.id; appRoleId = $role.id
            }
        } "Waiting for the new app"
    }

    if ($AppFolder) { Write-Host "5. Not needed: the app has access to its app folder" }
    else {
        Write-Host "5. Giving the app access to the folder"
        $existing = (Invoke-Graph GET "/drives/$driveId/items/$folderId/permissions").value |
            Where-Object { $_.grantedToV2.application.id -eq $app.appId -and $_.roles -contains "write" }
        if (-not $existing) {
            $null = Invoke-WithRetry {
                Invoke-Graph POST "/drives/$driveId/items/$folderId/permissions" @{
                    roles = @("write"); grantedToV2 = @{ application = @{ id = $app.appId } }
                }
            } "Waiting for the access" 6
        }
    }

    Write-Host "6. Creating a client secret"
    $expires = [DateTime]::UtcNow.AddMonths($SecretMonths)
    $secret = Invoke-WithRetry {
        Invoke-Graph POST "/applications/$($app.id)/addPassword" @{
            passwordCredential = @{ displayName = "Duplicati"; endDateTime = $expires.ToString("yyyy-MM-ddTHH:mm:ssZ") }
        }
    } "Waiting for the new app"

    Write-Host "7. Testing the access as the app"
    $result = Invoke-WithRetry {
        $token = Invoke-RestMethod -Method Post -Uri "https://login.microsoftonline.com/$tenant/oauth2/v2.0/token" -Body @{
            grant_type = "client_credentials"; client_id = $app.appId; client_secret = $secret.secretText
            scope      = "https://graph.microsoft.com/.default"
        }
        $test = if ($AppFolder) { "special/approot" } else { "items/$folderId/children" }
        Invoke-RestMethod -Uri "$graph/drives/$driveId/$test" -Headers @{ Authorization = "Bearer $($token.access_token)" }
    } "Waiting until the access works, which can take some minutes" 30
    if ($AppFolder) { Write-Host "  $($result.webUrl)" }
}
catch {
    if ($createdApp) {
        Write-Host "Something failed, so the new app registration is deleted again"
        try { $null = Invoke-Graph DELETE "/applications/$($createdApp.id)" }
        catch { Write-Warning "It could not be deleted. Delete '$($createdApp.displayName)' in Microsoft Entra." }
    }
    throw
}
finally {
    $null = Disconnect-MgGraph -ErrorAction SilentlyContinue
}

$values = [ordered]@{
    "tenant-id" = $tenant; "client-id" = $app.appId; "client-secret" = $secret.secretText
    "drive-id"  = $driveId
}
if (-not $AppFolder) { $values["folder-id"] = $folderId }
$query = ($values.GetEnumerator() | ForEach-Object { "$($_.Key)=$([uri]::EscapeDataString($_.Value))" }) -join "&"
$path = ($BackupPath.Trim("/", "\").Split([char[]]"/\") | ForEach-Object { [uri]::EscapeDataString($_) }) -join "/"

Write-Host ""
Write-Host "Done. The client secret is valid until $($expires.ToString('yyyy-MM-dd'))."
Write-Host "In Duplicati, open the destination step of a backup, select 'Set target URL', and paste this line."
Write-Host "It contains the client secret, so treat it as a password. It is not shown again."
Write-Host ""
"onedriveshared://${path}?$query"
