using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.InteropServices;
using Game.Client;
using Xunit;

namespace Game.Tests;

/// <summary>Looks through everything we ship for what could lead out of the game. A mod can only ever do what our own code does with it,
/// so what is not in our code is out of its reach too. Whoever adds one of these has to come by here and say why.</summary>
public sealed class NothingToReachTests
{
    private const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance | BindingFlags.DeclaredOnly;
    private static readonly Dictionary<short, OpCode> Codes = typeof(OpCodes).GetFields(BindingFlags.Public | BindingFlags.Static).Select(f => (OpCode)f.GetValue(null)!).ToDictionary(c => c.Value);
    private static IEnumerable<Assembly> Ours => Directory.EnumerateFiles(AppContext.BaseDirectory, "*.dll").Select(Path.GetFileNameWithoutExtension)
        .Where(n => n is "SpaceProgram" || (n!.StartsWith("Game.", StringComparison.Ordinal) || n.StartsWith("Engine.", StringComparison.Ordinal)) && !n.EndsWith(".Tests", StringComparison.Ordinal)).Select(n => Assembly.Load(n!));
    private static IEnumerable<MethodBase> Methods(Assembly assembly) => assembly.GetTypes().SelectMany(t => t.GetMethods(All).Concat<MethodBase>(t.GetConstructors(All)));

    /// <summary>Everything a method calls, creates or points to.</summary>
    private static IEnumerable<MethodBase> Calls(MethodBase method)
    {
        if (method.GetMethodBody()?.GetILAsByteArray() is not { } il) yield break;
        var types = method.DeclaringType is { IsGenericType: true } t ? t.GetGenericArguments() : null; var own = method.IsGenericMethod ? method.GetGenericArguments() : null;
        for (int i = 0; i < il.Length;)
        {
            var code = Codes[il[i] == 0xFE ? (short)(0xFE00 | il[i + 1]) : il[i]]; i += code.Size;
            if (code.OperandType is OperandType.InlineMethod && method.Module.ResolveMethod(BitConverter.ToInt32(il, i), types, own) is { } called) yield return called;
            i += code.OperandType switch
            {
                OperandType.InlineNone => 0, OperandType.ShortInlineBrTarget or OperandType.ShortInlineI or OperandType.ShortInlineVar => 1, OperandType.InlineVar => 2,
                OperandType.InlineI8 or OperandType.InlineR => 8, OperandType.InlineSwitch => 4 + 4 * BitConverter.ToInt32(il, i), _ => 4,
            };
        }
    }

    /// <summary>What a call leads to, or null when it stays inside.</summary>
    private static string? WayOut(MethodBase called)
    {
        string type = called.DeclaringType?.FullName ?? "", name = called.Name;
        if (type is "System.Diagnostics.Process" && name == "Start" || type is "System.Diagnostics.ProcessStartInfo" && name == ".ctor") return "starts a program";
        if (type.StartsWith("System.Net.", StringComparison.Ordinal)) return "reaches the network";
        if (type is "System.Reflection.Assembly" && name.Contains("Load", StringComparison.Ordinal) || type.StartsWith("System.Runtime.Loader.", StringComparison.Ordinal) || type.StartsWith("System.Reflection.Emit.", StringComparison.Ordinal)
            || type is "System.Activator" && name == "CreateInstanceFrom" || type is "System.AppDomain" && (name.StartsWith("Load", StringComparison.Ordinal) || name.StartsWith("ExecuteAssembly", StringComparison.Ordinal) || name.StartsWith("CreateInstance", StringComparison.Ordinal))
            || type is "System.Runtime.InteropServices.NativeLibrary") return "loads code";
        return null;
    }
    private static string[] WaysOut(IEnumerable<MethodBase> methods) => methods.SelectMany(m => Calls(m).Select(WayOut).Where(w => w is not null).Distinct().Select(w => $"{m.DeclaringType!.FullName}.{m.Name} {w}")).Order(StringComparer.Ordinal).ToArray();

    [Fact]
    public void OnlyTwoPlacesStartAProgramAndNothingElseLeadsOut()
    {
        var ours = Ours.ToArray(); Assert.Contains(typeof(Program).Assembly, ours); Assert.True(ours.Length >= 6);
        Assert.Equal([
            "Game.Client.Restart.From starts a program",        // the game itself, with the options it was started with
            "Game.Client.StartProblem.Dialog starts a program", // the desktop's own message box, when there is no window to say it in
        ], WaysOut(ours.SelectMany(Methods)));
        // It takes the folder of the game from its tests. In the game there is one who calls it, and that one always means this game.
        Assert.Equal(["Now"], ours.SelectMany(Methods).Where(m => Calls(m).Any(c => c.DeclaringType == typeof(Restart) && c.Name == nameof(Restart.From))).Select(m => m.Name));
    }

    [Fact]
    public void OnlyTheseFunctionsOfTheSystemAreCalledDirectly() => Assert.Equal(["libc _exit", "libc close", "libc fsync", "libc link", "libc open", "libc setenv"],
        Ours.SelectMany(Methods).Select(m => m.GetCustomAttribute<DllImportAttribute>()).OfType<DllImportAttribute>().Select(d => $"{d.Value} {d.EntryPoint}").Distinct().Order(StringComparer.Ordinal));

    /// <summary>Never run. What it does has to be noticed, or the test above proves nothing.</summary>
    private static class Culprit
    {
        private static void Browse() => _ = new System.Net.Http.HttpClient();
        private static void Listen() { Func<System.Net.Sockets.TcpClient> later = () => new(); _ = later; }
        private static object Fetch<T>(string file) where T : new() => Assembly.LoadFrom(file);
        private static void Open() { var how = new Func<string, System.Diagnostics.Process?>(System.Diagnostics.Process.Start); _ = how; }
        private static void Behave() => _ = new List<int>().Count;
    }

    [Fact]
    public void WhatLeadsOutIsNoticed()
    {
        string found = string.Join('\n', WaysOut(typeof(NothingToReachTests).GetNestedTypes(All).Where(t => t.Name == "Culprit").SelectMany(t => t.GetNestedTypes(All).Append(t)).SelectMany(t => t.GetMethods(All).Concat<MethodBase>(t.GetConstructors(All)))));
        foreach (string expected in new[] { "Browse reaches the network", "Listen>b__", "Fetch loads code", "Open starts a program" }) Assert.Contains(expected, found); Assert.DoesNotContain("Behave", found);
    }
}
