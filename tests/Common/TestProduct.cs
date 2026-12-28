using Noqaro.Extensibility;

namespace Noqaro.Tests.Common;

internal static class TestProduct
{
    public static ProductIdentity Default { get; } = new(
        Slug: "noqaro",
        DisplayName: "Noqaro",
        UriScheme: "noqaro",
        WorkspaceFileExtension: ".noqaro-ws",
        CopyrightNotice: "Copyright © 2026 realybin. Licensed under the Apache License, Version 2.0.",
        LicenseIdentifier: "Apache-2.0");
}
