using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.ML.OnnxRuntime;
using FokusShot.Core;

namespace FokusShot.Translation;

public sealed class OcrModelManifest
{
    [JsonPropertyName("version")]
    public string Version { get; init; } = string.Empty;

    [JsonPropertyName("models")]
    public List<OcrModelEntry> Models { get; init; } = new();
}

public sealed class OcrModelEntry
{
    [JsonPropertyName("id")]
    public string Id { get; init; } = string.Empty;

    [JsonPropertyName("fileName")]
    public string FileName { get; init; } = string.Empty;

    [JsonPropertyName("resourceName")]
    public string ResourceName { get; init; } = string.Empty;

    [JsonPropertyName("url")]
    public string Url { get; init; } = string.Empty;

    [JsonPropertyName("sha256")]
    public string Sha256 { get; init; } = string.Empty;
}

public sealed record ResolvedOcrModelPaths(
    string ModelPath,
    string? DictionaryPath);

public sealed class OcrModelStore
{
    private const string ResourcePrefix = "FokusShot.Ocr.";
    private const string ManifestResourceName = ResourcePrefix + "ocr-models.json";

    public static OcrModelStore Shared { get; } = new();

    private readonly string _baseDirectory;
    private readonly SemaphoreSlim _extractGate = new(1, 1);
    private readonly Lazy<OcrModelManifest> _manifest;

    public OcrModelStore()
        : this(Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "FokusShot",
            "ocr"))
    {
    }

    public OcrModelStore(string baseDirectory)
    {
        _baseDirectory = baseDirectory;
        _manifest = new Lazy<OcrModelManifest>(LoadEmbeddedManifest);
    }

    public string BaseDirectory => _baseDirectory;

    public OcrModelManifest Manifest => _manifest.Value;

    public async Task<ResolvedOcrModelPaths> EnsureModelReadyAsync(
        string modelId,
        bool requiresDictionary,
        CancellationToken cancellationToken = default,
        bool forceReextract = false)
    {
        var entry = FindEntry(modelId);
        string versionDir = Path.Combine(_baseDirectory, SanitizePathSegment(Manifest.Version));
        string modelPath = Path.Combine(versionDir, entry.FileName);
        string stampPath = modelPath + ".sha256";
        string? dictPath = requiresDictionary
            ? Path.Combine(versionDir, Path.GetFileNameWithoutExtension(entry.FileName) + ".dict.txt")
            : null;

        await _extractGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!forceReextract && IsExtractedAndValid(modelPath, stampPath, entry.Sha256, dictPath))
                return new ResolvedOcrModelPaths(modelPath, dictPath);

            Directory.CreateDirectory(versionDir);

            bool modelExtracted = false;
            if (forceReextract || !IsModelFileValid(modelPath, stampPath, entry.Sha256))
            {
                ExtractEmbeddedModel(entry, modelPath, stampPath, cancellationToken);
                modelExtracted = true;
            }

            if (dictPath is not null && (forceReextract || modelExtracted || !IsNonEmptyFile(dictPath)))
            {
                try
                {
                    ExtractDictionaryFromOnnxMetadata(modelPath, dictPath);
                }
                catch (Exception ex) when (ex is not OperationCanceledException && !modelExtracted && !forceReextract)
                {
                    AppLogger.Warn($"Cached OCR model '{entry.Id}' failed dictionary extraction ({ex.Message}); re-extracting from embedded resources.");
                    ExtractEmbeddedModel(entry, modelPath, stampPath, cancellationToken);
                    ExtractDictionaryFromOnnxMetadata(modelPath, dictPath);
                }
            }

            return new ResolvedOcrModelPaths(modelPath, dictPath);
        }
        finally
        {
            _extractGate.Release();
        }
    }

    private OcrModelEntry FindEntry(string modelId)
    {
        foreach (var entry in Manifest.Models)
        {
            if (string.Equals(entry.Id, modelId, StringComparison.OrdinalIgnoreCase))
                return entry;
        }

        throw new InvalidOperationException(
            LocalizationService.Format("Ocr_ModelMissing", modelId));
    }

    private static OcrModelManifest LoadEmbeddedManifest()
    {
        var asm = typeof(OcrModelStore).Assembly;
        using var stream = asm.GetManifestResourceStream(ManifestResourceName)
            ?? throw new InvalidOperationException(LocalizationService.Get("Ocr_InitFailed"));

        var manifest = JsonSerializer.Deserialize<OcrModelManifest>(stream);
        if (manifest is null || string.IsNullOrWhiteSpace(manifest.Version) || manifest.Models.Count == 0)
            throw new InvalidOperationException(LocalizationService.Get("Ocr_InitFailed"));

        return manifest;
    }

    private static bool IsExtractedAndValid(string modelPath, string stampPath, string expectedSha256, string? dictPath)
    {
        if (!IsModelFileValid(modelPath, stampPath, expectedSha256))
            return false;

        return dictPath is null || IsNonEmptyFile(dictPath);
    }

    private static bool IsModelFileValid(string modelPath, string stampPath, string expectedSha256)
    {
        if (!IsNonEmptyFile(modelPath) || !File.Exists(stampPath))
            return false;

        try
        {
            string recorded = File.ReadAllText(stampPath, Encoding.ASCII).Trim();
            return string.Equals(recorded, expectedSha256.Trim(), StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    private static bool IsNonEmptyFile(string path)
    {
        try
        {
            var info = new FileInfo(path);
            return info.Exists && info.Length > 0;
        }
        catch
        {
            return false;
        }
    }

    private static void ExtractEmbeddedModel(
        OcrModelEntry entry,
        string modelPath,
        string stampPath,
        CancellationToken cancellationToken)
    {
        var asm = typeof(OcrModelStore).Assembly;
        string resourceName = ResourcePrefix + entry.ResourceName;

        using var compressedStream = asm.GetManifestResourceStream(resourceName)
            ?? throw new InvalidOperationException(
                LocalizationService.Format("Ocr_ModelMissing", entry.Id));

        string tempPath = $"{modelPath}.{Guid.NewGuid():N}.tmp";
        try
        {
            string actualHash;
            using (var gzip = new GZipStream(compressedStream, CompressionMode.Decompress, leaveOpen: false))
            using (var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
            using (var output = File.Create(tempPath))
            {
                byte[] buffer = new byte[81920];
                int read;
                while ((read = gzip.Read(buffer, 0, buffer.Length)) > 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    output.Write(buffer, 0, read);
                    sha.AppendData(buffer, 0, read);
                }
                actualHash = Convert.ToHexString(sha.GetHashAndReset()).ToLowerInvariant();
            }

            if (!string.Equals(actualHash, entry.Sha256.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException(
                    LocalizationService.Format("Ocr_ModelCorrupted", entry.Id));
            }

            File.Move(tempPath, modelPath, overwrite: true);
            File.WriteAllText(stampPath, entry.Sha256.Trim().ToLowerInvariant(), Encoding.ASCII);
            AppLogger.Info($"Extracted embedded OCR model '{entry.Id}' to '{modelPath}'.");
        }
        catch
        {
            TryDeleteFile(tempPath);
            throw;
        }
    }

    internal static void ExtractDictionaryFromOnnxMetadata(string modelPath, string dictPath)
    {
        using var options = new SessionOptions
        {
            GraphOptimizationLevel = GraphOptimizationLevel.ORT_DISABLE_ALL,
            InterOpNumThreads = 1,
            IntraOpNumThreads = 1
        };

        using var session = new InferenceSession(modelPath, options);
        if (!session.ModelMetadata.CustomMetadataMap.TryGetValue("character", out string? rawCharacters) ||
            string.IsNullOrEmpty(rawCharacters))
        {
            throw new InvalidDataException($"ONNX model '{Path.GetFileName(modelPath)}' does not contain embedded 'character' metadata.");
        }

        int outputClassCount = 0;
        foreach (var meta in session.OutputMetadata.Values)
        {
            if (meta.Dimensions.Length >= 3 && meta.Dimensions[^1] > 0)
            {
                outputClassCount = meta.Dimensions[^1];
                break;
            }
        }

        var normalizedLines = NormalizeDictionaryLines(rawCharacters, outputClassCount);
        string tempDict = $"{dictPath}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllText(tempDict, string.Join("\n", normalizedLines), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            File.Move(tempDict, dictPath, overwrite: true);
            AppLogger.Info($"Extracted OCR dictionary '{Path.GetFileName(dictPath)}' ({normalizedLines.Count} chars, outputClasses={outputClassCount}).");
        }
        catch
        {
            TryDeleteFile(tempDict);
            throw;
        }
    }

    internal static List<string> NormalizeDictionaryLines(string rawCharacters, int outputClassCount)
    {
        // Match Python's str.splitlines() semantics so every character line stays aligned.
        var lines = new List<string>();
        int start = 0;
        for (int i = 0; i < rawCharacters.Length; i++)
        {
            char c = rawCharacters[i];
            if (c == '\r' || c == '\n')
            {
                lines.Add(rawCharacters[start..i]);
                if (c == '\r' && i + 1 < rawCharacters.Length && rawCharacters[i + 1] == '\n')
                    i++;
                start = i + 1;
            }
        }
        if (start < rawCharacters.Length)
            lines.Add(rawCharacters[start..]);

        // RapidOcrNet.TextRecognizer.InitKeys prepends "#" (CTC blank at index 0)
        // and appends " " at the end, so expected file line count is (outputClassCount - 2).
        if (outputClassCount > 2)
        {
            if (lines.Count == outputClassCount &&
                (lines[0] == "#" || lines[0].Length == 0 || string.Equals(lines[0], "blank", StringComparison.OrdinalIgnoreCase)))
            {
                lines.RemoveAt(0);
            }

            if (lines.Count == outputClassCount - 1 &&
                (lines[^1] == " " || lines[^1].Length == 0))
            {
                lines.RemoveAt(lines.Count - 1);
            }
        }

        return lines;
    }

    private static string SanitizePathSegment(string value)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var sb = new StringBuilder(value.Length);
        foreach (char ch in value)
        {
            sb.Append(Array.IndexOf(invalid, ch) >= 0 ? '_' : ch);
        }
        return sb.Length > 0 ? sb.ToString() : "default";
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch
        {
            // Ignore temp cleanup failure.
        }
    }
}
