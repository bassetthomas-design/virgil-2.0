namespace Virgil.Core.LocalAi;

/// <summary>
/// Pinned Windows x64 CPU runtime and GGUF model for the local module.
/// </summary>
public static class LocalAiPins
{
    public const string LlamaArchiveName = "llama-b13435-bin-win-cpu-x64.zip";
    public const string LlamaArchiveUrl =
        "https://github.com/ggml-org/llama.cpp/releases/download/b13435/llama-b13435-bin-win-cpu-x64.zip";
    public const long LlamaArchiveBytes = 27_614_131L;
    public const string LlamaArchiveSha256 =
        "370cb8d2d0c1735a5fb83eec6d4a6916f39566b9fbb864baee9f0d409b47189c";

    public const string ModelFileName = "Ministral-3-8B-Instruct-2512-Q4_K_M.gguf";
    public const string ModelUrl =
        "https://huggingface.co/mistralai/Ministral-3-8B-Instruct-2512-GGUF/resolve/0102285ad796bd99af90f58de616092e5630e970/Ministral-3-8B-Instruct-2512-Q4_K_M.gguf";
    public const long ModelBytes = 5_198_911_904L;
    public const string ModelSha256 =
        "33e7a72cf5e6e2cfc2f2847075acc013d68bba023e35310cef86b5cf8fdca761";

    public const long MinimumFreeBytes = 6L * 1024 * 1024 * 1024;
    // Windows reserves some of the physical memory for hardware.
    public const ulong RecommendedRamBytes = 15UL * 1024 * 1024 * 1024;
    public const int ContextSize = 8192;
}
