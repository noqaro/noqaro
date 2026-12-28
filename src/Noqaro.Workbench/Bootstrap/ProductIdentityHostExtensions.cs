using Noqaro.Extensibility;

namespace Noqaro.Workbench;

internal static class ProductIdentityHostExtensions
{
    extension(ProductIdentity product)
    {
        public string WorkbenchDisplayName => $"{product.DisplayName} Workbench";
        public string HostDisplayName => product.DisplayName;
        public string LogFilePrefix => product.Slug;
    }
}
