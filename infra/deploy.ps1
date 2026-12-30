[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $SubscriptionId,
    [Parameter(Mandatory)] [string] $TenantId,
    [string] $ResourceGroup = 'rg-doclens',
    [string] $Location = 'centralus',
    [string] $AppServiceSku = 'B1'
)

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$artifacts = Join-Path $root 'artifacts\azure-deploy'
New-Item -ItemType Directory -Force -Path $artifacts | Out-Null

function Invoke-Az {
    $result = & az @args
    if ($LASTEXITCODE -ne 0) { throw "Azure CLI failed: az $($args -join ' ')" }
    return $result
}

function Write-JsonFile($value, $name) {
    $path = Join-Path $artifacts $name
    $value | ConvertTo-Json -Depth 30 | Set-Content -Path $path -Encoding utf8NoBOM
    return $path
}

$account = Invoke-Az account show --subscription $SubscriptionId -o json | ConvertFrom-Json
if ($account.tenantId -ne $TenantId) { throw 'The subscription tenant does not match TenantId.' }
$current = Invoke-Az account show -o json | ConvertFrom-Json
if ($current.id -ne $SubscriptionId -or $current.tenantId -ne $TenantId) {
    throw 'Set the Azure CLI default subscription to the requested subscription before deploying.'
}
$user = Invoke-Az ad signed-in-user show -o json | ConvertFrom-Json
if (-not $user.id) { throw 'Sign in as the user who should be allowed to access DocLens.' }

$groupExists = Invoke-Az group exists --subscription $SubscriptionId --name $ResourceGroup -o tsv
if ($groupExists -ne 'true') {
    Invoke-Az group create --subscription $SubscriptionId --name $ResourceGroup --location $Location -o none
}
Invoke-Az deployment group validate --subscription $SubscriptionId --resource-group $ResourceGroup `
    --template-file (Join-Path $PSScriptRoot 'main.bicep') `
    --parameters "location=$Location" "appServiceSku=$AppServiceSku" -o none
$outputs = Invoke-Az deployment group create --subscription $SubscriptionId --resource-group $ResourceGroup `
    --name doclens-infrastructure --template-file (Join-Path $PSScriptRoot 'main.bicep') `
    --parameters "location=$Location" "appServiceSku=$AppServiceSku" --query properties.outputs -o json | ConvertFrom-Json
$web = $outputs.webName.value
$hostName = $outputs.webHost.value
$identityId = $outputs.identityPrincipalId.value
$redirect = "https://$hostName/.auth/login/aad/callback"

$appName = "$web-signin"
$apps = @(Invoke-Az ad app list --display-name $appName -o json | ConvertFrom-Json)
$apps = @($apps | Where-Object { $_.displayName -eq $appName })
if ($apps.Count -gt 1) { throw "Multiple app registrations named $appName exist; resolve the ambiguity before retrying." }
if ($apps.Count -eq 0) {
    $app = Invoke-Az ad app create --display-name $appName --sign-in-audience AzureADMyOrg `
        --web-redirect-uris $redirect -o json | ConvertFrom-Json
} else {
    $app = $apps[0]
    if ($redirect -notin $app.web.redirectUris) {
        throw "Existing registration $appName does not contain the expected redirect URI; refusing to modify it."
    }
}

Invoke-Az ad app update --id $app.appId --enable-id-token-issuance true -o none
$servicePrincipals = @(Invoke-Az ad sp list --filter "appId eq '$($app.appId)'" -o json | ConvertFrom-Json)
if ($servicePrincipals.Count -eq 0) {
    Invoke-Az ad sp create --id $app.appId -o none
} elseif ($servicePrincipals.Count -ne 1) {
    throw 'Multiple service principals exist for the app registration.'
}

$fic = @{
    name = 'doclens-app-service'
    issuer = "https://login.microsoftonline.com/$TenantId/v2.0"
    subject = $identityId
    audiences = @('api://AzureADTokenExchange')
}
$existing = Invoke-Az rest --method get --url "https://graph.microsoft.com/v1.0/applications/$($app.id)/federatedIdentityCredentials" -o json | ConvertFrom-Json
$matching = @($existing.value | Where-Object { $_.name -eq $fic.name })
if ($matching.Count -eq 0) {
    $ficFile = Write-JsonFile $fic 'federated-identity.json'
    Invoke-Az rest --method post --url "https://graph.microsoft.com/v1.0/applications/$($app.id)/federatedIdentityCredentials" `
        --headers 'Content-Type=application/json' --body "@$ficFile" -o none
} elseif ($matching.Count -ne 1 -or $matching[0].subject -ne $identityId -or $matching[0].issuer -ne $fic.issuer -or
    $fic.audiences[0] -notin $matching[0].audiences) {
    throw 'The existing federated credential does not match this deployment.'
}

$siteId = Invoke-Az webapp show --subscription $SubscriptionId --resource-group $ResourceGroup --name $web --query id -o tsv
$auth = @{
    properties = @{
        platform = @{ enabled = $true }
        globalValidation = @{
            requireAuthentication = $true
            unauthenticatedClientAction = 'RedirectToLoginPage'
            redirectToProvider = 'azureActiveDirectory'
        }
        identityProviders = @{
            azureActiveDirectory = @{
                enabled = $true
                registration = @{
                    clientId = $app.appId
                    clientSecretSettingName = 'OVERRIDE_USE_MI_FIC_ASSERTION_CLIENTID'
                    openIdIssuer = "https://login.microsoftonline.com/$TenantId/v2.0"
                }
                validation = @{
                    defaultAuthorizationPolicy = @{ allowedPrincipals = @{ identities = @($user.id) } }
                }
            }
        }
        httpSettings = @{ requireHttps = $true }
    }
}
$authFile = Write-JsonFile $auth 'auth-settings.json'
Invoke-Az rest --method put --url "https://management.azure.com${siteId}/config/authsettingsV2?api-version=2023-12-01" `
    --headers 'Content-Type=application/json' --body "@$authFile" -o none
$savedAuth = Invoke-Az rest --method get --url "https://management.azure.com${siteId}/config/authsettingsV2?api-version=2023-12-01" -o json | ConvertFrom-Json
if (-not $savedAuth.properties.platform.enabled -or -not $savedAuth.properties.globalValidation.requireAuthentication -or
    $savedAuth.properties.globalValidation.unauthenticatedClientAction -ne 'RedirectToLoginPage' -or
    -not $savedAuth.properties.identityProviders.azureActiveDirectory.enabled -or
    $savedAuth.properties.identityProviders.azureActiveDirectory.registration.clientId -ne $app.appId -or
    $savedAuth.properties.identityProviders.azureActiveDirectory.registration.openIdIssuer -ne $fic.issuer -or
    $savedAuth.properties.identityProviders.azureActiveDirectory.registration.clientSecretSettingName -ne 'OVERRIDE_USE_MI_FIC_ASSERTION_CLIENTID' -or
    $user.id -notin $savedAuth.properties.identityProviders.azureActiveDirectory.validation.defaultAuthorizationPolicy.allowedPrincipals.identities) {
    throw 'Authentication verification failed. Public access remains blocked.'
}

$publish = Join-Path $artifacts 'publish'
if (Test-Path $publish) { Remove-Item -LiteralPath $publish -Recurse -Force }
& dotnet publish (Join-Path $root 'src\DocLens.Web\DocLens.Web.csproj') -c Release -o $publish
if ($LASTEXITCODE -ne 0) { throw 'dotnet publish failed. Public access remains blocked.' }
$zip = Join-Path $artifacts 'doclens.zip'
Compress-Archive -Path (Join-Path $publish '*') -DestinationPath $zip -Force
Invoke-Az webapp deploy --subscription $SubscriptionId --resource-group $ResourceGroup --name $web `
    --src-path $zip --type zip -o none
Invoke-Az webapp config access-restriction set --subscription $SubscriptionId --resource-group $ResourceGroup `
    --name $web --default-action Allow -o none
Write-Host "DocLens: https://$hostName"
Write-Host "Allowed user object ID: $($user.id)"
Write-Host "App registration: $($app.appId)"
