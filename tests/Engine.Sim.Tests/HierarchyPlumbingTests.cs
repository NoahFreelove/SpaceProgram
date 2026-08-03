using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Engine.Sim;
using Xunit;

namespace Engine.Sim.Tests;

/// <summary>Phase 13b Task 3 (design record B10): CelestialBody/StarSystem's
/// reparent/add/remove plumbing — dumb, chokepoint-only internals that
/// Task 6's <c>BodyTransaction.Commit</c> will drive. NOTHING calls them yet
/// (this task is plumbing only). Reached via reflection, same house pattern
/// as <c>CelestialBodyMutabilityTests</c> / <c>SystemValidationTests</c> — no
/// InternalsVisibleTo, so Engine.Sim stays compile-time sealed from the test
/// assembly.</summary>
public class HierarchyPlumbingTests
{
    // Root star + two branches: "A" has three children in load order
    // (A1, A2, A3) and "B" has one (B1) — enough surface to pin both
    // "detach from the middle of a list" and "reparent across branches".
    private const string BranchingSystemJson = """
        { "name": "Root", "mu": 1.0e20, "radius": 5.0e8,
          "children": [
            { "name": "A", "mu": 1.0e15, "radius": 1.0e7,
              "orbit": { "a": 1.0e10, "e": 0.0, "i": 0, "raan": 0, "argPe": 0,
                         "meanAnomalyAtEpoch": 0, "epoch": 0 },
              "children": [
                { "name": "A1", "mu": 1.0e9, "radius": 1.0e5,
                  "orbit": { "a": 3.0e7, "e": 0.0, "i": 0, "raan": 0, "argPe": 0,
                             "meanAnomalyAtEpoch": 0, "epoch": 0 } },
                { "name": "A2", "mu": 1.0e9, "radius": 1.0e5,
                  "orbit": { "a": 5.0e7, "e": 0.0, "i": 0, "raan": 0, "argPe": 0,
                             "meanAnomalyAtEpoch": 0, "epoch": 0 } },
                { "name": "A3", "mu": 1.0e9, "radius": 1.0e5,
                  "orbit": { "a": 7.0e7, "e": 0.0, "i": 0, "raan": 0, "argPe": 0,
                             "meanAnomalyAtEpoch": 0, "epoch": 0 } }
              ] },
            { "name": "B", "mu": 1.0e15, "radius": 1.0e7,
              "orbit": { "a": 2.0e10, "e": 0.0, "i": 0, "raan": 0, "argPe": 0,
                         "meanAnomalyAtEpoch": 0, "epoch": 0 },
              "children": [
                { "name": "B1", "mu": 1.0e9, "radius": 1.0e5,
                  "orbit": { "a": 3.0e7, "e": 0.0, "i": 0, "raan": 0, "argPe": 0,
                             "meanAnomalyAtEpoch": 0, "epoch": 0 } }
              ] }
          ] }
        """;

    private static StarSystem System() => StarSystem.LoadFromJson(BranchingSystemJson);

    // ---- reflection helpers (house pattern; no InternalsVisibleTo) -------

    private static void SetParent(CelestialBody body, CelestialBody? newParent) =>
        Invoke(typeof(CelestialBody), body, "SetParentInternal", newParent);

    private static void DetachChild(CelestialBody parent, CelestialBody child) =>
        Invoke(typeof(CelestialBody), parent, "DetachChildInternal", child);

    private static void AddBody(StarSystem system, CelestialBody body) =>
        Invoke(typeof(StarSystem), system, "AddBodyInternal", body);

    private static void RemoveBody(StarSystem system, CelestialBody body) =>
        Invoke(typeof(StarSystem), system, "RemoveBodyInternal", body);

    private static void Invoke(Type type, object target, string methodName, object? arg)
    {
        MethodInfo method = type.GetMethod(methodName, BindingFlags.NonPublic | BindingFlags.Instance)
            ?? throw new InvalidOperationException($"{methodName} not found.");
        method.Invoke(target, [arg]);
    }

    // ---- SetParentInternal ------------------------------------------------

    [Fact]
    public void SetParentInternal_MovesBodyBetweenBranches_UpdatesBothListsAndParent()
    {
        StarSystem sys = System();
        CelestialBody a = sys["A"];
        CelestialBody b = sys["B"];
        CelestialBody a2 = sys["A2"];

        Assert.Same(a, a2.Parent);
        Assert.Equal(["A1", "A2", "A3"], a.Children.Select(c => c.Name));
        Assert.Equal(["B1"], b.Children.Select(c => c.Name));

        SetParent(a2, b);

        Assert.Same(b, a2.Parent);
        Assert.Equal(["A1", "A3"], a.Children.Select(c => c.Name));    // removed, survivors' order preserved
        Assert.Equal(["B1", "A2"], b.Children.Select(c => c.Name));   // order-preserving append
    }

    // Fix round 1 (task review, Important finding): a same-parent call must
    // be a GUARANTEED no-op, not "remove + re-append" (which would silently
    // move the MIDDLE child to the end). Task 6's transaction is expected to
    // call SetParentInternal unconditionally for every recomputed body,
    // including the common case where the parent didn't change.
    [Fact]
    public void SetParentInternal_SameParent_IsATrueNoOp_MiddleChildOrderUnchanged()
    {
        StarSystem sys = System();
        CelestialBody a = sys["A"];
        CelestialBody a2 = sys["A2"];   // the MIDDLE of [A1, A2, A3]

        SetParent(a2, a);

        Assert.Same(a, a2.Parent);
        Assert.Equal(["A1", "A2", "A3"], a.Children.Select(c => c.Name));   // bit-unchanged, NOT [A1, A3, A2]
    }

    [Fact]
    public void SetParentInternal_NullToParent_AttachesARootlessBody()
    {
        StarSystem sys = System();
        CelestialBody a = sys["A"];
        CelestialBody b = sys["B"];
        CelestialBody a1 = sys["A1"];

        // Make a1 rootless first (DetachChildInternal only fixes the
        // parent's list side — Parent itself is still `a` until told
        // otherwise, per SetParentInternal's own doc comment).
        DetachChild(a, a1);
        SetParent(a1, null);
        Assert.Null(a1.Parent);
        Assert.DoesNotContain(a1, a.Children);

        SetParent(a1, b);

        Assert.Same(b, a1.Parent);
        Assert.Equal(["B1", "A1"], b.Children.Select(c => c.Name));
    }

    [Fact]
    public void SetParentInternal_ParentToNull_MakesBodyRootless()
    {
        StarSystem sys = System();
        CelestialBody a = sys["A"];
        CelestialBody a2 = sys["A2"];

        SetParent(a2, null);

        Assert.Null(a2.Parent);
        Assert.Equal(["A1", "A3"], a.Children.Select(c => c.Name));
    }

    // ---- DetachChildInternal -----------------------------------------------

    [Fact]
    public void DetachChildInternal_RemovesFromMiddle_PreservesOrderOfSurvivors()
    {
        StarSystem sys = System();
        CelestialBody a = sys["A"];
        CelestialBody a2 = sys["A2"];

        DetachChild(a, a2);

        Assert.Equal(["A1", "A3"], a.Children.Select(c => c.Name));
        // List-side only: a2's own Parent pointer is untouched.
        Assert.Same(a, a2.Parent);
    }

    // ---- AddBodyInternal / RemoveBodyInternal ------------------------------

    [Fact]
    public void AddRemoveBodyInternal_RoundTripThroughTheIndexer()
    {
        StarSystem sys = System();
        CelestialBody a3 = sys["A3"];   // a leaf: no children of its own

        RemoveBody(sys, a3);
        Assert.Throws<KeyNotFoundException>(() => sys["A3"]);
        Assert.DoesNotContain(sys.Bodies, body => body.Name == "A3");

        AddBody(sys, a3);
        Assert.Same(a3, sys["A3"]);
        Assert.Contains(sys.Bodies, body => body.Name == "A3");
    }

    [Fact]
    public void AddBodyInternal_DuplicateName_Throws()
    {
        StarSystem sys = System();

        TargetInvocationException wrapped = Assert.Throws<TargetInvocationException>(
            () => AddBody(sys, sys["A"]));

        Assert.IsType<ArgumentException>(wrapped.InnerException);
        Assert.Contains("'A'", wrapped.InnerException!.Message);
    }

    [Fact]
    public void RemoveBodyInternal_BodyStillHasChildren_ThrowsBackstop()
    {
        StarSystem sys = System();
        CelestialBody a = sys["A"];   // still has A1, A2, A3 attached

        TargetInvocationException wrapped = Assert.Throws<TargetInvocationException>(
            () => RemoveBody(sys, a));

        Assert.IsType<InvalidOperationException>(wrapped.InnerException);
        Assert.Contains("'A'", wrapped.InnerException!.Message);
    }

    // ---- visibility ---------------------------------------------------------

    [Fact]
    public void Parent_HasPrivateSetter_NotPublic()
    {
        PropertyInfo property = typeof(CelestialBody).GetProperty("Parent")
            ?? throw new InvalidOperationException("Parent property not found.");
        Assert.Null(property.GetSetMethod(nonPublic: false));
        MethodInfo? privateSetter = property.GetSetMethod(nonPublic: true);
        Assert.True(privateSetter is not null, "Parent has no setter at all.");
        Assert.True(privateSetter!.IsPrivate,
            $"Parent's setter must be private, was {privateSetter.Attributes}.");
    }

    [Fact]
    public void Mutators_AreInternal_NotPublic()
    {
        (Type Type, string Name)[] mutators =
        [
            (typeof(CelestialBody), "SetParentInternal"),
            (typeof(CelestialBody), "DetachChildInternal"),
            (typeof(StarSystem), "AddBodyInternal"),
            (typeof(StarSystem), "RemoveBodyInternal"),
        ];
        foreach ((Type type, string name) in mutators)
        {
            MethodInfo? method = type.GetMethod(name, BindingFlags.NonPublic | BindingFlags.Instance);
            Assert.True(method is not null, $"{name} not found (internal, non-public instance).");
            Assert.True(method!.IsAssembly, $"{name} must be internal (IsAssembly), was {method.Attributes}.");
        }
    }
}
