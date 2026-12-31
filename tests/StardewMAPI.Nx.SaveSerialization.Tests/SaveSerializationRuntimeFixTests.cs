using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using StardewMAPI.Nx.SaveSerialization;
using Xunit;

namespace StardewMAPI.Nx.SaveSerialization.Tests;

internal static class SaveJsonTestEnvironment
{
    [ModuleInitializer]
    internal static void Init()
    {
        Environment.SetEnvironmentVariable("STARDEWMAPI_JSON_WORKERS", "2");
        Environment.SetEnvironmentVariable("STARDEWMAPI_JSON_PIN", "0");
    }
}

/// <summary>Regression tests for the SaveSerialization audit fixes (runtime codec / parallel loader / JSON limits).</summary>
public sealed class SaveSerializationRuntimeFixTests
{
    public sealed class PublicBase
    {
        public int BaseValue;
        public string BaseName = string.Empty;
    }

    public sealed class Holder
    {
        public List<PublicBase> Items = new();
    }

    public sealed class TolerantHolder
    {
        public int Value = 42;
        public string Name = string.Empty;
        public DateTimeOffset When;
        public Queue<int> Queue = new();
        public Stack<int> Stack = new();
    }

    public sealed class StructHolder
    {
        public DateTimeOffset When;
        public DateOnly Day;
        public TimeOnly Time;
        public Half Half;
        public Int128 Big;
        public UInt128 UBig;
    }

    private static SaveJsonTypeSpec Spec(Type t) => new(t.FullName!, t.Assembly.GetName().Name!);

    private static SaveJsonTypeSpec GenericSpec(string defFullName, params Type[] args)
    {
        var argSpecs = new SaveJsonTypeSpec[args.Length];
        for (int i = 0; i < args.Length; i++) argSpecs[i] = Spec(args[i]);
        return new SaveJsonTypeSpec(defFullName, "System.Private.CoreLib", argSpecs);
    }

    private static bool PlansRegistered;
    private static readonly object PlanSync = new();

    private static void RegisterPlans()
    {
        lock (PlanSync)
        {
            if (PlansRegistered) return;
            SaveJsonDynamic.RegisterPlan(new SaveJsonTypePlan(
                typeof(Holder).FullName!, typeof(Holder).FullName!, typeof(Holder).Assembly.GetName().Name!, false,
                new[] { new SaveJsonMemberSpec("Items", true, Spec(typeof(Holder)), GenericSpec("System.Collections.Generic.List`1", typeof(PublicBase)), true, null) }));
            SaveJsonDynamic.RegisterPlan(new SaveJsonTypePlan(
                typeof(TolerantHolder).FullName!, typeof(TolerantHolder).FullName!, typeof(TolerantHolder).Assembly.GetName().Name!, false,
                new[]
                {
                    new SaveJsonMemberSpec("Value", true, Spec(typeof(TolerantHolder)), Spec(typeof(int)), true, null),
                    new SaveJsonMemberSpec("Name", true, Spec(typeof(TolerantHolder)), Spec(typeof(string)), true, null),
                    new SaveJsonMemberSpec("When", true, Spec(typeof(TolerantHolder)), Spec(typeof(DateTimeOffset)), true, null),
                    new SaveJsonMemberSpec("Queue", true, Spec(typeof(TolerantHolder)), GenericSpec("System.Collections.Generic.Queue`1", typeof(int)), true, null),
                    new SaveJsonMemberSpec("Stack", true, Spec(typeof(TolerantHolder)), GenericSpec("System.Collections.Generic.Stack`1", typeof(int)), true, null),
                }));
            PlansRegistered = true;
        }
    }

    private static byte[] Serialize(Action<JsonOut> write)
    {
        var w = new JsonOut(256);
        write(w);
        return w.ToArray();
    }

    private static object? RoundTripObject(object? value)
    {
        RegisterPlans();
        byte[] bytes = Serialize(w => SaveJsonDynamic.WriteDynamicValue(w, value));
        var r = new JsonIn(bytes, 0, bytes.Length);
        return SaveJsonDynamic.ReadDynamicValue(r);
    }

    private static object? ReadJson(string json, SaveJsonTypeSpec declared)
    {
        RegisterPlans();
        byte[] bytes = Encoding.UTF8.GetBytes(json);
        var r = new JsonIn(bytes, 0, bytes.Length);
        return SaveJsonDynamic.ReadTypedValue(r, declared);
    }

    [Fact]
    public void DynamicIntegralDouble_KeepsDoubleRuntimeType()
    {
        Assert.IsType<double>(RoundTripObject(2.0d));
        Assert.IsType<double>(RoundTripObject(1000.0d));
        Assert.IsType<float>(RoundTripObject(2.0f));
        Assert.IsType<int>(RoundTripObject(2));
        Assert.Equal(2.5d, Assert.IsType<double>(RoundTripObject(2.5d)));
    }

    [Fact]
    public void DynamicCollections_KeepContainerKindAndOrder()
    {
        var hashSet = Assert.IsType<HashSet<int>>(RoundTripObject(new HashSet<int> { 1, 2, 3 }));
        Assert.Equal(new HashSet<int> { 1, 2, 3 }, hashSet);

        var queue = Assert.IsType<Queue<string>>(RoundTripObject(new Queue<string>(new[] { "a", "b", "c" })));
        Assert.Equal(new[] { "a", "b", "c" }, queue.ToArray());

        var stack = Assert.IsType<Stack<int>>(RoundTripObject(new Stack<int>(new[] { 1, 2, 3 })));
        Assert.Equal(new[] { 3, 2, 1 }, stack.ToArray()); // top -> bottom preserved

        var linked = Assert.IsType<LinkedList<int>>(RoundTripObject(new LinkedList<int>(new[] { 4, 5 })));
        Assert.Equal(new[] { 4, 5 }, new List<int>(linked));

        var observable = Assert.IsType<ObservableCollection<string>>(RoundTripObject(new ObservableCollection<string> { "x", "y" }));
        Assert.Equal(new[] { "x", "y" }, observable);

        var collection = Assert.IsType<Collection<int>>(RoundTripObject(new Collection<int> { 7, 8 }));
        Assert.Equal(new[] { 7, 8 }, collection);

        var sorted = Assert.IsType<SortedSet<int>>(RoundTripObject(new SortedSet<int> { 3, 1, 2 }));
        Assert.Equal(new[] { 1, 2, 3 }, sorted);
    }

    [Fact]
    public void DynamicTypedCollection_DropsUnknownType_KeepsExplicitNull()
    {
        const string json = "{\"$type\":\"" + "StardewMAPI.Nx.SaveSerialization.Tests.SaveSerializationRuntimeFixTests+Holder" + "\",\"Items\":[{\"$type\":\"Removed.Mod.Type\",\"BaseValue\":1},null,{\"$type\":\"" + "StardewMAPI.Nx.SaveSerialization.Tests.SaveSerializationRuntimeFixTests+PublicBase" + "\",\"BaseValue\":5,\"BaseName\":\"ok\"}]}";
        var holder = Assert.IsType<Holder>(ReadJson(json, Spec(typeof(Holder))));
        Assert.Equal(2, holder.Items.Count);
        Assert.Null(holder.Items[0]);
        Assert.Equal(5, holder.Items[1].BaseValue);
        Assert.Equal("ok", holder.Items[1].BaseName);
    }

    [Fact]
    public void DynamicMemberTypeMismatch_IsSkippedWithoutFailingTheObject()
    {
        const string typeName = "StardewMAPI.Nx.SaveSerialization.Tests.SaveSerializationRuntimeFixTests+TolerantHolder";
        var json = "{\"$type\":\"" + typeName + "\",\"Value\":\"not-a-number\",\"Name\":\"ok\",\"When\":\"2026-01-02T03:04:05+02:00\",\"Queue\":[1,2,3],\"Stack\":[4,5,6]}";
        var holder = Assert.IsType<TolerantHolder>(ReadJson(json, Spec(typeof(TolerantHolder))));
        Assert.Equal(42, holder.Value); // failed parse left the constructor default
        Assert.Equal("ok", holder.Name);
        Assert.Equal(new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.FromHours(2)), holder.When);
        Assert.Equal(new[] { 1, 2, 3 }, holder.Queue.ToArray());
        Assert.Equal(new[] { 6, 5, 4 }, holder.Stack.ToArray());

        var nullJson = "{\"$type\":\"" + typeName + "\",\"Value\":null,\"When\":[1,2],\"Name\":\"kept\"}";
        var holder2 = Assert.IsType<TolerantHolder>(ReadJson(nullJson, Spec(typeof(TolerantHolder))));
        Assert.Equal(42, holder2.Value);
        Assert.Equal("kept", holder2.Name);
        Assert.Equal(default, holder2.When);
    }

    [Fact]
    public void DynamicFrameworkScalars_RoundTrip()
    {
        var when = new DateTimeOffset(2026, 12, 30, 12, 34, 56, TimeSpan.FromHours(3));
        var holder = new StructHolder
        {
            When = when,
            Day = new DateOnly(2026, 12, 30),
            Time = new TimeOnly(23, 59, 58),
            Half = (Half)1.5f,
            Big = Int128.MaxValue,
            UBig = UInt128.MaxValue,
        };
        var read = Assert.IsType<StructHolder>(RoundTripObject(holder));
        Assert.Equal(when, read.When);
        Assert.Equal(holder.Day, read.Day);
        Assert.Equal(holder.Time, read.Time);
        Assert.Equal(holder.Half, read.Half);
        Assert.Equal(holder.Big, read.Big);
        Assert.Equal(holder.UBig, read.UBig);
    }

    [Fact]
    public void ReadPlannedBody_PreservesRawJsonWhenPlanOrTypeIsUnresolvable()
    {
        RegisterPlans();
        byte[] bytes = Encoding.UTF8.GetBytes("{\"$type\":\"Missing.Wire\",\"A\":1}");
        var r = new JsonIn(bytes, 0, bytes.Length);
        r.BeginTypedObj();
        var raw = Assert.IsType<SaveJsonRaw>(SaveJsonDynamic.ReadPlannedBody(r, "Missing.Wire"));
        Assert.Contains("\"A\":1", raw.Json);

        SaveJsonDynamic.RegisterPlan(new SaveJsonTypePlan("Missing.Wire2", "Missing.Type2", "Missing.Assembly2", false, Array.Empty<SaveJsonMemberSpec>()));
        var r2 = new JsonIn(bytes, 0, bytes.Length);
        r2.BeginTypedObj();
        var raw2 = Assert.IsType<SaveJsonRaw>(SaveJsonDynamic.ReadPlannedBody(r2, "Missing.Wire2"));
        Assert.Contains("\"A\":1", raw2.Json);
    }

    [Fact]
    public void JsonNestingLimit_IsSymmetricAndThrowsFormatException()
    {
        // Depth 100 works for both writer and reader.
        var w = new JsonOut(64);
        for (int i = 0; i < 100; i++) w.BeginArr();
        w.Int64(7);
        for (int i = 0; i < 100; i++) w.EndArr();
        byte[] bytes = w.ToArray();
        var r = new JsonIn(bytes, 0, bytes.Length);
        for (int i = 0; i < 100; i++) Assert.True(r.BeginArr());
        Assert.Equal(7, r.ReadInt64());
        for (int i = 0; i < 100; i++) r.EndArr();

        // Writer rejects depth > MaxNesting with SaveJsonFormatException (not IndexOutOfRangeException).
        var deep = new JsonOut(64);
        for (int i = 0; i < JsonIn.MaxNesting; i++) deep.BeginArr();
        Assert.Throws<SaveJsonFormatException>(() => deep.BeginArr());

        // Reader rejects the same depth with SaveJsonFormatException.
        byte[] tooDeep = Encoding.UTF8.GetBytes(new string('[', JsonIn.MaxNesting + 1));
        var r2 = new JsonIn(tooDeep, 0, tooDeep.Length);
        for (int i = 0; i < JsonIn.MaxNesting; i++) Assert.True(r2.BeginArr());
        Assert.Throws<SaveJsonFormatException>(() => r2.BeginArr());
    }

    [Fact]
    public void ReadLocations_DropsNullAndUnknownLocationElements()
    {
        byte[] bytes = Encoding.UTF8.GetBytes("[{\"$type\":\"Keep\"},null,{\"$type\":\"Removed\"}]");
        var r = new JsonIn(bytes, 0, bytes.Length);
        List<StardewValley.GameLocation>? list = SaveJsonParallel.ReadLocations(r, slice =>
        {
            if (slice.TryNull()) return null;
            int h = slice.BeginTypedObj();
            if (h == JsonIn.TypeNull) return null;
            string? name = slice.LastTypeName();
            slice.SkipObjectBody();
            return name == "Keep" ? new StardewValley.GameLocation { Name = name } : null;
        });
        Assert.NotNull(list);
        Assert.Single(list!);
        Assert.Equal("Keep", list![0].Name);
    }

    [Fact]
    public void ReadLocations_JoinsHelperThreadsWhenBin0Throws()
    {
        // Element 0 is by far the largest slice, so LPT places it in bin 0 (the calling thread).
        var sb = new StringBuilder();
        sb.Append("[{\"$type\":\"Big\",\"Pad\":\"").Append('a', 200_000).Append("\"}");
        for (int i = 0; i < 2; i++) sb.Append(",{\"$type\":\"Small\",\"Pad\":\"x\"}");
        sb.Append(']');
        byte[] bytes = Encoding.UTF8.GetBytes(sb.ToString());

        using var workerStarted = new ManualResetEventSlim(false);
        int active = 0;
        var r = new JsonIn(bytes, 0, bytes.Length);
        var ex = Assert.Throws<InvalidOperationException>(() => SaveJsonParallel.ReadLocations(r, slice =>
        {
            int h = slice.BeginTypedObj();
            string? name = h == JsonIn.TypeNull ? null : slice.LastTypeName();
            if (h != JsonIn.TypeNull) slice.SkipObjectBody();
            if (name == "Big")
            {
                Assert.True(workerStarted.Wait(5000), "helper threads did not start");
                throw new InvalidOperationException("boom");
            }

            Interlocked.Increment(ref active);
            workerStarted.Set();
            Thread.Sleep(250);
            Interlocked.Decrement(ref active);
            return new StardewValley.GameLocation { Name = name ?? string.Empty };
        }));
        Assert.Equal("boom", ex.Message);
        // Helper threads must have been joined before ReadLocations unwound.
        Assert.Equal(0, Volatile.Read(ref active));
    }

    [Fact]
    public void ReadLocations_DropsMalformedElementKeepsValid()
    {
        byte[] bytes = Encoding.UTF8.GetBytes("[42,{\"$type\":\"Keep\",\"Pad\":\"" + new string('x', 70_000) + "\"},{\"$type\":\"Bad\"}]");
        var r = new JsonIn(bytes, 0, bytes.Length);
        List<StardewValley.GameLocation>? list = SaveJsonParallel.ReadLocations(r, slice =>
        {
            int h = slice.BeginTypedObj(); // non-object element 42 throws SaveJsonFormatException
            if (h == JsonIn.TypeNull) return null;
            string? name = slice.LastTypeName();
            if (name == "Bad") throw new SaveJsonFormatException("bad element");
            slice.SkipObjectBody();
            return name == "Keep" ? new StardewValley.GameLocation { Name = name } : null;
        });
        Assert.NotNull(list);
        Assert.Single(list!);
        Assert.Equal("Keep", list![0].Name);
    }

    [Fact]
    public void ReadLocations_RejectsExcessiveElementCount()
    {
        var sb = new StringBuilder();
        sb.Append('[');
        for (int i = 0; i < 4100; i++)
        {
            if (i > 0) sb.Append(',');
            sb.Append("null");
        }

        sb.Append(']');
        byte[] bytes = Encoding.UTF8.GetBytes(sb.ToString());
        var r = new JsonIn(bytes, 0, bytes.Length);
        Assert.Throws<SaveJsonFormatException>(() => SaveJsonParallel.ReadLocations(r, _ => null));
    }

    [Fact]
    public void JsonIn_ReadStringValue_RejectsContainersAndKeepsReaderAligned()
    {
        byte[] bytes = Encoding.UTF8.GetBytes("{\"a\":{\"b\":1},\"c\":\"ok\",\"n\":123,\"t\":true}");
        var r = new JsonIn(bytes, 0, bytes.Length);
        Assert.True(r.TryBeginObj());
        Assert.Equal("a", r.NextKey());
        JsonIn.Mark mark = r.Save();
        Assert.Throws<SaveJsonFormatException>(() => r.ReadString());
        r.Restore(mark);
        r.SkipValue();
        Assert.Equal("c", r.NextKey());
        Assert.Equal("ok", r.ReadString());
        Assert.Equal("n", r.NextKey());
        Assert.Equal("123", r.ReadString());
        Assert.Equal("t", r.NextKey());
        Assert.Equal("true", r.ReadString());

        byte[] arr = Encoding.UTF8.GetBytes("{\"a\":[1,2],\"c\":\"ok\"}");
        var r2 = new JsonIn(arr, 0, arr.Length);
        Assert.True(r2.TryBeginObj());
        Assert.Equal("a", r2.NextKey());
        Assert.Throws<SaveJsonFormatException>(() => r2.ReadString());
        JsonIn.Mark m2 = r2.Save();
        r2.Restore(m2);
        r2.SkipValue();
        Assert.Equal("c", r2.NextKey());
        Assert.Equal("ok", r2.ReadString());
    }

    [Fact]
    public void JsonIn_DecodesEscapedKeysAndTypeName()
    {
        byte[] bytes = Encoding.UTF8.GetBytes("{\"$type\":\"\\u0053tardewValley.SaveGame\",\"\\u006cocations\":[],\"a\\\"b\":1}");
        var r = new JsonIn(bytes, 0, bytes.Length);
        int h = r.BeginTypedObj();
        Assert.NotEqual(0, h);
        Assert.Equal("StardewValley.SaveGame", r.LastTypeName());
        Assert.True(r.TypeIs("StardewValley.SaveGame"u8));
        int kh = r.NextKeyHash();
        Assert.NotEqual(0, kh);
        Assert.True(r.KeyIs("locations"u8));
        r.SkipValue();
        Assert.Equal("a\"b", r.NextKey());
        Assert.Equal(1, r.ReadInt64());
        Assert.Null(r.NextKey());
    }

    [Fact]
    public void IsRecoverableValueError_IncludesReflectionFailures()
    {
        Assert.True(JsonIn.IsRecoverableValueError(new MemberAccessException("x")));
        Assert.True(JsonIn.IsRecoverableValueError(new TargetInvocationException(new InvalidOperationException())));
    }

    [Fact]
    public void DynamicForbiddenTypesAndWrappers_DoNotInstantiateOrPoisonSave()
    {
        RegisterPlans();
        const string runtimeTypeJson = "{\"$type\":\"System.RuntimeType\",\"x\":1}";
        byte[] bytes = Encoding.UTF8.GetBytes(runtimeTypeJson);
        object? read = SaveJsonDynamic.ReadDynamicValue(new JsonIn(bytes, 0, bytes.Length));
        var raw = Assert.IsType<SaveJsonRaw>(read);
        var w = new JsonOut(256);
        SaveJsonDynamic.WriteDynamicValue(w, raw);
        Assert.Contains("System.RuntimeType", Encoding.UTF8.GetString(w.ToArray()));

        byte[] iface = Encoding.UTF8.GetBytes("{\"$type\":\"System.IDisposable\"}");
        Assert.IsType<SaveJsonRaw>(SaveJsonDynamic.ReadDynamicValue(new JsonIn(iface, 0, iface.Length)));

        byte[] wrap = Encoding.UTF8.GetBytes("{\"$type\":\"$wrap\",\"$t\":\"System.Text.StringBuilder, System.Private.CoreLib\",\"$v\":\"x\"}");
        Assert.Throws<SaveJsonFormatException>(() => SaveJsonDynamic.ReadDynamicValue(new JsonIn(wrap, 0, wrap.Length)));

        // Non-serializable runtime values degrade to JSON null instead of throwing and aborting the save.
        var w2 = new JsonOut(64);
        SaveJsonDynamic.WriteDynamicValue(w2, typeof(int));
        Assert.Equal("null", Encoding.UTF8.GetString(w2.ToArray()));
    }

    [Fact]
    public void DynamicUnknownTypeFlood_UsesBoundedNegativeCache()
    {
        RegisterPlans();
        FieldInfo? cacheField = typeof(SaveJsonDynamic).GetField("TypeCache", BindingFlags.NonPublic | BindingFlags.Static);
        FieldInfo? negativeField = typeof(SaveJsonDynamic).GetField("s_NegativeTypeCache", BindingFlags.NonPublic | BindingFlags.Static);
        Assert.NotNull(cacheField);
        Assert.NotNull(negativeField);
        var cache = (System.Collections.IDictionary)cacheField!.GetValue(null)!;
        int before = cache.Count;
        for (int i = 0; i < 2000; i++)
        {
            byte[] bytes = Encoding.UTF8.GetBytes("{\"$type\":\"Nope.Missing" + i + "\",\"A\":1}");
            object? read = SaveJsonDynamic.ReadDynamicValue(new JsonIn(bytes, 0, bytes.Length));
            Assert.IsType<SaveJsonRaw>(read);
        }

        int after = cache.Count;
        int negatives = (int)negativeField!.GetValue(null)!;
        Assert.True(negatives <= 256, "negative TypeCache counter exceeded bound: " + negatives);
        Assert.True(after - before < 1500, "TypeCache grew unboundedly by " + (after - before));
    }

    [Fact]
    public void DynamicMultiDimensionalArray_PreservesRankAndShape()
    {
        int[,] grid = { { 1, 2, 3 }, { 4, 5, 6 } };
        object? read = RoundTripObject(grid);
        int[,] arr = Assert.IsType<int[,]>(read);
        Assert.Equal(2, arr.GetLength(0));
        Assert.Equal(3, arr.GetLength(1));
        Assert.Equal(1, arr[0, 0]);
        Assert.Equal(5, arr[1, 1]);
        Assert.Equal(6, arr[1, 2]);
    }

    [Fact]
    public void DynamicNullDictionaryValuesAndNestedNulls_RoundTrip()
    {
        var values = new Dictionary<string, object?>
        {
            ["gone"] = null,
            ["list"] = new List<int?> { null, 2 },
        };
        object? read = RoundTripObject(values);
        var dict = Assert.IsType<Dictionary<string, object?>>(read);
        Assert.True(dict.ContainsKey("gone"));
        Assert.Null(dict["gone"]);
    }
}
