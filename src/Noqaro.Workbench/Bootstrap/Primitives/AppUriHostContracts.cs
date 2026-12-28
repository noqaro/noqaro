using Noqaro.Extensibility;

namespace Noqaro.Workbench.Primitives;

public enum ExtensionManageAction
{
    Enable,
    Disable,
    Uninstall,
    Unlink
}

public closed record AppUriIntent;

public sealed record OpenExtensionsIntent(ExtensionId? FocusExtensionId = null) : AppUriIntent;
public sealed record OpenKnowledgeIntent(KnowledgeTopicId TopicId, string? Anchor = null) : AppUriIntent;
public sealed record InstallExtensionPackageIntent(ResourceUri PackageUri) : AppUriIntent;
public sealed record LinkExtensionDirectoryIntent(ResourceUri DirectoryUri) : AppUriIntent;
public sealed record ManageExtensionIntent(ExtensionId ExtensionId, ExtensionManageAction Action) : AppUriIntent;

public sealed record DelegateToExtensionIntent(
    ExtensionId TargetExtensionId,
    string RelativePath,
    string SanitizedQuery,
    string Fragment,
    UriRouteToken Token) : AppUriIntent;

public sealed record UriParsed(AppUriIntent Intent);
public sealed record UriParseRejected(string Reason);
public union UriParseResult(UriParsed, UriParseRejected);

public sealed record UriHandled
{
    private UriHandled() { }
    public static UriHandled Instance { get; } = new();
}

public sealed record UriCanceled
{
    private UriCanceled() { }
    public static UriCanceled Instance { get; } = new();
}

public sealed record UriTargetUnavailable(string Reason);
public sealed record UriRejected(string Reason);
public union UriDispatchResult(UriHandled, UriCanceled, UriTargetUnavailable, UriRejected);

public sealed record ProtocolRegistered
{
    private ProtocolRegistered() { }
    public static ProtocolRegistered Instance { get; } = new();
}

public sealed record ProtocolUnregistered
{
    private ProtocolUnregistered() { }
    public static ProtocolUnregistered Instance { get; } = new();
}

public sealed record ProtocolRegistrationUnsupported(string Reason);
public sealed record ProtocolRegistrationFailed(string Reason);

public union ProtocolRegistrationResult(
    ProtocolRegistered,
    ProtocolUnregistered,
    ProtocolRegistrationUnsupported,
    ProtocolRegistrationFailed);

public sealed record ProtocolRegistrationStatus(
    bool IsSupported,
    bool IsRegistered,
    string? RegisteredCommand = null,
    string? Detail = null);
