namespace DocLens.Core.Configuration;

/// <summary>
/// Root configuration. Bound from the configuration root: "AiProvider", "Azure", "Ollama", "Rag".
/// Azure access is always keyless (Entra ID via DefaultAzureCredential), so no options type has an API key field.
/// </summary>
public sealed class AiOptions
{
    public const string AzureProvider = "Azure";
    public const string OllamaProvider = "Ollama";

    /// <summary>"Azure" or "Ollama".</summary>
    public string AiProvider { get; set; } = OllamaProvider;

    public AzureAiOptions Azure { get; set; } = new();
    public OllamaOptions Ollama { get; set; } = new();
    public RagOptions Rag { get; set; } = new();

    public bool IsAzure => string.Equals(AiProvider, AzureProvider, StringComparison.OrdinalIgnoreCase);
    public bool IsOllama => string.Equals(AiProvider, OllamaProvider, StringComparison.OrdinalIgnoreCase);
}

/// <summary>Azure OpenAI and Azure AI Search settings. Authentication uses Entra ID only.</summary>
public sealed class AzureAiOptions
{
    public AzureOpenAIOptions OpenAI { get; set; } = new();
    public AzureSearchOptions Search { get; set; } = new();
    public string? CatalogPath { get; set; }
}

public sealed class AzureOpenAIOptions
{
    public string Endpoint { get; set; } = "";
    public string ChatDeployment { get; set; } = "doclens-chat";
    public string EmbeddingDeployment { get; set; } = "text-embedding-3-small";
    public int EmbeddingDimensions { get; set; } = 1536;
}

public sealed class AzureSearchOptions
{
    public string Endpoint { get; set; } = "";
    public string IndexName { get; set; } = "doclens-chunks-v1";
}

/// <summary>Local Ollama settings.</summary>
public sealed class OllamaOptions
{
    public const string SqliteStore = "Sqlite";
    public const string InMemoryStore = "InMemory";

    public string Endpoint { get; set; } = "http://localhost:11434";
    public string ChatModel { get; set; } = "llama3.1:8b";
    public string EmbeddingModel { get; set; } = "nomic-embed-text:v1.5";
    public int EmbeddingDimensions { get; set; } = 768;
    public string CollectionName { get; set; } = "doclens-chunks-v1";

    /// <summary>"Sqlite" (persistent) or "InMemory".</summary>
    public string VectorStore { get; set; } = SqliteStore;

    public string DatabasePath { get; set; } = "App_Data/ollama/doclens.db";

    /// <summary>Optional sampling temperature for local chat models. Null leaves the model default.</summary>
    public float? Temperature { get; set; } = 0.1f;
}

public sealed class RagOptions
{
    public int MaxUploadMegabytes { get; set; } = 20;
    public int ChunkTokens { get; set; } = 500;
    public int ChunkOverlapTokens { get; set; } = 80;
    public int EmbeddingBatchSize { get; set; } = 16;
    public int TopK { get; set; } = 5;
    public int MaxContextTokens { get; set; } = 3500;

    /// <summary>Number of previous question/answer turns kept to interpret follow-up questions.</summary>
    public int HistoryTurns { get; set; } = 3;

    public long MaxUploadBytes => (long)MaxUploadMegabytes * 1024 * 1024;
}

/// <summary>Where original files and the catalog are stored.</summary>
public sealed class StorageOptions
{
    public string DataDirectory { get; set; } = "App_Data";
}
