using System.Collections.Frozen;
using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Reflection;
using System.Runtime.Loader;
using Linguini.Bundle;
using Linguini.Bundle.Builder;
using Linguini.Bundle.Errors;
using Linguini.Shared.Types.Bundle;
using Linguini.Syntax.Ast;
using Linguini.Syntax.Parser;
using Microsoft.Extensions.Logging;
using Noqaro.Extensibility;
using R3;

namespace Noqaro.Kernel.Localization;

public static class ScopedLocalizationExtensions
{
    extension(ILocalization localization)
    {
        public string this[ScopedLocalizationKey key] =>
            localization is LocalizationService service
                ? service[key]
                : (key.Key.IsInitialized ? localization[key.Key] : string.Empty);

        public string Format(ScopedLocalizationKey key, params ReadOnlySpan<(string Name, FluentArg Value)> args) =>
            localization is LocalizationService service
                ? service.Format(key, args)
                : (key.Key.IsInitialized ? localization.Format(key.Key, args) : string.Empty);

        public bool TryFormat(
            ScopedLocalizationKey key,
            ReadOnlySpan<(string Name, FluentArg Value)> args,
            [NotNullWhen(true)] out string? result)
        {
            if (localization is LocalizationService service)
                return service.TryFormat(key, args, out result);

            if (key.Key.IsInitialized)
                return localization.TryFormat(key.Key, args, out result);

            result = null;
            return false;
        }

        public string Resolve(ExtensionId owner, LocalizedText text) => text switch
        {
            LocalizationKey key when key.IsInitialized => localization[new ScopedLocalizationKey(owner, key)],
            string literal => literal,
            LocalizationKey or null => string.Empty
        };
    }
}

public sealed class LocalizationService(ILogger<LocalizationService> logger) : ILocalization, IDisposable
{
    private sealed record LocalizationSnapshot(
        LocalePreference Preference,
        string ActiveLocale,
        CultureInfo ActiveCulture,
        FrozenDictionary<ExtensionId, ImmutableArray<IReadBundle>> OwnerBundles,
        FrozenDictionary<string, ExtensionId> AssemblyOwners,
        FrozenDictionary<AssemblyLoadContext, ExtensionId> LoadContextOwners);

    private sealed class OwnerLocaleComparer : IEqualityComparer<(ExtensionId Owner, string Locale)>
    {
        public static OwnerLocaleComparer Instance { get; } = new();

        public bool Equals((ExtensionId Owner, string Locale) x, (ExtensionId Owner, string Locale) y) =>
            x.Owner.Equals(y.Owner) &&
            string.Equals(x.Locale, y.Locale, StringComparison.OrdinalIgnoreCase);

        public int GetHashCode((ExtensionId Owner, string Locale) obj) =>
            HashCode.Combine(obj.Owner, StringComparer.OrdinalIgnoreCase.GetHashCode(obj.Locale));
    }

    private sealed class LocaleEntry(string content)
    {
        public string Content { get; } = content;
        public bool IsParsed { get; set; }
        public Resource? Parsed { get; set; }
    }

    private readonly Lock _gate = new();
    private readonly Dictionary<ExtensionId, Dictionary<string, LocaleEntry>> _ownerResources = [];
    private readonly Dictionary<string, ExtensionId> _assemblyOwners = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<AssemblyLoadContext, ExtensionId> _loadContextOwners = [];
    private readonly Dictionary<(ExtensionId Owner, string Locale), FrozenBundle> _bundleCache = new(OwnerLocaleComparer.Instance);
    private readonly Subject<string> _changes = new();
    private readonly SynchronizedReactiveProperty<string> _locale = new("en");
    private readonly SynchronizedReactiveProperty<CultureInfo> _culture = new(ResolveSpecificCulture("en"));

    private LocalizationSnapshot _snapshot = new(
        LocalePreference.System,
        "en",
        ResolveSpecificCulture("en"),
        FrozenDictionary<ExtensionId, ImmutableArray<IReadBundle>>.Empty,
        FrozenDictionary<string, ExtensionId>.Empty,
        FrozenDictionary<AssemblyLoadContext, ExtensionId>.Empty);
    private LocalePreference _preference = LocalePreference.System;
    private int _batchDepth;
    private bool _batchDirty;
    private int _disposed;

    public LocalePreference Preference => Volatile.Read(ref _snapshot).Preference;
    public string Current => Volatile.Read(ref _snapshot).ActiveLocale;
    public ReadOnlyReactiveProperty<CultureInfo> Culture => _culture;
    public ReadOnlyReactiveProperty<string> Locale => _locale;
    public ImmutableArray<SupportedLanguage> SupportedLanguages => Kernel.SupportedLanguages.All;

    public string this[LocalizationKey key] => Format(key);
    public string this[ScopedLocalizationKey key] => Format(key);

    public ILocalization CreateScoped(ExtensionId owner) => new ScopedLocalization(this, owner);

    public IDisposable BindPreference(Observable<LocalePreference> preferenceStream)
    {
        ArgumentNullException.ThrowIfNull(preferenceStream);
        return preferenceStream.Subscribe(ApplyPreference);
    }

    public IDisposable BeginBatchUpdate()
    {
        lock (_gate)
            _batchDepth++;

        return new BatchScope(this);
    }

    public void MountResources(
        ExtensionId owner,
        IReadOnlyDictionary<string, string> ftlByLocale,
        string? assemblyName = null,
        Assembly? assembly = null)
    {
        ArgumentNullException.ThrowIfNull(ftlByLocale);

        var entriesByLocale = new Dictionary<string, LocaleEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (var (localeCode, content) in ftlByLocale)
        {
            if (string.IsNullOrWhiteSpace(localeCode) || content is null)
                continue;

            entriesByLocale[localeCode.Trim()] = new LocaleEntry(content);
        }

        string? notifyTag = null;
        lock (_gate)
        {
            if (!string.IsNullOrWhiteSpace(assemblyName))
                _assemblyOwners[assemblyName.Trim()] = owner;

            if (assembly is not null &&
                AssemblyLoadContext.GetLoadContext(assembly) is { } alc &&
                alc != AssemblyLoadContext.Default)
            {
                _loadContextOwners[alc] = owner;
            }

            if (entriesByLocale.Count == 0)
            {
                _ownerResources.Remove(owner);
                RemoveAssemblyMappingLocked(owner);
            }
            else
            {
                _ownerResources[owner] = entriesByLocale;
            }

            InvalidateOwnerCacheLocked(owner);

            if (_batchDepth > 0)
                _batchDirty = true;
            else
                notifyTag = RebuildActiveChainLocked();
        }

        if (notifyTag is not null)
            NotifyChanged(notifyTag);
    }

    private Resource? EnsureParsedLocked(ExtensionId owner, string localeCode, LocaleEntry entry)
    {
        if (entry.IsParsed)
            return entry.Parsed;

        var resource = LinguiniParser.FromFragment(entry.Content, $"{owner.Value}/{localeCode}.ftl", enableExperimental: false).Parse();
        if (resource.Errors.Count > 0)
        {
            foreach (var err in resource.Errors)
                logger.LogWarning("Fluent parse error in {Owner}/{Locale}.ftl line {Row}: {Message}", owner.Value, localeCode, err.Row, err.Message);
        }

        var filtered = new List<IEntry>(resource.Entries.Count);
        foreach (var astEntry in resource.Entries)
        {
            var id = astEntry switch
            {
                AstMessage m => m.GetId(),
                AstTerm t => t.GetId(),
                _ => null
            };

            if (id is null)
                continue;

            if (!LocalizationKeyGrammar.ValidateEntryId(id, out var reason))
            {
                logger.LogWarning("Rejected localization entry in {Owner}/{Locale}.ftl: {Reason}", owner.Value, localeCode, reason);
                continue;
            }

            filtered.Add(astEntry);
        }

        entry.Parsed = filtered.Count > 0 ? new Resource(filtered, []) : null;
        entry.IsParsed = true;
        return entry.Parsed;
    }

    public void UnmountResources(ExtensionId owner)
    {
        string? notifyTag = null;
        lock (_gate)
        {
            var removed = _ownerResources.Remove(owner);
            RemoveAssemblyMappingLocked(owner);
            if (removed)
            {
                InvalidateOwnerCacheLocked(owner);
                if (_batchDepth > 0)
                    _batchDirty = true;
                else
                    notifyTag = RebuildActiveChainLocked();
            }
        }

        if (notifyTag is not null)
            NotifyChanged(notifyTag);
    }

    public string Format(LocalizationKey key, params ReadOnlySpan<(string Name, FluentArg Value)> args) =>
        TryFormat(key, args, out var result) ? result : (key.IsInitialized ? key.Value : string.Empty);

    public bool TryFormat(
        LocalizationKey key,
        ReadOnlySpan<(string Name, FluentArg Value)> args,
        [NotNullWhen(true)] out string? result)
    {
        if (!key.IsInitialized)
        {
            result = null;
            return false;
        }

        return TryFormatOwner(HostContract.WorkbenchOwner, key.Value, args, out result);
    }

    public string Format(ScopedLocalizationKey key, params ReadOnlySpan<(string Name, FluentArg Value)> args) =>
        TryFormat(key, args, out var result) ? result : (key.Key.IsInitialized ? key.Key.Value : string.Empty);

    public bool TryFormat(
        ScopedLocalizationKey key,
        ReadOnlySpan<(string Name, FluentArg Value)> args,
        [NotNullWhen(true)] out string? result)
    {
        if (!key.IsInitialized)
        {
            result = null;
            return false;
        }

        return TryFormatOwner(key.Owner, key.Key.Value, args, out result);
    }

    public bool TryFormatForResource(
        LocalizedResourceKey resourceKey,
        ReadOnlySpan<(string Name, FluentArg Value)> args,
        [NotNullWhen(true)] out string? result)
    {
        if (!LocalizationKeyGrammar.IsValidLookupKey(resourceKey.Key))
        {
            result = null;
            return false;
        }

        var snapshot = Volatile.Read(ref _snapshot);
        ExtensionId owner;
        if (string.IsNullOrWhiteSpace(resourceKey.AssemblyName))
        {
            owner = resourceKey.FallbackAssembly is { } fallbackAsm &&
                    TryResolveAssemblyOwner(snapshot, fallbackAsm, out var fallbackOwner)
                ? fallbackOwner
                : HostContract.WorkbenchOwner;
        }
        else if (!snapshot.AssemblyOwners.TryGetValue(resourceKey.AssemblyName.Trim(), out owner))
        {
            if (resourceKey.FallbackAssembly is not { } fallbackAsm ||
                !TryResolveAssemblyOwner(snapshot, fallbackAsm, out owner))
            {
                result = null;
                return false;
            }
        }

        return TryFormatSnapshot(snapshot, owner, resourceKey.Key, args, out result);
    }

    public bool TryFormatForAssembly(
        string? assemblyName,
        string key,
        ReadOnlySpan<(string Name, FluentArg Value)> args,
        [NotNullWhen(true)] out string? result) =>
        TryFormatForResource(new LocalizedResourceKey(assemblyName, key), args, out result);

    private static bool TryResolveAssemblyOwner(
        LocalizationSnapshot snapshot,
        Assembly assembly,
        out ExtensionId owner)
    {
        if (assembly.GetName().Name is { Length: > 0 } asmName &&
            snapshot.AssemblyOwners.TryGetValue(asmName, out owner))
        {
            return true;
        }

        if (AssemblyLoadContext.GetLoadContext(assembly) is { } alc &&
            snapshot.LoadContextOwners.TryGetValue(alc, out owner))
        {
            return true;
        }

        owner = default;
        return false;
    }

    private bool TryFormatOwner(
        ExtensionId owner,
        string localKey,
        ReadOnlySpan<(string Name, FluentArg Value)> args,
        [NotNullWhen(true)] out string? result) =>
        TryFormatSnapshot(Volatile.Read(ref _snapshot), owner, localKey, args, out result);

    private bool TryFormatSnapshot(
        LocalizationSnapshot snapshot,
        ExtensionId owner,
        string localKey,
        ReadOnlySpan<(string Name, FluentArg Value)> args,
        [NotNullWhen(true)] out string? result)
    {
        if (!snapshot.OwnerBundles.TryGetValue(owner, out var bundles) || bundles.IsDefaultOrEmpty)
        {
            result = null;
            return false;
        }

        var argDict = BuildArgDictionary(args, snapshot.ActiveCulture);
        foreach (var bundle in bundles)
        {
            if (bundle.TryGetAttrMessage(localKey, argDict, out var errors, out var msg))
            {
                LogFormatErrors(owner, localKey, errors);
                if (msg is not null)
                {
                    result = msg;
                    return true;
                }
            }
        }

        result = null;
        return false;
    }

    public IDisposable Subscribe(Action<string> onNext, bool emitCurrent = true)
    {
        ArgumentNullException.ThrowIfNull(onNext);

        var subscription = _changes.Subscribe(tag => InvokeSubscriberSafe(onNext, tag));
        if (emitCurrent)
            InvokeSubscriberSafe(onNext, Current);

        return subscription;
    }

    public void ApplyPreference(LocalePreference preference)
    {
        string? notifyTag = null;
        lock (_gate)
        {
            _preference = preference;
            if (_batchDepth > 0)
                _batchDirty = true;
            else
                notifyTag = RebuildActiveChainLocked();
        }

        if (notifyTag is not null)
            NotifyChanged(notifyTag);
    }

    private void EndBatchUpdate()
    {
        string? notifyTag = null;
        lock (_gate)
        {
            if (_batchDepth > 0)
                _batchDepth--;

            if (_batchDepth == 0 && _batchDirty)
            {
                _batchDirty = false;
                notifyTag = RebuildActiveChainLocked();
            }
        }

        if (notifyTag is not null)
            NotifyChanged(notifyTag);
    }

    private string RebuildActiveChainLocked()
    {
        var requestedTag = _preference.IsSystem
            ? CultureInfo.CurrentUICulture.Name
            : _preference.Value;

        var requestedChain = Kernel.SupportedLanguages.ResolveRequestedChain(requestedTag);
        var globalAvailableTags = CollectAvailableLocalesLocked();
        var globalOrder = ResolveLocaleChain(requestedChain, globalAvailableTags);
        var activeLocale = globalOrder.Count > 0 ? globalOrder[0] : requestedChain[0];

        var ownerBundles = new Dictionary<ExtensionId, ImmutableArray<IReadBundle>>(_ownerResources.Count);
        foreach (var (owner, map) in _ownerResources)
        {
            var ownerOrder = ResolveLocaleChain(requestedChain, map.Keys);
            if (ownerOrder.Count == 0)
                continue;

            var builder = ImmutableArray.CreateBuilder<IReadBundle>(ownerOrder.Count);
            foreach (var localeCode in ownerOrder)
            {
                if (!map.TryGetValue(localeCode, out var entry))
                    continue;

                var cacheKey = (owner, localeCode);
                if (!_bundleCache.TryGetValue(cacheKey, out var bundle))
                {
                    var res = EnsureParsedLocked(owner, localeCode, entry);
                    if (res is null)
                        continue;

                    bundle = BuildOwnerFrozenBundleLocked(owner, localeCode, res);
                    _bundleCache[cacheKey] = bundle;
                }

                builder.Add(bundle);
            }

            if (builder.Count > 0)
                ownerBundles[owner] = builder.ToImmutable();
        }

        Volatile.Write(
            ref _snapshot,
            new LocalizationSnapshot(
                _preference,
                activeLocale,
                ResolveSpecificCulture(activeLocale),
                ownerBundles.ToFrozenDictionary(),
                _assemblyOwners.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase),
                _loadContextOwners.ToFrozenDictionary()));

        return activeLocale;
    }

    private static List<string> ResolveLocaleChain(
        ImmutableArray<string> requestedChain,
        ICollection<string> availableTags)
    {
        var resolvedOrder = new List<string>();
        if (availableTags.Count == 0)
            return resolvedOrder;

        var availableSet = availableTags as HashSet<string>
            ?? new HashSet<string>(availableTags, StringComparer.OrdinalIgnoreCase);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var tag in requestedChain)
        {
            if (availableSet.Contains(tag) && seen.Add(tag))
                resolvedOrder.Add(tag);
        }

        foreach (var tag in requestedChain)
        {
            var primary = GetPrimarySubtag(tag);
            foreach (var avail in availableSet.Order(StringComparer.OrdinalIgnoreCase))
            {
                if (GetPrimarySubtag(avail).Equals(primary, StringComparison.OrdinalIgnoreCase) && seen.Add(avail))
                    resolvedOrder.Add(avail);
            }
        }

        if (availableSet.Contains(Kernel.SupportedLanguages.DefaultFallbackLocale) &&
            seen.Add(Kernel.SupportedLanguages.DefaultFallbackLocale))
        {
            resolvedOrder.Add(Kernel.SupportedLanguages.DefaultFallbackLocale);
        }

        return resolvedOrder;
    }

    private static string GetPrimarySubtag(string tag)
    {
        var dash = tag.IndexOf('-');
        return dash > 0 ? tag[..dash] : tag;
    }

    private HashSet<string> CollectAvailableLocalesLocked()
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var map in _ownerResources.Values)
        {
            foreach (var locale in map.Keys)
                set.Add(locale);
        }

        return set;
    }

    private FrozenBundle BuildOwnerFrozenBundleLocked(ExtensionId owner, string localeCode, Resource resource)
    {
        var (bundle, errors) = LinguiniBuilder.Builder()
            .Locale(ResolveSpecificCulture(localeCode).Name)
            .AddResources([resource])
            .SetUseIsolating(false)
            .Build();

        if (errors is { Count: > 0 })
        {
            foreach (var err in errors)
                logger.LogWarning("Fluent bundle build warning for {Owner}/{Locale}: {Error}", owner.Value, localeCode, err);
        }

        return bundle.ToFrozenBundle();
    }

    private static CultureInfo ResolveSpecificCulture(string localeCode)
    {
        try
        {
            var culture = CultureInfo.GetCultureInfo(localeCode);
            if (!culture.IsNeutralCulture)
                return culture;

            var specific = CultureInfo.CreateSpecificCulture(culture.Name);
            if (!string.IsNullOrEmpty(specific.Name))
                return specific;
        }
        catch (CultureNotFoundException)
        {
        }

        var fallback = CultureInfo.GetCultureInfo(Kernel.SupportedLanguages.DefaultFallbackLocale);
        return fallback.IsNeutralCulture ? CultureInfo.CreateSpecificCulture(fallback.Name) : fallback;
    }

    private void InvalidateOwnerCacheLocked(ExtensionId owner)
    {
        if (_bundleCache.Count == 0)
            return;

        List<(ExtensionId Owner, string Locale)>? toRemove = null;
        foreach (var key in _bundleCache.Keys)
        {
            if (key.Owner.Equals(owner))
                (toRemove ??= []).Add(key);
        }

        if (toRemove is not null)
        {
            foreach (var key in toRemove)
                _bundleCache.Remove(key);
        }
    }

    private void RemoveAssemblyMappingLocked(ExtensionId owner)
    {
        List<string>? keys = null;
        foreach (var (asm, mappedOwner) in _assemblyOwners)
        {
            if (mappedOwner.Equals(owner))
                (keys ??= []).Add(asm);
        }

        if (keys is not null)
        {
            foreach (var key in keys)
                _assemblyOwners.Remove(key);
        }

        List<AssemblyLoadContext>? alcs = null;
        foreach (var (alc, mappedOwner) in _loadContextOwners)
        {
            if (mappedOwner.Equals(owner))
                (alcs ??= []).Add(alc);
        }

        if (alcs is not null)
        {
            foreach (var alc in alcs)
                _loadContextOwners.Remove(alc);
        }
    }

    private static Dictionary<string, IFluentType>? BuildArgDictionary(
        ReadOnlySpan<(string Name, FluentArg Value)> args,
        CultureInfo activeCulture)
    {
        if (args.IsEmpty)
            return null;

        var argDict = new Dictionary<string, IFluentType>(args.Length, StringComparer.Ordinal);
        foreach (var (name, value) in args)
        {
            argDict[name] = value.Kind switch
            {
                FluentArg.ArgKind.String => (FluentString)(value.TextValue ?? string.Empty),
                FluentArg.ArgKind.Int64 => (FluentNumber)value.Int64Value,
                FluentArg.ArgKind.Double => (FluentNumber)value.DoubleValue,
                FluentArg.ArgKind.DateTimeOffset => (FluentString)value.DateTimeOffsetValue.ToLocalTime().ToString("g", activeCulture),
                _ => FluentNone.None
            };
        }

        return argDict;
    }

    private void LogFormatErrors(ExtensionId owner, string key, IList<FluentError>? errors)
    {
        if (errors is not { Count: > 0 })
            return;

        foreach (var err in errors)
            logger.LogWarning("Fluent format error for '{Owner}/{Key}': {Error}", owner.Value, key, err);
    }

    private void NotifyChanged(string activeTag)
    {
        if (Volatile.Read(ref _disposed) != 0)
            return;

        var activeCulture = Volatile.Read(ref _snapshot).ActiveCulture;
        if (Equals(_culture.CurrentValue, activeCulture))
            _culture.ForceNotify();
        else
            _culture.Value = activeCulture;

        if (string.Equals(_locale.CurrentValue, activeTag, StringComparison.Ordinal))
            _locale.ForceNotify();
        else
            _locale.Value = activeTag;

        _changes.OnNext(activeTag);
    }

    private void InvokeSubscriberSafe(Action<string> callback, string activeTag)
    {
        try
        {
            callback(activeTag);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Localization change subscriber threw an exception.");
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;

        _culture.Dispose();
        _locale.Dispose();
        _changes.Dispose();
        lock (_gate)
        {
            _ownerResources.Clear();
            _assemblyOwners.Clear();
            _loadContextOwners.Clear();
            _bundleCache.Clear();
        }
    }

    private sealed class ScopedLocalization(LocalizationService parent, ExtensionId owner) : ILocalization
    {
        public ReadOnlyReactiveProperty<CultureInfo> Culture => parent.Culture;
        public string this[LocalizationKey key] => Format(key);

        public string Format(LocalizationKey key, params ReadOnlySpan<(string Name, FluentArg Value)> args) =>
            TryFormat(key, args, out var result) ? result : (key.IsInitialized ? key.Value : string.Empty);

        public bool TryFormat(
            LocalizationKey key,
            ReadOnlySpan<(string Name, FluentArg Value)> args,
            [NotNullWhen(true)] out string? result)
        {
            if (!key.IsInitialized)
            {
                result = null;
                return false;
            }

            return parent.TryFormatOwner(owner, key.Value, args, out result);
        }
    }

    private sealed class BatchScope(LocalizationService owner) : IDisposable
    {
        private int _ended;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _ended, 1) == 0)
                owner.EndBatchUpdate();
        }
    }
}
