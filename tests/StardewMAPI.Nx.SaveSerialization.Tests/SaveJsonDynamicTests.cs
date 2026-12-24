using System.Collections.Generic;
using StardewMAPI.Nx.SaveSerialization;
using Xunit;

namespace StardewMAPI.Nx.SaveSerialization.Tests;

/// <summary>
/// Runtime tests for the generic dynamic/reflection codec (SaveJsonDynamic) using the real JsonOut/JsonIn runtime
/// sources linked into the test project: object slots with primitive/enum/collection/struct values, and
/// non-public derived types without a public constructor via a registered plan.
/// </summary>
public sealed class SaveJsonDynamicTests
{
    public enum TestColor : ushort
    {
        Red = 1,
        Green = 2,
        Huge = 65000,
    }

    public class PublicBase
    {
        public int BaseValue;
        public string BaseName = string.Empty;
    }

    /// <summary>Non-public derived type without a public constructor (mirrors a mod save type rejected by C# visibility).</summary>
    internal sealed class HiddenDerived : PublicBase
    {
        private HiddenDerived()
        {
        }

        public static HiddenDerived Create() => new HiddenDerived();

        public int Extra;
        public TestColor Color;
        public List<int> Numbers = new();
        public Dictionary<string, int> Counts = new();
        public Dictionary<int, string> ById = new();
        public string? Note;
        public override string ToString() => $"HiddenDerived({BaseValue},{Extra},{Color},{Numbers.Count},{Note})";
    }

    public sealed class UnplannedThing
    {
        public int X;
        public string Y = string.Empty;
        public List<ushort> Values = new();
    }

    public sealed class OtherPublicThing
    {
        public int Id;
        public string Name = string.Empty;
        public override string ToString() => $"OtherPublicThing({Id},{Name})";
    }

    public struct UnplannedStruct
    {
        public int X;
        public string Y;
        public List<byte> Bytes;
    }

    public sealed class ReadonlyHolder
    {
        public readonly int X;

        public ReadonlyHolder()
        {
            X = 1;
        }
    }

    public sealed class WrapperHolder
    {
        public Netcode.FakeNetString Text = new Netcode.FakeNetString { Value = "init" };
        public readonly Netcode.FakeNetString ReadOnlyText = new Netcode.FakeNetString { Value = "ro" };
    }

    private static SaveJsonTypeSpec Spec(Type t) => new SaveJsonTypeSpec(t.FullName!, t.Assembly.GetName().Name!);

    private static void RegisterPlans()
    {
        if (PlanRegistered)
        {
            return;
        }

        var hidden = typeof(HiddenDerived);
        var baseType = typeof(PublicBase);
        var members = new[]
        {
            new SaveJsonMemberSpec("BaseValue", true, Spec(baseType), Spec(typeof(int)), true, null),
            new SaveJsonMemberSpec("BaseName", true, Spec(baseType), Spec(typeof(string)), true, null),
            new SaveJsonMemberSpec("Extra", true, Spec(hidden), Spec(typeof(int)), true, null),
            new SaveJsonMemberSpec("Color", true, Spec(hidden), Spec(typeof(TestColor)), true, null),
            new SaveJsonMemberSpec("Numbers", true, Spec(hidden), Spec(typeof(List<int>)), true, null),
            new SaveJsonMemberSpec("Counts", true, Spec(hidden), Spec(typeof(Dictionary<string, int>)), true, null),
            new SaveJsonMemberSpec("ById", true, Spec(hidden), Spec(typeof(Dictionary<int, string>)), true, null),
            new SaveJsonMemberSpec("Note", true, Spec(hidden), Spec(typeof(string)), true, null),
        };
        SaveJsonDynamic.RegisterPlan(new SaveJsonTypePlan(
            hidden.FullName!,
            hidden.FullName!,
            hidden.Assembly.GetName().Name!,
            false,
            members));
        PlanRegistered = true;
    }

    private static bool PlanRegistered;

    private static byte[] Serialize(Action<JsonOut> write)
    {
        var w = new JsonOut(256);
        write(w);
        return w.ToArray();
    }

    private static T RoundTrip<T>(T value)
    {
        RegisterPlans();
        byte[] bytes = Serialize(w => SaveJsonDynamic.WriteDynamicValue(w, value));
        var r = new JsonIn(bytes, 0, bytes.Length);
        object? read = SaveJsonDynamic.ReadDynamicValue(r);
        return (T)read!;
    }

    private static object? RoundTripObject(object? value)
    {
        RegisterPlans();
        byte[] bytes = Serialize(w => SaveJsonDynamic.WriteDynamicValue(w, value));
        var r = new JsonIn(bytes, 0, bytes.Length);
        return SaveJsonDynamic.ReadDynamicValue(r);
    }

    [Fact]
    public void DynamicListOfObject_PreservesExactPrimitiveEnumAndDerivedTypes()
    {
        var guid = Guid.NewGuid();
        var when = new DateTime(2026, 12, 24, 1, 2, 3, DateTimeKind.Utc);
        var hidden = HiddenDerived.Create();
        hidden.BaseValue = 7;
        hidden.BaseName = "base";
        hidden.Extra = 42;
        hidden.Color = TestColor.Huge;
        hidden.Numbers = new List<int> { 1, 2, 3 };
        hidden.Note = "héllo";
        var values = new List<object?>
        {
            "text",
            true,
            123,
            (long)1234567890123L,
            (short)-12,
            (ushort)65000,
            (byte)200,
            (sbyte)-5,
            (uint)4000000000u,
            (ulong)18446744073709551615UL,
            1.25f,
            2.5d,
            12.34m,
            'ж',
            guid,
            when,
            TimeSpan.FromMinutes(90),
            TestColor.Huge,
            DayOfWeek.Monday,
            hidden,
            null,
        };

        object? readObject = RoundTripObject(values);
        var read = Assert.IsType<List<object?>>(readObject);
        Assert.Equal(values.Count, read.Count);
        Assert.Equal("text", read[0]);
        Assert.Equal(true, read[1]);
        Assert.Equal(123, read[2]);
        Assert.Equal(1234567890123L, Assert.IsType<long>(read[3]));
        Assert.Equal((short)-12, Assert.IsType<short>(read[4]));
        Assert.Equal((ushort)65000, Assert.IsType<ushort>(read[5]));
        Assert.Equal((byte)200, Assert.IsType<byte>(read[6]));
        Assert.Equal((sbyte)-5, Assert.IsType<sbyte>(read[7]));
        Assert.Equal(4000000000u, Assert.IsType<uint>(read[8]));
        Assert.Equal(ulong.MaxValue, Assert.IsType<ulong>(read[9]));
        Assert.Equal(1.25f, Assert.IsType<float>(read[10]));
        Assert.Equal(2.5d, Assert.IsType<double>(read[11]));
        Assert.Equal(12.34m, Assert.IsType<decimal>(read[12]));
        Assert.Equal('ж', Assert.IsType<char>(read[13]));
        Assert.Equal(guid, Assert.IsType<Guid>(read[14]));
        Assert.Equal(when, Assert.IsType<DateTime>(read[15]));
        Assert.Equal(TimeSpan.FromMinutes(90), Assert.IsType<TimeSpan>(read[16]));
        Assert.Equal(TestColor.Huge, Assert.IsType<TestColor>(read[17]));
        Assert.Equal(DayOfWeek.Monday, Assert.IsType<DayOfWeek>(read[18]));
        var readHidden = Assert.IsType<HiddenDerived>(read[19]);
        Assert.Equal(7, readHidden.BaseValue);
        Assert.Equal("base", readHidden.BaseName);
        Assert.Equal(42, readHidden.Extra);
        Assert.Equal(TestColor.Huge, readHidden.Color);
        Assert.Equal(new List<int> { 1, 2, 3 }, readHidden.Numbers);
        Assert.Equal("héllo", readHidden.Note);
        Assert.Null(read[20]);
    }

    [Fact]
    public void DynamicArraysAndLists_KeepElementTypeAndContainerKind()
    {
        object? arrRead = RoundTripObject(new[] { 1, 2, 3 });
        int[] arr = Assert.IsType<int[]>(arrRead);
        Assert.Equal(new[] { 1, 2, 3 }, arr);

        object? listRead = RoundTripObject(new List<ushort> { 1, 2, 65000 });
        var list = Assert.IsType<List<ushort>>(listRead);
        Assert.Equal(new List<ushort> { 1, 2, 65000 }, list);

        object? enumArrRead = RoundTripObject(new[] { TestColor.Red, TestColor.Huge });
        TestColor[] earr = Assert.IsType<TestColor[]>(enumArrRead);
        Assert.Equal(new[] { TestColor.Red, TestColor.Huge }, earr);
    }

    [Fact]
    public void DynamicDictionary_RoundTrips()
    {
        var dict = new Dictionary<string, object?> { ["a"] = 1, ["b"] = TestColor.Green, ["c"] = new List<object?> { (ushort)7, 2.5m } };
        object? read = RoundTripObject(dict);
        var outDict = Assert.IsType<Dictionary<string, object?>>(read);
        Assert.Equal(1, outDict["a"]);
        Assert.Equal(TestColor.Green, outDict["b"]);
        var nested = Assert.IsType<List<object?>>(outDict["c"]);
        Assert.Equal((ushort)7, nested[0]);
        Assert.Equal(2.5m, nested[1]);
    }

    [Fact]
    public void DynamicUnplannedPublicType_RoundTripsViaRuntimeDiscovery()
    {
        var thing = new OtherPublicThing { Id = 9, Name = "abc" };
        object? read = RoundTripObject(thing);
        var outThing = Assert.IsType<OtherPublicThing>(read);
        Assert.Equal(9, outThing.Id);
        Assert.Equal("abc", outThing.Name);
    }

    [Fact]
    public void HiddenDerivedWithoutPublicCtor_RoundTripsExactly()
    {
        var hidden = HiddenDerived.Create();
        hidden.BaseValue = 3;
        hidden.BaseName = "n";
        hidden.Extra = 4;
        hidden.Color = TestColor.Green;
        hidden.Numbers = new List<int> { 5, 6 };
        hidden.Counts = new Dictionary<string, int> { ["a"] = 1, ["b"] = 2 };
        hidden.ById = new Dictionary<int, string> { [2] = "two", [3] = "three" };
        hidden.Note = "x";
        object? read = RoundTripObject(hidden);
        var outHidden = Assert.IsType<HiddenDerived>(read);
        Assert.Equal(3, outHidden.BaseValue);
        Assert.Equal("n", outHidden.BaseName);
        Assert.Equal(4, outHidden.Extra);
        Assert.Equal(TestColor.Green, outHidden.Color);
        Assert.Equal(new List<int> { 5, 6 }, outHidden.Numbers);
        Assert.Equal(1, outHidden.Counts["a"]);
        Assert.Equal("three", outHidden.ById[3]);
        Assert.Equal("x", outHidden.Note);
    }

    [Fact]
    public void PublicTypedHook_IsUsedWhenAvailable()
    {
        RegisterPlans();
        SaveJsonTypedWriter? oldWrite = SaveJsonDynamic.TryWriteTyped;
        SaveJsonTypedReader? oldRead = SaveJsonDynamic.TryReadTyped;
        SaveJsonDynamic.SetHooks(
            (JsonOut w, object o) =>
            {
                if (o is OtherPublicThing t)
                {
                    w.BeginObj();
                    w.Key("$type");
                    w.Str("StardewMAPI.Nx.SaveSerialization.Tests.SaveJsonDynamicTests.OtherPublicThing");
                    w.Key("Id");
                    w.Int64(t.Id);
                    w.Key("Name");
                    w.Str(t.Name);
                    w.EndObj();
                    return true;
                }

                return false;
            },
            (JsonIn r, Type t, out object? value) =>
            {
                if (t == typeof(OtherPublicThing))
                {
                    var thing = new OtherPublicThing();
                    while (r.NextKey() is { } key)
                    {
                        if (key == "Id") thing.Id = (int)r.ReadInt64();
                        else if (key == "Name") thing.Name = r.ReadString() ?? string.Empty;
                        else r.SkipValue();
                    }

                    value = thing;
                    return true;
                }

                value = null;
                return false;
            });
        try
        {
            object? read = RoundTripObject(new OtherPublicThing { Id = 11, Name = "hooked" });
            var thing = Assert.IsType<OtherPublicThing>(read);
            Assert.Equal(11, thing.Id);
            Assert.Equal("hooked", thing.Name);
        }
        finally
        {
            SaveJsonDynamic.SetHooks(oldWrite ?? ((JsonOut w, object o) => false), oldRead ?? ((JsonIn r, Type t, out object? v) => { v = null; return false; }));
        }
    }

    [Fact]
    public void ReadonlyField_IsPopulatedOnRead()
    {
        RegisterPlans();
        byte[] bytes = System.Text.Encoding.UTF8.GetBytes("{\"$type\":\"StardewMAPI.Nx.SaveSerialization.Tests.SaveJsonDynamicTests.ReadonlyHolder\",\"X\":99}");
        var r = new JsonIn(bytes, 0, bytes.Length);
        object? read = SaveJsonDynamic.ReadDynamicValue(r);
        var holder = Assert.IsType<ReadonlyHolder>(read);
        Assert.Equal(99, holder.X);
    }

    [Fact]
    public void WrapperLikeFields_RoundTripThroughInnerValue()
    {
        var holder = new WrapperHolder();
        holder.Text = new Netcode.FakeNetString { Value = "hello" };
        object? read = RoundTripObject(holder);
        var outHolder = Assert.IsType<WrapperHolder>(read);
        Assert.Equal("hello", outHolder.Text.Value);
        Assert.Equal("ro", outHolder.ReadOnlyText.Value);
    }

    [Fact]
    public void DynamicStruct_RoundTrips()
    {
        var value = new UnplannedStruct { X = 5, Y = "s", Bytes = new List<byte> { 1, 2, 255 } };
        object? read = RoundTripObject(value);
        var result = Assert.IsType<UnplannedStruct>(read);
        Assert.Equal(5, result.X);
        Assert.Equal("s", result.Y);
        Assert.Equal(new List<byte> { 1, 2, 255 }, result.Bytes);
    }

    [Fact]
    public void UnknownDynamicType_IsPreservedAsRawJson_NotSilentlyDropped()
    {
        RegisterPlans();
        byte[] bytes = System.Text.Encoding.UTF8.GetBytes("{\"$type\":\"Removed.Mod.Type\",\"Value\":123,\"Nested\":{\"$type\":\"X\",\"A\":true}}");
        var r = new JsonIn(bytes, 0, bytes.Length);
        object? read = SaveJsonDynamic.ReadDynamicValue(r);
        var raw = Assert.IsType<SaveJsonRaw>(read);
        Assert.Contains("\"$type\":\"Removed.Mod.Type\"", raw.Json);
        Assert.Contains("\"Nested\":{\"$type\":\"X\",\"A\":true}", raw.Json);

        // Re-serializing the preserved raw value writes it back verbatim.
        var w = new JsonOut(256);
        SaveJsonDynamic.WriteDynamicValue(w, raw);
        string written = System.Text.Encoding.UTF8.GetString(w.ToArray());
        Assert.Equal("{\"$type\":\"Removed.Mod.Type\",\"Value\":123,\"Nested\":{\"$type\":\"X\",\"A\":true}}", written);
    }

}
