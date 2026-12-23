using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using Game.Scripting;
using Xunit;

namespace Game.Tests;

/// <summary>Looks at the compiled script engine itself. What it does not refer to it cannot use, however wrong the rest of it may be.</summary>
public class ScriptWallTests
{
    // Everything of .NET that the engine may touch. Think twice before adding to it: nothing here can open a file or a connection, start a process or a
    // thread, read the clock, find other code by its name, or write to memory that is not its own.
    private static readonly Dictionary<string, string> Allowed = new()
    {
        ["System"] = "Action Action`1 ArgumentException ArgumentOutOfRangeException Array AsyncCallback BitConverter Boolean Byte Char Converter`2 Double Enum Exception "
            + "Func`1 Func`2 Func`3 IAsyncResult IDisposable IEquatable`1 IFormatProvider IndexOutOfRangeException InsufficientExecutionStackException Int16 Int32 Int64 InvalidCastException "
            + "InvalidOperationException Math MemoryExtensions MulticastDelegate NullReferenceException Nullable`1 Object ObsoleteAttribute OverflowException "
            + "ParamArrayAttribute Predicate`1 ReadOnlySpan`1 RuntimeFieldHandle Span`1 String StringComparer StringComparison StringSplitOptions UInt64 ValueTuple`2 "
            + "ValueTuple`3 ValueType",
        ["System.Buffers.Binary"] = "BinaryPrimitives",
        ["System.Collections"] = "IEnumerator",
        ["System.Collections.Generic"] = "CollectionExtensions Dictionary`2 EqualityComparer`1 HashSet`1 IEnumerable`1 IEnumerator`1 IEqualityComparer`1 IReadOnlyCollection`1 "
            + "IReadOnlyDictionary`2 IReadOnlyList`1 KeyValuePair`2 List`1 ReferenceEqualityComparer",
        ["System.Globalization"] = "CultureInfo NumberStyles",
        ["System.Numerics"] = "BitOperations",
        ["System.Reflection"] = "DefaultMemberAttribute",
        ["System.Runtime.CompilerServices"] = "CompilationRelaxationsAttribute CompilerFeatureRequiredAttribute CompilerGeneratedAttribute DefaultInterpolatedStringHandler "
            + "InternalsVisibleToAttribute IsByRefLikeAttribute IsExternalInit IsReadOnlyAttribute NullableAttribute NullableContextAttribute "
            + "ParamCollectionAttribute RefSafetyRulesAttribute RequiredMemberAttribute RuntimeCompatibilityAttribute RuntimeHelpers ScopedRefAttribute "
            + "TupleElementNamesAttribute",
        ["System.Runtime.InteropServices"] = "InAttribute",
        ["System.Runtime.Versioning"] = "TargetFrameworkAttribute",
        ["System.Text"] = "Encoding Rune StringBuilder StringRuneEnumerator",
    };

    private static PEReader Open() => new(File.OpenRead(typeof(ScriptMachine).Assembly.Location));

    [Fact]
    public void TheEngineRefersToNothingDangerous()
    {
        using var file = Open(); var read = file.GetMetadataReader(); var allowed = Allowed.SelectMany(p => p.Value.Split(' ').Select(name => $"{p.Key}.{name}")).ToHashSet(); var used = new HashSet<string>();
        foreach (var handle in read.TypeReferences)
        {
            // A type inside another type comes with that other type, which is in this list as well.
            var type = read.GetTypeReference(handle); if (type.ResolutionScope.Kind == HandleKind.AssemblyReference) used.Add($"{read.GetString(type.Namespace)}.{read.GetString(type.Name)}");
        }
        used.RemoveWhere(name => name.StartsWith("System.Reflection.Assembly") || name.StartsWith("System.Diagnostics.Debugg")); // notes on the file for the reader and the debugger, not code
        Assert.Equal([], used.Except(allowed).Order()); Assert.Equal([], allowed.Except(used).Order()); // what is no longer needed leaves the list

        // Of this one only what fills an array with constants and what asks whether the stack will do.
        var helpers = read.MemberReferences.Select(read.GetMemberReference).Where(m => m.Parent.Kind == HandleKind.TypeReference && read.GetString(read.GetTypeReference((TypeReferenceHandle)m.Parent).Name) == "RuntimeHelpers").Select(m => read.GetString(m.Name));
        Assert.Equal(["EnsureSufficientExecutionStack", "InitializeArray"], helpers.Distinct().Order());
    }

    [Fact]
    public void TheEngineIsOrdinaryCodeAndNeedsNobodyElse()
    {
        using var file = Open(); var read = file.GetMetadataReader(); Assert.All(read.AssemblyReferences, handle => Assert.StartsWith("System.", read.GetString(read.GetAssemblyReference(handle).Name)));
        Assert.All(read.MethodDefinitions.Select(read.GetMethodDefinition), method =>
        {
            Assert.False(method.Attributes.HasFlag(MethodAttributes.PinvokeImpl), read.GetString(method.Name)); Assert.Equal(0, (int)(method.ImplAttributes & (MethodImplAttributes.CodeTypeMask | MethodImplAttributes.Unmanaged)) & (read.GetString(method.Name) is ".ctor" or "Invoke" or "BeginInvoke" or "EndInvoke" ? 0 : -1));
        });
    }

    [Fact]
    public void WhatAScriptCanHoldIsOurs()
    {
        // A value of a script is a number, true, false, nil or one of these. The machine, the host and everything of the game are not among them.
        var all = typeof(ScriptMachine).Assembly.GetTypes().Where(typeof(HeapObject).IsAssignableFrom).ToArray(); Assert.Equal(["Cell", "Closure", "Coroutine", "Function", "HeapObject", "Native", "ScriptString", "Table"], all.Select(t => t.Name).Order());
        Assert.All(all, t => Assert.False(t.IsPublic));
    }
}
