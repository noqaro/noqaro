using System.Collections.Immutable;
using System.ComponentModel;
using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Nerdbank.MessagePack;
using Noqaro.Extensibility;
using PolyType;
using PolyType.Abstractions;
using StreamJsonRpc;

namespace Noqaro.Workbench.Runtime;

internal static class BrokeredContractIntrospector
{
    private static readonly MessagePackSerializer SchemaSerializer = new();

    internal static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.General)
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() }
    };

    public static BrokeredServiceDescriptor BuildDescriptor(
        ServiceMoniker moniker,
        string? description,
        ITypeShape contractShape)
    {
        ArgumentNullException.ThrowIfNull(moniker);
        ArgumentNullException.ThrowIfNull(contractShape);

        var version = moniker.Version ?? new Version(1, 0);
        var resolvedDescription = NormalizeDescription(description)
            ?? NormalizeDescription(contractShape.AttributeProvider.GetCustomAttribute<DescriptionAttribute>(inherit: true)?.Description);

        var methods = ImmutableArray.CreateBuilder<BrokeredMethodDescriptor>();
        foreach (var method in EnumerateRpcMethods(contractShape))
        {
            var rpcName = GetRpcMethodName(method);
            var methodDesc = NormalizeDescription(
                method.AttributeProvider.GetCustomAttribute<DescriptionAttribute>(inherit: true)?.Description);
            var returnNullability = InspectPayloadReturnNullability(method);

            BrokeredMethodKind kind;
            string returnDisplay;
            if (method.IsVoidLike)
            {
                kind = BrokeredMethodKind.Void;
                returnDisplay = "void";
            }
            else if (method.ReturnType is IEnumerableTypeShape { IsAsyncEnumerable: true } streamShape)
            {
                kind = BrokeredMethodKind.Stream;
                returnDisplay = FormatCSharpType(streamShape.ElementType, returnNullability);
            }
            else
            {
                kind = BrokeredMethodKind.Call;
                returnDisplay = FormatCSharpType(method.ReturnType, returnNullability);
            }

            var parameters = ImmutableArray.CreateBuilder<BrokeredParameterDescriptor>();
            foreach (var param in EnumerateRpcParameters(method))
            {
                var isNullableRef = !param.IsNonNullable && !param.ParameterType.Type.IsValueType;
                var typeName = FormatCSharpType(param.ParameterType, isNullableRef);
                var isRequired = !param.HasDefaultValue;
                var defaultNode = param.HasDefaultValue ? TryConvertValueToJsonNode(param.DefaultValue) : null;
                var paramDesc = NormalizeDescription(
                    param.AttributeProvider.GetCustomAttribute<DescriptionAttribute>(inherit: true)?.Description);
                parameters.Add(new BrokeredParameterDescriptor(param.Name, typeName, isRequired, defaultNode, paramDesc));
            }

            methods.Add(new BrokeredMethodDescriptor(
                rpcName,
                kind,
                returnDisplay,
                parameters.ToImmutable(),
                methodDesc));
        }

        return new BrokeredServiceDescriptor(
            moniker.Id,
            version,
            methods.ToImmutable(),
            resolvedDescription);
    }

    public static JsonObject ExportOpenRpcDocument(
        ServiceMoniker moniker,
        string? description,
        ITypeShape contractShape)
    {
        ArgumentNullException.ThrowIfNull(moniker);
        ArgumentNullException.ThrowIfNull(contractShape);

        var descriptor = BuildDescriptor(moniker, description, contractShape);
        var sharedDefs = new JsonObject();

        var info = new JsonObject
        {
            ["title"] = descriptor.Id.Value,
            ["version"] = descriptor.Version.ToString(),
            ["x-owner"] = descriptor.Owner.Value
        };
        if (descriptor.Description is not null)
            info["description"] = descriptor.Description;

        var methodsArray = new JsonArray();
        foreach (var method in EnumerateRpcMethods(contractShape))
        {
            var rpcName = GetRpcMethodName(method);
            var methodDesc = NormalizeDescription(
                method.AttributeProvider.GetCustomAttribute<DescriptionAttribute>(inherit: true)?.Description);
            var returnNullable = InspectPayloadReturnNullability(method);

            var paramsArray = new JsonArray();
            foreach (var param in EnumerateRpcParameters(method))
            {
                var paramNullable = !param.IsNonNullable && !param.ParameterType.Type.IsValueType;
                var paramSchema = ExtractSchemaFragment(param.ParameterType, paramNullable, sharedDefs);
                if (param.HasDefaultValue)
                    paramSchema["default"] = TryConvertValueToJsonNode(param.DefaultValue);

                var paramEntry = new JsonObject
                {
                    ["name"] = param.Name,
                    ["required"] = !param.HasDefaultValue,
                    ["schema"] = paramSchema
                };
                var paramDesc = NormalizeDescription(
                    param.AttributeProvider.GetCustomAttribute<DescriptionAttribute>(inherit: true)?.Description);
                if (paramDesc is not null)
                    paramEntry["description"] = paramDesc;

                paramsArray.Add(paramEntry);
            }

            bool isStreaming = false;
            JsonObject resultObj;
            if (method.IsVoidLike)
            {
                resultObj = new JsonObject
                {
                    ["name"] = "result",
                    ["schema"] = new JsonObject { ["type"] = "null" }
                };
            }
            else if (method.ReturnType is IEnumerableTypeShape { IsAsyncEnumerable: true } streamShape)
            {
                isStreaming = true;
                resultObj = new JsonObject
                {
                    ["name"] = "item",
                    ["schema"] = ExtractSchemaFragment(streamShape.ElementType, returnNullable, sharedDefs)
                };
            }
            else
            {
                resultObj = new JsonObject
                {
                    ["name"] = "result",
                    ["schema"] = ExtractSchemaFragment(method.ReturnType, returnNullable, sharedDefs)
                };
            }

            var methodObj = new JsonObject
            {
                ["name"] = rpcName
            };
            if (methodDesc is not null)
                methodObj["description"] = methodDesc;
            if (isStreaming)
                methodObj["x-streaming"] = true;
            methodObj["params"] = paramsArray;
            methodObj["result"] = resultObj;

            methodsArray.Add(methodObj);
        }

        var doc = new JsonObject
        {
            ["openrpc"] = "1.3.2",
            ["info"] = info,
            ["methods"] = methodsArray
        };

        if (sharedDefs.Count > 0)
            doc["$defs"] = sharedDefs;

        return doc;
    }

    internal sealed record BrokeredMemberDoc(string Name, string TypeDisplayName, string? Description);

    public static ImmutableArray<BrokeredMemberDoc> InspectReturnMembers(ITypeShape contractShape, string methodName)
    {
        foreach (var method in EnumerateRpcMethods(contractShape))
        {
            if (!string.Equals(GetRpcMethodName(method), methodName, StringComparison.Ordinal) || method.IsVoidLike)
                continue;

            var payloadShape = method.ReturnType is IEnumerableTypeShape { IsAsyncEnumerable: true } streamShape
                ? streamShape.ElementType
                : method.ReturnType;

            return ExtractMemberDocs(payloadShape);
        }

        return [];
    }

    private static ImmutableArray<BrokeredMemberDoc> ExtractMemberDocs(ITypeShape shape)
    {
        while (shape is IOptionalTypeShape opt)
            shape = opt.ElementType;

        if (shape is IEnumerableTypeShape seq && shape.Type != typeof(string) && shape.Type != typeof(byte[]))
            shape = seq.ElementType;

        while (shape is IOptionalTypeShape optInner)
            shape = optInner.ElementType;

        switch (shape)
        {
            case IObjectTypeShape obj when IsCustomDtoObject(obj):
            {
                var builder = ImmutableArray.CreateBuilder<BrokeredMemberDoc>();
                var ctorParams = obj.Constructor?.Parameters;
                foreach (var prop in obj.Properties)
                {
                    if (!prop.HasGetter || !prop.IsGetterPublic)
                        continue;

                    var nullable = !prop.IsGetterNonNullable && !prop.PropertyType.Type.IsValueType;
                    var desc = NormalizeDescription(
                        prop.AttributeProvider.GetCustomAttribute<DescriptionAttribute>(inherit: true)?.Description);
                    if (desc is null && ctorParams is not null)
                    {
                        foreach (var cp in ctorParams)
                        {
                            if (string.Equals(cp.Name, prop.Name, StringComparison.OrdinalIgnoreCase))
                            {
                                desc = NormalizeDescription(
                                    cp.AttributeProvider.GetCustomAttribute<DescriptionAttribute>(inherit: true)?.Description);
                                break;
                            }
                        }
                    }
                    builder.Add(new BrokeredMemberDoc(prop.Name, FormatCSharpType(prop.PropertyType, nullable), desc));
                }
                return builder.ToImmutable();
            }

            case IEnumTypeShape enumShape:
            {
                var builder = ImmutableArray.CreateBuilder<BrokeredMemberDoc>();
                foreach (var field in enumShape.Type.GetFields(BindingFlags.Public | BindingFlags.Static))
                {
                    var desc = NormalizeDescription(field.GetCustomAttribute<DescriptionAttribute>()?.Description);
                    builder.Add(new BrokeredMemberDoc(field.Name, "enum", desc));
                }
                return builder.ToImmutable();
            }

            case IUnionTypeShape unionShape:
            {
                var builder = ImmutableArray.CreateBuilder<BrokeredMemberDoc>();
                foreach (var unionCase in unionShape.UnionCases)
                {
                    var caseType = SanitizeTypeIdentifier(unionCase.UnionCaseType.Type);
                    var desc = NormalizeDescription(
                        unionCase.UnionCaseType.AttributeProvider.GetCustomAttribute<DescriptionAttribute>(inherit: true)?.Description);
                    builder.Add(new BrokeredMemberDoc(unionCase.Name, caseType, desc));
                }
                return builder.ToImmutable();
            }

            default:
                return [];
        }
    }

    public static string BuildDefaultParametersJson(ITypeShape contractShape, string methodName)
    {
        foreach (var method in EnumerateRpcMethods(contractShape))
        {
            if (!string.Equals(GetRpcMethodName(method), methodName, StringComparison.Ordinal))
                continue;

            var parameters = EnumerateRpcParameters(method).ToArray();
            if (parameters.Length == 0)
                return "{}";

            var template = new JsonObject();
            foreach (var param in parameters)
            {
                template[param.Name] = param.HasDefaultValue
                    ? TryConvertValueToJsonNode(param.DefaultValue)
                    : CreateSampleJsonNode(param.ParameterType, visited: []);
            }

            return template.ToJsonString(JsonOptions);
        }

        return "{}";
    }

    public static object?[] BindJsonArguments(BrokeredMethodDescriptor method, string jsonText)
    {
        var trimmed = string.IsNullOrWhiteSpace(jsonText) ? "{}" : jsonText.Trim();
        using var doc = JsonDocument.Parse(trimmed, new JsonDocumentOptions
        {
            AllowTrailingCommas = true,
            CommentHandling = JsonCommentHandling.Skip
        });

        var root = doc.RootElement;
        var expected = method.Parameters;
        if (expected.Length == 0)
            return [];

        if (root.ValueKind == JsonValueKind.Array)
        {
            var items = new List<object?>();
            foreach (var el in root.EnumerateArray())
                items.Add(el.Clone());
            return [.. items];
        }

        if (root.ValueKind != JsonValueKind.Object)
            throw new JsonException("Request parameters must be a JSON object or array.");

        var bound = new object?[expected.Length];
        for (var i = 0; i < expected.Length; i++)
        {
            var param = expected[i];
            if (TryGetPropertyCaseInsensitive(root, param.Name, out var propValue))
            {
                bound[i] = propValue.Clone();
            }
            else if (!param.IsRequired)
            {
                using var fallbackDoc = JsonDocument.Parse(param.DefaultValue?.ToJsonString() ?? "null");
                bound[i] = fallbackDoc.RootElement.Clone();
            }
            else
            {
                throw new JsonException($"Missing required parameter '{param.Name}'.");
            }
        }

        return bound;
    }

    public static string GenerateCSharpContractSource(
        ServiceMoniker moniker,
        string? description,
        ITypeShape contractShape)
    {
        var version = moniker.Version ?? new Version(1, 0);
        var discoveredTypes = new List<ITypeShape>();
        var visited = new HashSet<Type>();

        foreach (var method in EnumerateRpcMethods(contractShape))
        {
            foreach (var param in EnumerateRpcParameters(method))
                CollectCustomShapes(param.ParameterType, visited, discoveredTypes);

            if (!method.IsVoidLike)
            {
                if (method.ReturnType is IEnumerableTypeShape { IsAsyncEnumerable: true } streamShape)
                    CollectCustomShapes(streamShape.ElementType, visited, discoveredTypes);
                else
                    CollectCustomShapes(method.ReturnType, visited, discoveredTypes);
            }
        }

        var sb = new StringBuilder();
        sb.AppendLine("using System;");
        sb.AppendLine("using System.Collections.Generic;");
        sb.AppendLine("using System.Threading;");
        sb.AppendLine("using System.Threading.Tasks;");
        sb.AppendLine("using Noqaro.Extensibility;");
        sb.AppendLine("using PolyType;");
        sb.AppendLine("using StreamJsonRpc;");
        sb.AppendLine();

        foreach (var shape in discoveredTypes)
        {
            switch (shape)
            {
                case IEnumTypeShape enumShape:
                    EmitEnumDeclaration(sb, enumShape);
                    sb.AppendLine();
                    break;
                case IUnionTypeShape unionShape:
                    EmitUnionDeclaration(sb, unionShape);
                    sb.AppendLine();
                    break;
                case IObjectTypeShape objectShape:
                    EmitRecordDeclaration(sb, objectShape, baseTypeName: null);
                    sb.AppendLine();
                    break;
            }
        }

        var ifaceName = SanitizeTypeIdentifier(contractShape.Type);
        if (!ifaceName.StartsWith('I') || ifaceName.Length < 2 || !char.IsUpper(ifaceName[1]))
            ifaceName = "I" + ifaceName;

        var resolvedDesc = NormalizeDescription(description)
            ?? NormalizeDescription(contractShape.AttributeProvider.GetCustomAttribute<DescriptionAttribute>(inherit: true)?.Description);
        if (resolvedDesc is not null)
            sb.AppendLine($"/// <summary>{EscapeXmlDoc(resolvedDesc)}</summary>");

        sb.AppendLine("[JsonRpcContract, GenerateShape(IncludeMethods = MethodShapeFlags.PublicInstance)]");
        sb.AppendLine($"public partial interface {ifaceName}");
        sb.AppendLine("{");

        var methods = EnumerateRpcMethods(contractShape).ToArray();
        for (var i = 0; i < methods.Length; i++)
        {
            var method = methods[i];
            var methodDesc = NormalizeDescription(
                method.AttributeProvider.GetCustomAttribute<DescriptionAttribute>(inherit: true)?.Description);
            if (methodDesc is not null)
                sb.AppendLine($"    /// <summary>{EscapeXmlDoc(methodDesc)}</summary>");

            var rpcName = GetRpcMethodName(method);
            if (!string.Equals(rpcName, method.Name, StringComparison.Ordinal))
                sb.AppendLine($"    [JsonRpcMethod(\"{EscapeCSharpString(rpcName)}\")]");

            var returnNullable = InspectPayloadReturnNullability(method);
            string csharpReturn;
            if (method.IsVoidLike)
            {
                csharpReturn = "Task";
            }
            else if (method.ReturnType is IEnumerableTypeShape { IsAsyncEnumerable: true } streamShape)
            {
                csharpReturn = $"IAsyncEnumerable<{FormatCSharpType(streamShape.ElementType, returnNullable)}>";
            }
            else
            {
                csharpReturn = $"Task<{FormatCSharpType(method.ReturnType, returnNullable)}>";
            }

            var paramParts = new List<string>();
            foreach (var p in EnumerateRpcParameters(method))
            {
                var pNullable = !p.IsNonNullable && !p.ParameterType.Type.IsValueType;
                var pDecl = $"{FormatCSharpType(p.ParameterType, pNullable)} {p.Name}";
                if (p.HasDefaultValue)
                    pDecl += $" = {FormatCSharpLiteral(p.DefaultValue, p.ParameterType.Type)}";
                paramParts.Add(pDecl);
            }
            paramParts.Add("CancellationToken ct = default");

            sb.AppendLine($"    {csharpReturn} {method.Name}({string.Join(", ", paramParts)});");
            if (i < methods.Length - 1)
                sb.AppendLine();
        }

        sb.AppendLine("}");
        sb.AppendLine();

        var helperClassName = ToPascalIdentifier(moniker.Id.LocalName) + "ServiceClient";
        sb.AppendLine($"public static class {helperClassName}");
        sb.AppendLine("{");
        sb.AppendLine($"    public static readonly ServiceMoniker Moniker = new(\"{moniker.Id.Value}\", new Version({version.Major}, {version.Minor}));");
        sb.AppendLine("}");

        return sb.ToString().TrimEnd();
    }

    private static IEnumerable<IMethodShape> EnumerateRpcMethods(ITypeShape contractShape)
    {
        foreach (var method in contractShape.Methods)
        {
            if (!method.IsPublic || method.IsStatic)
                continue;

            var declaring = method.DeclaringType.Type;
            if (declaring == typeof(IAsyncDisposable) || declaring == typeof(IDisposable) || declaring == typeof(object))
                continue;

            yield return method;
        }
    }

    private static IEnumerable<IParameterShape> EnumerateRpcParameters(IMethodShape method)
    {
        foreach (var param in method.Parameters)
        {
            if (param.ParameterType.Type == typeof(CancellationToken))
                continue;
            yield return param;
        }
    }

    private static string GetRpcMethodName(IMethodShape method) =>
        method.AttributeProvider.GetCustomAttribute<JsonRpcMethodAttribute>(inherit: true)?.Name is { Length: > 0 } alias
            ? alias
            : method.Name;

    private static bool InspectPayloadReturnNullability(IMethodShape method)
    {
        if (method.MethodBase is not MethodInfo mi)
            return false;

        try
        {
            var info = new NullabilityInfoContext().Create(mi.ReturnParameter);
            if (info.GenericTypeArguments.Length == 1)
                return info.GenericTypeArguments[0].ReadState == NullabilityState.Nullable;
            return info.ReadState == NullabilityState.Nullable;
        }
        catch
        {
            return false;
        }
    }

    private static JsonObject ExtractSchemaFragment(ITypeShape shape, bool allowNull, JsonObject sharedDefs)
    {
        JsonObject fragment;
        try
        {
            fragment = SchemaSerializer.GetJsonSchema(shape);
        }
        catch
        {
            fragment = new JsonObject { ["type"] = "object" };
        }

        fragment.Remove("$schema");
        if (fragment.Remove("$defs", out var defsNode) && defsNode is JsonObject localDefs)
        {
            foreach (var (key, val) in localDefs)
            {
                if (!sharedDefs.ContainsKey(key) && val is not null)
                    sharedDefs[key] = val.DeepClone();
            }
        }

        if (IsCustomDtoObject(shape) && !fragment.ContainsKey("$ref"))
        {
            var defName = SanitizeTypeIdentifier(shape.Type);
            if (!sharedDefs.ContainsKey(defName))
                sharedDefs[defName] = fragment;

            fragment = new JsonObject
            {
                ["$ref"] = $"#/$defs/{defName}"
            };
        }

        if (allowNull && !SchemaAlreadyAllowsNull(fragment))
        {
            return new JsonObject
            {
                ["anyOf"] = new JsonArray(fragment, new JsonObject { ["type"] = "null" })
            };
        }

        return fragment;
    }

    private static bool SchemaAlreadyAllowsNull(JsonObject schema)
    {
        if (schema.TryGetPropertyValue("type", out var typeNode))
        {
            if (typeNode is JsonValue val && val.TryGetValue<string>(out var s) && s == "null")
                return true;
            if (typeNode is JsonArray arr && arr.Any(n => n is JsonValue v && v.TryGetValue<string>(out var item) && item == "null"))
                return true;
        }

        if (schema.TryGetPropertyValue("anyOf", out var anyOfNode) && anyOfNode is JsonArray anyOf)
            return anyOf.OfType<JsonObject>().Any(SchemaAlreadyAllowsNull);

        return false;
    }

    private static void CollectCustomShapes(ITypeShape shape, HashSet<Type> visited, List<ITypeShape> ordered)
    {
        switch (shape)
        {
            case IOptionalTypeShape opt:
                CollectCustomShapes(opt.ElementType, visited, ordered);
                return;
            case IDictionaryTypeShape dict:
                CollectCustomShapes(dict.KeyType, visited, ordered);
                CollectCustomShapes(dict.ValueType, visited, ordered);
                return;
            case IEnumerableTypeShape seq when shape.Type != typeof(string) && shape.Type != typeof(byte[]):
                CollectCustomShapes(seq.ElementType, visited, ordered);
                return;
            case IEnumTypeShape enumShape:
                if (visited.Add(enumShape.Type))
                    ordered.Add(enumShape);
                return;
            case IUnionTypeShape unionShape:
                if (!visited.Add(unionShape.Type))
                    return;
                foreach (var unionCase in unionShape.UnionCases)
                {
                    visited.Add(unionCase.UnionCaseType.Type);
                    if (unionCase.UnionCaseType is IObjectTypeShape caseObj)
                    {
                        foreach (var prop in caseObj.Properties)
                            CollectCustomShapes(prop.PropertyType, visited, ordered);
                    }
                }
                ordered.Add(unionShape);
                return;
            case IObjectTypeShape obj when IsCustomDtoObject(obj):
                if (!visited.Add(obj.Type))
                    return;
                foreach (var prop in obj.Properties)
                    CollectCustomShapes(prop.PropertyType, visited, ordered);
                ordered.Add(obj);
                return;
        }
    }

    private static bool IsCustomDtoObject(ITypeShape shape)
    {
        if (shape is not IObjectTypeShape)
            return false;

        var t = shape.Type;
        if (t.IsPrimitive || t == typeof(string) || t == typeof(decimal) || t == typeof(object) ||
            t == typeof(Guid) || t == typeof(Uri) || t == typeof(Version) ||
            t == typeof(DateTime) || t == typeof(DateTimeOffset) || t == typeof(TimeSpan) ||
            t == typeof(DateOnly) || t == typeof(TimeOnly) || t == typeof(Unit) ||
            typeof(JsonNode).IsAssignableFrom(t) || t == typeof(JsonElement) || t == typeof(JsonDocument))
        {
            return false;
        }

        return true;
    }

    private static void EmitEnumDeclaration(StringBuilder sb, IEnumTypeShape enumShape)
    {
        if (enumShape.IsFlags)
            sb.AppendLine("[Flags]");
        var enumName = SanitizeTypeIdentifier(enumShape.Type);
        sb.AppendLine($"public enum {enumName}");
        sb.AppendLine("{");
        var names = Enum.GetNames(enumShape.Type);
        for (var i = 0; i < names.Length; i++)
        {
            var comma = i < names.Length - 1 ? "," : string.Empty;
            sb.AppendLine($"    {names[i]}{comma}");
        }
        sb.AppendLine("}");
    }

    private static void EmitUnionDeclaration(StringBuilder sb, IUnionTypeShape unionShape)
    {
        var baseName = SanitizeTypeIdentifier(unionShape.Type);
        sb.AppendLine("[GenerateShape]");
        foreach (var unionCase in unionShape.UnionCases)
        {
            var caseTypeName = SanitizeTypeIdentifier(unionCase.UnionCaseType.Type);
            sb.AppendLine($"[DerivedTypeShape(typeof({caseTypeName}), Name = \"{EscapeCSharpString(unionCase.Name)}\")]");
        }
        sb.AppendLine($"public abstract partial record {baseName};");
        foreach (var unionCase in unionShape.UnionCases)
        {
            if (unionCase.UnionCaseType is IObjectTypeShape caseObj)
            {
                sb.AppendLine();
                EmitRecordDeclaration(sb, caseObj, baseName);
            }
        }
    }

    private static void EmitRecordDeclaration(StringBuilder sb, IObjectTypeShape objShape, string? baseTypeName)
    {
        var typeName = SanitizeTypeIdentifier(objShape.Type);
        sb.AppendLine("[GenerateShape]");

        var members = new List<string>();
        foreach (var prop in objShape.Properties)
        {
            if (!prop.HasGetter || !prop.IsGetterPublic)
                continue;

            var nullable = !prop.IsGetterNonNullable && !prop.PropertyType.Type.IsValueType;
            members.Add($"{FormatCSharpType(prop.PropertyType, nullable)} {prop.Name}");
        }

        var inheritance = baseTypeName is not null ? $" : {baseTypeName}" : string.Empty;
        if (members.Count == 0)
            sb.AppendLine($"public sealed partial record {typeName}{inheritance};");
        else
            sb.AppendLine($"public sealed partial record {typeName}({string.Join(", ", members)}){inheritance};");
    }

    public static string FormatCSharpType(ITypeShape shape, bool nullable)
    {
        var core = shape switch
        {
            IOptionalTypeShape opt => FormatCSharpType(opt.ElementType, nullable: false) + "?",
            _ when shape.Type == typeof(bool) => "bool",
            _ when shape.Type == typeof(byte) => "byte",
            _ when shape.Type == typeof(sbyte) => "sbyte",
            _ when shape.Type == typeof(short) => "short",
            _ when shape.Type == typeof(ushort) => "ushort",
            _ when shape.Type == typeof(int) => "int",
            _ when shape.Type == typeof(uint) => "uint",
            _ when shape.Type == typeof(long) => "long",
            _ when shape.Type == typeof(ulong) => "ulong",
            _ when shape.Type == typeof(float) => "float",
            _ when shape.Type == typeof(double) => "double",
            _ when shape.Type == typeof(decimal) => "decimal",
            _ when shape.Type == typeof(char) => "char",
            _ when shape.Type == typeof(string) => "string",
            _ when shape.Type == typeof(byte[]) => "byte[]",
            _ when shape.Type == typeof(object) => "object",
            _ when shape.Type == typeof(Unit) => "void",
            IDictionaryTypeShape dict =>
                $"IReadOnlyDictionary<{FormatCSharpType(dict.KeyType, false)}, {FormatCSharpType(dict.ValueType, false)}>",
            IEnumerableTypeShape { IsAsyncEnumerable: true } asyncSeq =>
                $"IAsyncEnumerable<{FormatCSharpType(asyncSeq.ElementType, false)}>",
            IEnumerableTypeShape seq =>
                $"IReadOnlyList<{FormatCSharpType(seq.ElementType, false)}>",
            _ => SanitizeTypeIdentifier(shape.Type)
        };

        if (nullable && !core.EndsWith('?') && core != "void")
            return core + "?";

        return core;
    }

    private static JsonNode? CreateSampleJsonNode(ITypeShape shape, HashSet<Type> visited)
    {
        var t = shape.Type;
        if (t == typeof(string)) return string.Empty;
        if (t == typeof(bool)) return false;
        if (t == typeof(int) || t == typeof(long) || t == typeof(short) || t == typeof(byte) ||
            t == typeof(uint) || t == typeof(ulong) || t == typeof(ushort) || t == typeof(sbyte))
            return 0;
        if (t == typeof(float) || t == typeof(double) || t == typeof(decimal))
            return 0;
        if (t == typeof(Guid)) return Guid.Empty.ToString();
        if (t == typeof(DateTimeOffset) || t == typeof(DateTime)) return "2026-01-01T00:00:00Z";

        switch (shape)
        {
            case IOptionalTypeShape:
                return null;
            case IEnumTypeShape enumShape:
                var names = Enum.GetNames(enumShape.Type);
                return names.Length > 0 ? names[0] : 0;
            case IDictionaryTypeShape:
                return new JsonObject();
            case IEnumerableTypeShape:
                return new JsonArray();
            case IObjectTypeShape obj when IsCustomDtoObject(obj):
                if (!visited.Add(t))
                    return null;
                try
                {
                    var sampleObj = new JsonObject();
                    foreach (var prop in obj.Properties)
                    {
                        if (prop.HasGetter && prop.IsGetterPublic)
                            sampleObj[prop.Name] = CreateSampleJsonNode(prop.PropertyType, visited);
                    }
                    return sampleObj;
                }
                finally
                {
                    visited.Remove(t);
                }
            default:
                return null;
        }
    }

    private static JsonNode? TryConvertValueToJsonNode(object? value)
    {
        if (value is null)
            return null;

        try
        {
            return JsonSerializer.SerializeToNode(value, JsonOptions);
        }
        catch
        {
            return value.ToString();
        }
    }

    private static bool TryGetPropertyCaseInsensitive(JsonElement obj, string name, out JsonElement value)
    {
        if (obj.TryGetProperty(name, out value))
            return true;

        foreach (var prop in obj.EnumerateObject())
        {
            if (string.Equals(prop.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                value = prop.Value;
                return true;
            }
        }

        value = default;
        return false;
    }

    private static string FormatCSharpLiteral(object? value, Type parameterType)
    {
        if (value is null)
            return parameterType.IsValueType && Nullable.GetUnderlyingType(parameterType) is null ? "default" : "null";

        return value switch
        {
            bool b => b ? "true" : "false",
            string s => $"\"{EscapeCSharpString(s)}\"",
            char c => $"'{c}'",
            float f => f.ToString(CultureInfo.InvariantCulture) + "f",
            double d => d.ToString(CultureInfo.InvariantCulture),
            decimal m => m.ToString(CultureInfo.InvariantCulture) + "m",
            int or uint or long or ulong or short or ushort or byte or sbyte =>
                Convert.ToString(value, CultureInfo.InvariantCulture) ?? "0",
            _ when parameterType.IsEnum => $"{SanitizeTypeIdentifier(parameterType)}.{value}",
            _ => "default"
        };
    }

    private static string SanitizeTypeIdentifier(Type type)
    {
        var name = type.Name;
        var tick = name.IndexOf('`');
        if (tick >= 0)
            name = name[..tick];
        return name;
    }

    private static string ToPascalIdentifier(string raw)
    {
        var sb = new StringBuilder(raw.Length);
        bool upperNext = true;
        foreach (var ch in raw)
        {
            if (char.IsLetterOrDigit(ch))
            {
                sb.Append(upperNext ? char.ToUpperInvariant(ch) : ch);
                upperNext = false;
            }
            else
            {
                upperNext = true;
            }
        }

        return sb.Length == 0 ? "Brokered" : sb.ToString();
    }

    private static string? NormalizeDescription(string? text) =>
        string.IsNullOrWhiteSpace(text) ? null : text.Trim();

    private static string EscapeXmlDoc(string text) =>
        text.Replace("&", "&amp;", StringComparison.Ordinal)
            .Replace("<", "&lt;", StringComparison.Ordinal)
            .Replace(">", "&gt;", StringComparison.Ordinal);

    private static string EscapeCSharpString(string text) =>
        text.Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("\"", "\\\"", StringComparison.Ordinal);
}
