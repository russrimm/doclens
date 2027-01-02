# DocLens

AI-powered document analyzer with retrieval-augmented generation (RAG) in C#. Upload PDF, TXT, or Markdown files, ask natural-language questions, and get streamed answers grounded in the document content, with citations that point to the file and page or section.

One setting, `AiProvider`, switches between:

- **Azure Entra Keyless**: Azure OpenAI for chat and embeddings plus Azure AI Search as the vector store, authenticated with `DefaultAzureCredential` (Azure CLI sign-in locally, managed identity in Azure). No API keys anywhere.
- **Ollama**: a fully offline, free local setup using Ollama for chat and embeddings plus a local SQLite (sqlite-vec) or in-memory vector store.

## Screenshots

Both screenshots show the DocLens workspace before any documents are uploaded.

### Local Ollama

![DocLens in Ollama mode with the document upload area and library on the left, the question and answer pane on the right, and the Ollama badge in the header](docs/images/doclens-ollama.png)

*Local Ollama mode: upload documents in the sidebar and ask questions in the chat pane.*

### Azure Entra Keyless

![DocLens in Azure mode with the Azure Entra Keyless badge in the header](docs/images/doclens-azure.png)

*Azure Entra Keyless mode: the same workspace, configured to use Azure OpenAI and Azure AI Search through Microsoft Entra ID without API keys.*

## Architecture

```text
Ingestion:  Upload -> Extract text (keep page/heading) -> Chunk (500 tokens, 80 overlap)
            -> Embed chunks -> Store vectors

Question:   User question -> Embed query -> Vector search (top 5)
            -> Grounded prompt with numbered sources -> Stream answer with citations
```

| Project | Responsibility |
| --- | --- |
| `src/DocLens.Core` | Models (`DocumentInfo`, `ExtractedSection`, `DocumentChunk`, `ChunkRecord`, `Citation`), abstractions (`ITextExtractor`, `IChunker`, `IChunkStore`, `IDocumentCatalog`, `IDocumentService`, `IRagService`), strongly typed options, and the runtime vector schema `ChunkSchema`. |
| `src/DocLens.Ingestion` | PDF extraction with PdfPig (page by page), plain-text and Markdown extraction (Markdown split by heading path), and the token/paragraph-aware overlapping chunker using the bundled o200k_base tokenizer. |
| `src/DocLens.Rag` | Backend-neutral chunk store adapter, file catalog for originals, ingestion service (hash-based duplicate detection, batched embeddings, rollback on failure, delete, clear, reindex), grounded prompt builder, and the streaming RAG service. |
| `src/DocLens.Providers` | `AddDocLens` registers either the Azure (Entra keyless) or Ollama backend from configuration. |
| `src/DocLens.Web` | ASP.NET Core 10 Blazor Interactive Server UI: upload, document library with chunk counts, selection filter, remove/clear/reindex, streaming chat with Stop, collapsible sources per answer, and a header badge showing the active provider. |
| `tests/DocLens.Tests` | xUnit tests for chunking, extraction, prompts and citations, the end-to-end RAG pipeline with fake models and the real in-memory vector store, and DI smoke tests for both providers. |

Dependencies point inward: Web references the other projects; Ingestion, Rag, and Providers reference Core. Original files and `catalog.json` live under `App_Data/<provider>/`, separate from the vector index, so documents can be listed, deleted, and reindexed.

### Ingestion details

- Accepts `.pdf`, `.txt`, `.md`, and `.markdown` up to 20 MB (configurable). PDFs must have the `%PDF-` signature. Text files must be valid UTF-8 (with or without a BOM), or UTF-16/UTF-32 with a BOM (little- or big-endian). Unmarked text is interpreted as UTF-8; other encodings are not detected and can be misinterpreted if their bytes are also valid UTF-8. Convert them to UTF-8 using the correct source encoding before uploading. Malformed input is rejected rather than decoded with replacement characters.
- PDFs are extracted page by page, and chunks never cross a page boundary, so every citation names one exact page. A PDF with no usable text is reported as needing OCR.
- Markdown is split by heading, and the heading path (for example `Guide > Install`) is kept as the section. Plain text has no pages, so its page number is null.
- Chunks hold up to 500 tokens with 80 tokens of overlap, preferring paragraph boundaries, then sentences. A sentence longer than a chunk is split on token boundaries.
- Each file's SHA-256 hash detects duplicate uploads. If embedding fails partway, that document's partial chunks are deleted.
- The embedding model and dimensions are recorded with each index. If the configuration no longer matches, indexing and search stop with a message to use **Reindex**, which rebuilds the index from the saved originals.

### Retrieval and prompting

- The question is embedded with the same model used for the chunks, and the top 5 chunks are retrieved. An optional document filter is applied inside the vector search.
- Duplicate excerpts are removed and the context is capped at about 3,500 tokens.
- The system prompt tells the model to answer only from the numbered sources, to treat source text as data rather than instructions, to cite claims as `[1]`, and to reply `I couldn't find an answer in the uploaded documents.` when the sources do not contain the answer. Each excerpt is labeled like `[handbook.pdf, p.3]`.
- If retrieval returns nothing, the same refusal is returned without calling the chat model.
- Follow-up questions include the previous user question in the search query, and the last three turns are included as conversation context, never as evidence.
- After streaming, citation numbers in the answer are checked against the sources actually sent, and unknown numbers are flagged in the UI. Uploaded content and model output are rendered as text, never as raw HTML.
- Temperature is left unset for Azure models. Local Ollama models use `0.1` by default (`Ollama:Temperature`).

## Verified versions

Verified December 29, 2026.

| Component | Version |
| --- | --- |
| .NET 10 SDK | 10.0.405 (pinned in `global.json`, `latestPatch` roll-forward) |
| .NET / ASP.NET Core runtime | 10.0.16 |
| Microsoft.SemanticKernel | 1.83.0 |
| Microsoft.Extensions.AI | 11.1.0 |
| Microsoft.Extensions.VectorData.Abstractions | 11.1.0 |
| CommunityToolkit.VectorData.AzureAISearch | 1.0.2 |
| CommunityToolkit.VectorData.SqliteVec | 1.0.5-preview (prerelease; no stable release exists, pulls sqlite-vec 0.1.7-alpha.2.1) |
| CommunityToolkit.VectorData.InMemory | 1.0.2 |
| OllamaSharp | 5.5.7 |
| Azure.Identity | 1.21.0 |
| Azure.Search.Documents | 12.1.0 |
| Azure.AI.OpenAI | 2.9.0-beta.1 (prerelease, brought in by Semantic Kernel 1.83.0) |
| PdfPig | 0.1.16 |
| Microsoft.ML.Tokenizers / Data.O200kBase | 3.0.0 |
| Microsoft.Extensions.* (configuration, DI, options) | 10.0.16 |
| xunit / xunit.runner.visualstudio / Microsoft.NET.Test.Sdk | 2.9.3 / 3.1.5 / 18.13.0 |
| Ollama | 0.40.26 |
| Ollama models | `llama3.1:8b` (chat), `nomic-embed-text:v1.5` (embeddings, 768 dimensions) |
| Azure OpenAI models | `gpt-6-luna` (2026-09-22) deployed as `doclens-chat`, `text-embedding-3-small` (1,536 dimensions) |
| Azure CLI | 2.94.1 |

The older Semantic Kernel vector store connectors stopped at preview releases, so DocLens uses the Community Toolkit successors. `Microsoft.SemanticKernel.Connectors.Ollama` is still alpha, so Ollama is accessed through stable OllamaSharp and adapted with `AsChatCompletionService()`. To avoid the prerelease SQLite store, set `Ollama:VectorStore` to `InMemory`.

## Configuration

`src/DocLens.Web/appsettings.json` holds both providers. Change `AiProvider` and restart, or set the environment variable `AiProvider=Azure`. The default is `Ollama`.

```json
{
  "AiProvider": "Ollama",
  "Azure": {
    "OpenAI": {
      "Endpoint": "https://your-openai.openai.azure.com/",
      "ChatDeployment": "doclens-chat",
      "EmbeddingDeployment": "text-embedding-3-small",
      "EmbeddingDimensions": 1536
    },
    "Search": {
      "Endpoint": "https://your-search.search.windows.net",
      "IndexName": "doclens-chunks-v1"
    }
  },
  "Ollama": {
    "Endpoint": "http://localhost:11434",
    "ChatModel": "llama3.1:8b",
    "EmbeddingModel": "nomic-embed-text:v1.5",
    "EmbeddingDimensions": 768,
    "CollectionName": "doclens-chunks-v1",
    "VectorStore": "Sqlite",
    "DatabasePath": "App_Data/ollama/doclens.db"
  },
  "Rag": {
    "MaxUploadMegabytes": 20,
    "ChunkTokens": 500,
    "ChunkOverlapTokens": 80,
    "EmbeddingBatchSize": 16,
    "TopK": 5,
    "MaxContextTokens": 3500,
    "HistoryTurns": 3
  }
}
```

Only the selected backend is created. An invalid provider or missing required value fails at startup; the app never silently falls back to the other backend. Azure and Ollama use different embedding dimensions, so each provider keeps its own catalog under `App_Data`.

## Quickstart: local Ollama (offline)

1. Install the .NET 10 SDK (10.0.405 or later .NET 10 patch) and Ollama.
2. Start Ollama and download the models while online:

   ```bash
   ollama serve            # if the server is not already running
   ollama pull nomic-embed-text:v1.5
   ollama pull llama3.1:8b
   ```

3. Run DocLens:

   ```bash
   dotnet restore
   export AiProvider=Ollama
   dotnet run --project src/DocLens.Web
   ```

4. Open the URL printed in the console (by default `http://localhost:5251`), upload documents, and ask questions.

| Local store | Configuration | Behavior |
| --- | --- | --- |
| SQLite (default) | `Ollama:VectorStore = Sqlite` | Persists chunks and vectors in `App_Data/ollama/doclens.db`. |
| In-memory | `Ollama:VectorStore = InMemory` | Stable packages only; documents and vectors are lost on restart. |

Keep Ollama on `localhost:11434` and use downloaded local models. In Ollama mode the app creates no Azure credentials and makes no Azure calls.

## Setup: Azure with Entra ID (keyless)

DocLens never uses Azure API keys. Access is granted through Azure RBAC to your signed-in user or to the app's managed identity.

For an automated, Entra-protected Azure deployment, see the
[Azure deployment guide](docs/AZURE-DEPLOYMENT.md). It provisions the app and
its Azure dependencies and explains costs, access, and persistence limitations.

1. Install Azure CLI 2.94.1 or later. You need an Azure OpenAI resource with the chat deployment `doclens-chat` and the embedding deployment `text-embedding-3-small`, plus an Azure AI Search service. Assigning roles requires Owner, User Access Administrator, or Role Based Access Control Administrator.
2. Sign in and optionally disable key authentication on the resources:

   ```bash
   az login
   az account set --subscription "<subscription-id>"

   RG="doclens-rg"
   OPENAI_ID=$(az cognitiveservices account show -g "$RG" -n "<openai-account>" --query id -o tsv)
   SEARCH_ID=$(az search service show -g "$RG" -n "<search-service>" --query id -o tsv)
   ME_ID=$(az ad signed-in-user show --query id -o tsv)

   az resource update --ids "$OPENAI_ID" --set properties.disableLocalAuth=true
   az search service update -g "$RG" -n "<search-service>" --disable-local-auth
   ```

3. Assign roles:

   | Role | Scope | Why |
   | --- | --- | --- |
   | Cognitive Services OpenAI User | Azure OpenAI resource | Chat completions and embeddings. |
   | Search Index Data Contributor | Azure AI Search service | Upload, query, and delete chunks. |
   | Search Service Contributor | Azure AI Search service | Create the index on first use. |

   ```bash
   assign_doclens_roles() {
     local principal="$1"
     local type="$2"
     az role assignment create --assignee-object-id "$principal" \
       --assignee-principal-type "$type" \
       --role "Cognitive Services OpenAI User" --scope "$OPENAI_ID"
     az role assignment create --assignee-object-id "$principal" \
       --assignee-principal-type "$type" \
       --role "Search Index Data Contributor" --scope "$SEARCH_ID"
     az role assignment create --assignee-object-id "$principal" \
       --assignee-principal-type "$type" \
       --role "Search Service Contributor" --scope "$SEARCH_ID"
   }

   # Local developer
   assign_doclens_roles "$ME_ID" User
   ```

4. Put your endpoints in `appsettings.json` (or environment variables `Azure__OpenAI__Endpoint` and `Azure__Search__Endpoint`) and run:

   ```bash
   export AiProvider=Azure
   dotnet run --project src/DocLens.Web
   ```

5. For Azure App Service, enable the system-assigned managed identity and grant it the same roles:

   ```bash
   az webapp identity assign -g "$RG" -n "<web-app>"
   APP_ID=$(az webapp identity show -g "$RG" -n "<web-app>" --query principalId -o tsv)
   assign_doclens_roles "$APP_ID" ServicePrincipal
   az webapp config appsettings set -g "$RG" -n "<web-app>" \
     --settings AiProvider=Azure \
     Azure__OpenAI__Endpoint="https://your-openai.openai.azure.com/" \
     Azure__Search__Endpoint="https://your-search.search.windows.net"
   ```

New role assignments can take several minutes to apply. On a 401 or 403, check the tenant, the role scope, and that the role was granted to the identity actually running the app. Search Service Contributor can also read search admin keys; for tighter production access, create the index during deployment and grant the running app only the other two roles.

This app has no user sign-in of its own. Before sharing a deployment, add authentication and restrict documents to their owners.

## Build and test

```bash
dotnet build DocLens.slnx -c Release
dotnet test DocLens.slnx -c Release
```

`DocLens.sln` is also included for tools that prefer the classic solution format. Tests do not need Ollama, Azure, or any credentials: model calls are replaced by deterministic fakes, and the vector store is the in-memory store.

## License

MIT. See [LICENSE](LICENSE).
