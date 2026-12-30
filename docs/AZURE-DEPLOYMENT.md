# Deploy DocLens to Azure

This deployment creates a Linux App Service, an App Service plan, an Azure OpenAI
resource with chat and embedding deployments, an Azure AI Search Basic service,
and a user-assigned managed identity. The app uses managed identity rather than
Azure API keys. App Service Authentication requires Microsoft Entra sign-in and
allows only the user who runs the deployment by default.

**Important:** All authorized users share one document library and can remove
documents. This is a single-instance deployment, not a multi-user isolation or
high-availability design. Originals and catalog metadata are stored under
`/home/doclens/azure` on App Service's persistent storage; vectors are stored in
Azure AI Search. Back up both before deleting or replacing resources. Do not
scale out: the file catalog's lock only coordinates one application process.

The App Service plan and Search service incur ongoing charges, even when idle.
Model usage is billed separately. The template uses Global Standard model
deployments, so model inference can be processed outside the resource region.
Check your organization's data residency requirements and the
[Azure pricing calculator](https://azure.microsoft.com/pricing/calculator/)
before deploying.

## Prerequisites

- PowerShell 7, Azure CLI with Bicep support, and the .NET 10 SDK specified in
  `global.json`.
- An Azure subscription with quota in the chosen region for a Linux B1 App
  Service plan, Azure AI Search Basic, and the model deployments in
  `infra/main.bicep`. Availability and quota vary by subscription and region.
- Permission to create resources and role assignments in the resource group,
  register an application and federated credential in Microsoft Entra ID, and
  register Azure resource providers if needed.
- An interactive Entra user account. This user's object ID is the initial
  sign-in allowlist; service-principal sign-in cannot run the script.

## Deploy

From the repository root in PowerShell:

```powershell
az login --tenant "<tenant-id>"
az account set --subscription "<subscription-id>"
.\infra\deploy.ps1 -SubscriptionId "<subscription-id>" -TenantId "<tenant-id>" -Location "centralus"
```

The script validates the template before deploying, creates or reuses the
resource group and named Entra registration, configures authentication, publishes
the app, and prints its URL. The web app denies inbound traffic until its
authentication configuration has been saved and checked. It creates a federated
identity credential, so there is no client secret to copy or rotate. Role
assignments may take several minutes to propagate.

The defaults are resource group `rg-doclens`, region `centralus`, and App Service
SKU `B1`; use `-ResourceGroup`, `-Location`, and `-AppServiceSku` to override
them. Resource names are derived from the resource group ID. The model names,
versions, and capacity are defined in `infra/main.bicep`; choose versions and
SKUs available to your subscription and region. Rerunning the script reapplies
the infrastructure and redeploys the app. It temporarily denies web access while
authentication is checked; if a step fails, investigate and rerun it. An
existing registration with the same name but a different redirect URI is not
modified.

Open the printed HTTPS URL, sign in as the deploying user, upload a small
non-sensitive text file, and ask a question whose answer appears in it. Confirm
that a citation is returned. Restart the app and confirm that the document
remains in the library. A new role assignment can briefly cause 403 errors; if
they persist, check the identity's resource-scoped roles and model deployment
status.

## Access and operations

The App Service Authentication `allowedPrincipals.identities` list contains the
deploying user's Entra object ID. To authorize another user, update that list in
the App Service authentication settings and review the shared-library warning
above. The script resets this list to the deploying user when rerun. Protect the
App Service deployment endpoint and Azure management permissions separately.
For production, implement document-level authorization, backup and recovery,
monitoring, and an appropriate network architecture.

`Search Service Contributor` permits the app to create its search index, but can
also read search admin keys. For a tighter production role, provision the index
separately and remove that role from the runtime identity after confirming the
app's index lifecycle requirements.

To remove the deployment, delete the dedicated resource group in the Azure
portal after taking any necessary backups. This permanently deletes its
resources and stored data. The Entra app registration is a separate tenant
resource and must be removed separately. Deleting the resource group alone does
not remove it.

## Troubleshooting

- **App Service quota is zero:** request quota in the Azure portal's Quotas
  page, or choose another region with available quota and model support.
- **Model deployment fails:** check the model/version/SKU and remaining quota
  in the selected region. A successful template validation does not guarantee
  deployment capacity.
- **Sign-in fails:** check the app registration's redirect URI, tenant,
  federated identity credential, and App Service authentication configuration.
- **401/403 from Azure services:** check the user-assigned identity and its role
  assignments on both services, then allow time for propagation.
- **App stays inaccessible after a failed deployment:** the script deliberately
  leaves the site's default access restriction set to Deny until authentication
  is configured. Fix the failure and rerun; do not make it public manually.

Microsoft references: [App Service authentication](https://learn.microsoft.com/azure/app-service/configure-authentication-provider-aad),
[App Service managed identities](https://learn.microsoft.com/azure/app-service/overview-managed-identity),
and [Azure OpenAI deployment types](https://learn.microsoft.com/azure/ai-services/openai/how-to/deployment-types).
