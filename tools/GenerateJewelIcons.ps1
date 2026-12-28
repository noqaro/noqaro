param(
    [string]$IconsRoot = "src/Noqaro.Jewel/Assets/Icons/expui",
    [string]$JewelOutputFile = "src/Noqaro.Jewel/Icons/AllIconsKeys.g.cs",
    [string]$ExtensibilityOutputFile = "src/Noqaro.Extensibility/Icons/IntellijIcons.g.cs"
)

$ErrorActionPreference = "Stop"
$repoRoot = Split-Path -Parent $PSScriptRoot

function Resolve-RepoPath([string]$path) {
    if ([System.IO.Path]::IsPathRooted($path)) { return $path }
    return Join-Path $repoRoot $path
}

$csharpKeywords = [System.Collections.Generic.HashSet[string]]@(
    "abstract","as","base","bool","break","byte","case","catch","char","checked","class","const",
    "continue","decimal","default","delegate","do","double","else","enum","event","explicit","extern",
    "false","finally","fixed","float","for","foreach","goto","if","implicit","in","int","interface",
    "internal","is","lock","long","namespace","new","null","object","operator","out","override",
    "params","private","protected","public","readonly","ref","return","sbyte","sealed","short",
    "sizeof","stackalloc","static","string","struct","switch","this","throw","true","try","typeof",
    "uint","ulong","unchecked","unsafe","ushort","using","virtual","void","volatile","while"
)

function Convert-ToIdentifier([string]$raw) {
    $parts = $raw -split '[^a-zA-Z0-9]+' | Where-Object { $_ -ne '' }
    if ($parts.Count -eq 0) { return "_Icon" }
    $sb = [System.Text.StringBuilder]::new()
    foreach ($p in $parts) {
        $first = $p.Substring(0, 1).ToUpperInvariant()
        $rest = if ($p.Length -gt 1) { $p.Substring(1) } else { "" }
        [void]$sb.Append($first).Append($rest)
    }
    $id = $sb.ToString()
    if ($id[0] -match '[0-9]') { $id = "_$id" }
    return $id
}

function Escape-Keyword([string]$id) {
    if ($csharpKeywords.Contains($id)) { return "@$id" }
    return $id
}

$rootFull = (Resolve-Path (Resolve-RepoPath $IconsRoot)).Path
$allSvg = Get-ChildItem -Path $rootFull -Recurse -File -Filter *.svg
$svgSet = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::OrdinalIgnoreCase)
foreach ($f in $allSvg) {
    $rel = $f.FullName.Substring($rootFull.Length + 1).Replace('\', '/')
    [void]$svgSet.Add($rel)
}

$tree = @{}
$allEntries = [System.Collections.Generic.List[object]]::new()

foreach ($f in ($allSvg | Sort-Object FullName)) {
    $rel = $f.FullName.Substring($rootFull.Length + 1).Replace('\', '/')
    if ($rel -match '_dark\.svg$' -or $rel -match '@\dx') { continue }

    $darkCandidate = $rel -replace '\.svg$', '_dark.svg'
    $hasDark = $svgSet.Contains($darkCandidate)

    $segments = $rel -split '/'
    $fileName = $segments[-1]
    $baseName = [System.IO.Path]::GetFileNameWithoutExtension($fileName)
    $dirSegments = if ($segments.Count -gt 1) { $segments[0..($segments.Count - 2)] } else { @() }

    $node = $tree
    foreach ($seg in $dirSegments) {
        $className = Convert-ToIdentifier $seg
        if (-not $node.ContainsKey($className)) {
            $node[$className] = @{ "__icons" = [System.Collections.Generic.List[object]]::new() }
        }
        $node = $node[$className]
    }
    if (-not $node.ContainsKey("__icons")) {
        $node["__icons"] = [System.Collections.Generic.List[object]]::new()
    }

    $propName = Convert-ToIdentifier $baseName
    $lightPath = "expui/$rel"
    $darkPath = if ($hasDark) { "expui/$darkCandidate" } else { $null }
    $dirIds = @($dirSegments | ForEach-Object { Convert-ToIdentifier $_ })

    $entry = [PSCustomObject]@{
        PropName = $propName
        LightPath = $lightPath
        DarkPath = $darkPath
        CanonicalId = ($rel -replace '\.svg$', '')
        DirIds = $dirIds
        DirPath = ($dirIds | ForEach-Object { Escape-Keyword $_ }) -join '.'
    }
    $node["__icons"].Add($entry)
    $allEntries.Add($entry)
}

# Assign tree-resolved property names and globally unique enum member names
$usedEnumMembers = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::Ordinal)

function Resolve-TreeNames($node, [string]$currentClassName) {
    $childDirs = $node.Keys | Where-Object { $_ -ne "__icons" } | Sort-Object
    $usedNames = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::Ordinal)
    foreach ($d in $childDirs) { [void]$usedNames.Add($d) }
    if ($currentClassName -ne "") { [void]$usedNames.Add($currentClassName) }

    if ($node.ContainsKey("__icons")) {
        foreach ($icon in ($node["__icons"] | Sort-Object PropName)) {
            $name = $icon.PropName
            while ($usedNames.Contains($name)) {
                $name = "${name}Icon"
            }
            [void]$usedNames.Add($name)

            $rawEnum = if ($icon.DirIds.Count -gt 0) {
                ($icon.DirIds -join '_') + '_' + $name
            } else {
                $name
            }
            $enumName = $rawEnum
            $suffix = 2
            while (-not $usedEnumMembers.Add($enumName)) {
                $enumName = "${rawEnum}_${suffix}"
                $suffix++
            }

            $icon | Add-Member -NotePropertyName ResolvedName -NotePropertyValue (Escape-Keyword $name) -Force
            $icon | Add-Member -NotePropertyName EnumMemberName -NotePropertyValue (Escape-Keyword $enumName) -Force
        }
    }

    foreach ($d in $childDirs) {
        Resolve-TreeNames $node[$d] $d
    }
}

Resolve-TreeNames $tree "Root"

$orderedEntries = [System.Collections.Generic.List[object]]::new()
function Collect-Ordered($node) {
    if ($node.ContainsKey("__icons")) {
        foreach ($icon in ($node["__icons"] | Sort-Object PropName)) {
            $orderedEntries.Add($icon)
        }
    }
    $childDirs = $node.Keys | Where-Object { $_ -ne "__icons" } | Sort-Object
    foreach ($d in $childDirs) {
        Collect-Ordered $node[$d]
    }
}
Collect-Ordered $tree

for ($i = 0; $i -lt $orderedEntries.Count; $i++) {
    $orderedEntries[$i] | Add-Member -NotePropertyName OneBasedIndex -NotePropertyValue ($i + 1) -Force
}

# 1. Emit Jewel AllIconsKeys.g.cs
$jewelOut = [System.Text.StringBuilder]::new()
[void]$jewelOut.AppendLine("// <auto-generated />")
[void]$jewelOut.AppendLine("// Generated from IntelliJ Platform ExpUI SVG icons (JetBrains/intellij-community, Apache-2.0).")
[void]$jewelOut.AppendLine("#nullable enable")
[void]$jewelOut.AppendLine("")
[void]$jewelOut.AppendLine("namespace Noqaro.Jewel.Icons;")
[void]$jewelOut.AppendLine("")
[void]$jewelOut.AppendLine("public static class AllIconsKeys")
[void]$jewelOut.AppendLine("{")

function Write-JewelNode($node, [int]$indent) {
    $pad = "    " * $indent
    if ($node.ContainsKey("__icons")) {
        foreach ($icon in ($node["__icons"] | Sort-Object PropName)) {
            $name = $icon.ResolvedName
            if ($null -ne $icon.DarkPath) {
                [void]$jewelOut.AppendLine("${pad}public static IconKey $name { get; } = new(`"$($icon.LightPath)`", `"$($icon.DarkPath)`");")
            } else {
                [void]$jewelOut.AppendLine("${pad}public static IconKey $name { get; } = new(`"$($icon.LightPath)`");")
            }
        }
    }

    $childDirs = $node.Keys | Where-Object { $_ -ne "__icons" } | Sort-Object
    foreach ($d in $childDirs) {
        $escapedDir = Escape-Keyword $d
        [void]$jewelOut.AppendLine("")
        [void]$jewelOut.AppendLine("${pad}public static class $escapedDir")
        [void]$jewelOut.AppendLine("${pad}{")
        Write-JewelNode $node[$d] ($indent + 1)
        [void]$jewelOut.AppendLine("${pad}}")
    }
}

Write-JewelNode $tree 1

[void]$jewelOut.AppendLine("")
[void]$jewelOut.AppendLine("    public static IReadOnlyList<IconKey> All { get; } =")
[void]$jewelOut.AppendLine("    [")
foreach ($entry in $orderedEntries) {
    $qual = if ($entry.DirPath -ne "") { "$($entry.DirPath).$($entry.ResolvedName)" } else { $entry.ResolvedName }
    [void]$jewelOut.AppendLine("        $qual,")
}
[void]$jewelOut.AppendLine("    ];")
[void]$jewelOut.AppendLine("")
[void]$jewelOut.AppendLine("    public static IconKey? FromIndex(int oneBasedIndex) =>")
[void]$jewelOut.AppendLine("        (uint)(oneBasedIndex - 1) < (uint)All.Count ? All[oneBasedIndex - 1] : null;")
[void]$jewelOut.AppendLine("}")

$jewelOutPath = Resolve-RepoPath $JewelOutputFile
$jewelDir = Split-Path -Parent $jewelOutPath
New-Item -ItemType Directory -Force -Path $jewelDir | Out-Null
[System.IO.File]::WriteAllText($jewelOutPath, $jewelOut.ToString(), [System.Text.UTF8Encoding]::new($false))

# 2. Emit Extensibility IntellijIcons.g.cs
$extOut = [System.Text.StringBuilder]::new()
[void]$extOut.AppendLine("// <auto-generated />")
[void]$extOut.AppendLine("// Generated from IntelliJ Platform ExpUI SVG icons (https://github.com/JetBrains/intellij-community).")
[void]$extOut.AppendLine("// Copyright (C) 2000-2026 JetBrains s.r.o. and contributors. Licensed under Apache-2.0.")
[void]$extOut.AppendLine("#nullable enable")
[void]$extOut.AppendLine("#pragma warning disable CS1591")
[void]$extOut.AppendLine("")
[void]$extOut.AppendLine("using System.Text.Json.Serialization;")
[void]$extOut.AppendLine("")
[void]$extOut.AppendLine("namespace Noqaro.Extensibility;")
[void]$extOut.AppendLine("")
[void]$extOut.AppendLine("/// <summary>")
[void]$extOut.AppendLine("/// Built-in vector icons from the JetBrains IntelliJ Platform ExpUI icon set (<c>JetBrains/intellij-community</c>, Apache-2.0).")
[void]$extOut.AppendLine("/// Prefer referencing icons via the hierarchical <see cref=`"IntellijIcons`"/> catalog.")
[void]$extOut.AppendLine("/// </summary>")
[void]$extOut.AppendLine("[JsonConverter(typeof(JsonStringEnumConverter<IntellijIcon>))]")
[void]$extOut.AppendLine("public enum IntellijIcon : ushort")
[void]$extOut.AppendLine("{")
foreach ($entry in $orderedEntries) {
    [void]$extOut.AppendLine("    $($entry.EnumMemberName) = $($entry.OneBasedIndex),")
}
[void]$extOut.AppendLine("}")
[void]$extOut.AppendLine("")
[void]$extOut.AppendLine("/// <summary>")
[void]$extOut.AppendLine("/// Hierarchical catalog of JetBrains IntelliJ Platform ExpUI icons (<c>JetBrains/intellij-community</c>, Apache-2.0).")
[void]$extOut.AppendLine("/// Every constant is a compile-time <see cref=`"IntellijIcon`"/> usable in <see cref=`"IconSource`"/>, code, and XAML.")
[void]$extOut.AppendLine("/// </summary>")
[void]$extOut.AppendLine("public static class IntellijIcons")
[void]$extOut.AppendLine("{")

function Write-ExtNode($node, [int]$indent) {
    $pad = "    " * $indent
    if ($node.ContainsKey("__icons")) {
        foreach ($icon in ($node["__icons"] | Sort-Object PropName)) {
            [void]$extOut.AppendLine("${pad}public const IntellijIcon $($icon.ResolvedName) = IntellijIcon.$($icon.EnumMemberName);")
        }
    }

    $childDirs = $node.Keys | Where-Object { $_ -ne "__icons" } | Sort-Object
    foreach ($d in $childDirs) {
        $escapedDir = Escape-Keyword $d
        [void]$extOut.AppendLine("")
        [void]$extOut.AppendLine("${pad}public static class $escapedDir")
        [void]$extOut.AppendLine("${pad}{")
        Write-ExtNode $node[$d] ($indent + 1)
        [void]$extOut.AppendLine("${pad}}")
    }
}

Write-ExtNode $tree 1

[void]$extOut.AppendLine("}")
[void]$extOut.AppendLine("#pragma warning restore CS1591")

$extOutPath = Resolve-RepoPath $ExtensibilityOutputFile
$extDir = Split-Path -Parent $extOutPath
New-Item -ItemType Directory -Force -Path $extDir | Out-Null
[System.IO.File]::WriteAllText($extOutPath, $extOut.ToString(), [System.Text.UTF8Encoding]::new($false))

Write-Host "Generated $($orderedEntries.Count) icons -> $JewelOutputFile & $ExtensibilityOutputFile"
