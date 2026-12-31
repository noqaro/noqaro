#if NOQARO_SHARED_INTERNAL
namespace Noqaro.Extensibility.Loader;
#else
namespace Noqaro.Kernel.Extensibility;
#endif

internal static class NoqaroSdkDiagnostics
{
    public const string DocsPageUrl = "https://docs.noqaro.com/sdk/reference/diagnostics.html";

    public const string IncompatibleSharedAssembly = "NQSDK1001";
    public const string OlderExplicitSharedAssemblyPin = "NQSDK1002";

    public const string InvalidBuildLayoutOrEntry = "NQSDK2001";
    public const string InvalidAssemblySemVer = "NQSDK2002";
    public const string InvalidSdkVersionRange = "NQSDK2003";
    public const string InvalidExtensionMetadata = "NQSDK2004";
    public const string InvalidDeclaredAssetPath = "NQSDK2005";
    public const string SinglePlatformNativeAssetsWithoutRid = "NQSDK2006";

    public const string InvalidFluentSyntax = "NQSDK3001";
    public const string InvalidLocalizationEntryId = "NQSDK3002";

    public const string InvalidKnowledgeTopicPath = "NQSDK4001";
    public const string DuplicateKnowledgeTopic = "NQSDK4002";

    public static IReadOnlyList<string> AllCodes { get; } =
    [
        IncompatibleSharedAssembly,
        OlderExplicitSharedAssemblyPin,
        InvalidBuildLayoutOrEntry,
        InvalidAssemblySemVer,
        InvalidSdkVersionRange,
        InvalidExtensionMetadata,
        InvalidDeclaredAssetPath,
        SinglePlatformNativeAssetsWithoutRid,
        InvalidFluentSyntax,
        InvalidLocalizationEntryId,
        InvalidKnowledgeTopicPath,
        DuplicateKnowledgeTopic,
    ];

    public static string? GetHelpLink(string? code) =>
        !string.IsNullOrWhiteSpace(code) && code.StartsWith("NQSDK", StringComparison.Ordinal)
            ? $"{DocsPageUrl}#{code.ToLowerInvariant()}"
            : null;
}
