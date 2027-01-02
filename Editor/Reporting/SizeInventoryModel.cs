using System;
using System.Collections.Generic;

namespace CrazyGames.Reporting
{
    // Inventory data model. Kept free of Unity APIs so SizeAnalysis can be checked outside the Editor.
    // Serialized with JsonUtility: public fields only, -1 means unknown.

    [Serializable] public sealed class SizeInventory
    {
        public const int CurrentSchemaVersion = 2;
        public int schemaVersion = CurrentSchemaVersion;
        public string buildId, capturedUtc, buildEndedUtc, unityVersion, projectPath, platform, profilePath, outputPath;
        public string settingsFingerprint;
        public bool detailedBuildReport, packedAssetsAvailable;
        public string[] staleAtCapture;
        public string[] coverageNotes;
        /// <summary>Schema 2: bytes the Web loader fetches (.data, .wasm, .framework.js, .loader.js and StreamingAssets).</summary>
        public long downloadBytes = -1;
        /// <summary>Schema 2: true when every core download file is Brotli or gzip compressed.</summary>
        public bool downloadCompressed;
        public List<CategorySize> categories = new List<CategorySize>();
        public List<OutputSize> outputs = new List<OutputSize>();
        public List<PackedSize> packedAssets = new List<PackedSize>();
        public List<AssetSize> assets = new List<AssetSize>();
        public List<SizeFinding> findings = new List<SizeFinding>();
    }

    [Serializable] public sealed class CategorySize
    {
        public string category;
        public int packedObjects, outputFiles;
        /// <summary>Serialized packed bytes in this category, before download compression. -1 without packed coverage.</summary>
        public long packedBytes = -1;
        /// <summary>On-disk bytes of output files in this category.</summary>
        public long outputFileBytes;
        /// <summary>packedBytes plus the uncompressed size of this category's output files. -1 when any part is unknown.</summary>
        public long uncompressedBytes = -1;
        /// <summary>Downloaded bytes of this category's fetched output files. -1 when not measurable (e.g. assets inside .data).</summary>
        public long downloadBytes = -1;
    }

    [Serializable] public sealed class OutputSize
    {
        public string path, role, compression, lastWriteUtc;
        /// <summary>Schema 2: size category and download group (core, streaming, template or none).</summary>
        public string category, download;
        public long fileBytes = -1, compressedDownloadBytes = -1, buildReportBytes = -1;
        /// <summary>Schema 2: decompressed length where measurable; equals fileBytes for uncompressed files.</summary>
        public long uncompressedBytes = -1;
    }

    [Serializable] public sealed class PackedSize
    {
        public string container, path, type, guid, category;
        public long localId, packedBytes;
    }

    [Serializable] public sealed class AssetSize
    {
        public string path, sourcePath, guid, type, inclusion, dependencyHash, sourceWriteUtc, metaWriteUtc, category;
        public long sourceBytes = -1, importedBytes = -1, packedBytes = -1, compressedDownloadBytes = -1;
        public long estimatedRgbaBaseBytes = -1;
        public TextureSizeSettings texture;
        public AudioSizeSettings audio;
        /// <summary>2.13: model importer settings for model files.</summary>
        public ModelSizeSettings model;
        /// <summary>2.13: true when at least one size finding in SizeAnalysis.UnoptimizedCodes applies; codes list them.</summary>
        public bool unoptimized;
        public string[] unoptimizedCodes;
    }

    [Serializable] public sealed class TextureSizeSettings
    {
        public int sourceWidth, sourceHeight, importedWidth, importedHeight, maxSize;
        public bool platformOverride, sourceHasAlpha, alphaIsTransparency, readable, mipmaps;
        public string platform, format, actualFormat, compression, alphaSource, alphaUsage, npotScale, spriteMode;
        public bool crunch;
        /// <summary>2.13: compressed automatic format that supports Crunch (DXT/ETC), with Crunch off. Same rule as the Textures tab.</summary>
        public bool crunchEligible;
        /// <summary>2.13: importer texture type. Unity does not apply Non-Power of 2 scaling to Sprite and GUI textures.</summary>
        public string textureType;
    }

    [Serializable] public sealed class AudioSizeSettings
    {
        public string platform, compression, loadType, sampleRateSetting;
        public bool platformOverride, forceToMono, preloadAudioData, loadInBackground;
        public float quality, duration;
        public int channels, frequency;
    }

    [Serializable] public sealed class ModelSizeSettings
    {
        public bool readable, optimizePolygons, optimizeVertices;
        public string meshCompression;
    }

    [Serializable] public sealed class SizeFinding
    {
        public string path, code, severity, reason, evidence, recommendation;
    }
}
