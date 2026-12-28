using Zio;

using Noqaro.Extensibility;

namespace Noqaro.Workbench.Primitives;

public static class UPathExtensions
{
    extension(UPath path)
    {
        public UPath GetParentOrRoot()
        {
            if (path.IsNull || path == UPath.Root)
                return UPath.Root;

            var dir = path.GetDirectory();
            return dir.IsNull ? UPath.Root : dir;
        }

        public UPath ToRelativePath()
        {
            if (path.IsNull || path == UPath.Root)
                return UPath.Empty;

            return path.IsAbsolute ? path.ToRelative() : path;
        }

        public bool IsEqualOrDescendantOf(UPath root, bool caseSensitive)
        {
            if (path.IsNull || root.IsNull)
                return false;

            var comparison = caseSensitive ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
            var rootText = root.FullName;
            var pathText = path.FullName;
            if (string.Equals(pathText, rootText, comparison))
                return true;

            var prefix = root == UPath.Root ? "/" : rootText + "/";
            return pathText.StartsWith(prefix, comparison);
        }
    }
}
