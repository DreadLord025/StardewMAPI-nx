// Self-check for the hotpath3 SpriteBatcher sort in the built MonoGame.Framework.dll.
// Usage: dotnet run --project native/monogame-compat/tests/SortCheck -- <path to MonoGame.Framework.dll>
// Loads the assembly with reflection (no GraphicsDevice is created) and calls the internal
// SpriteBatcher.SortBatchItems(SpriteBatchItem[], int) directly, verifying that it orders the items by
// SortKey and preserves the item set. Exits 0 on success, 1 on failure.

using System.Reflection;

string dll = args.Length > 0 ? args[0] : Path.Combine("native", "monogame-compat", "out", "MonoGame.Framework.dll");
Assembly assembly = Assembly.LoadFrom(Path.GetFullPath(dll));
Type batcherType = assembly.GetType("Microsoft.Xna.Framework.Graphics.SpriteBatcher", throwOnError: true)!;
Type itemType = assembly.GetType("Microsoft.Xna.Framework.Graphics.SpriteBatchItem", throwOnError: true)!;
MethodInfo sort = batcherType.GetMethod("SortBatchItems", BindingFlags.NonPublic | BindingFlags.Static)!;
FieldInfo sortKey = itemType.GetField("SortKey", BindingFlags.Public | BindingFlags.Instance)!;
Assert(sort is not null, "SpriteBatcher.SortBatchItems not found");

var random = new Random(12345);
int[] sizes = [0, 1, 2, 3, 4, 5, 15, 16, 17, 18, 31, 32, 33, 64, 100, 257, 1000, 4096];
foreach (int size in sizes)
{
    foreach (string mode in new[] { "random", "duplicates", "all-equal", "sorted", "reversed", "two-values" })
    {
        Array items = Array.CreateInstance(itemType, size);
        var original = new HashSet<object>(ReferenceEqualityComparer.Instance);
        for (int i = 0; i < size; i++)
        {
            object item = Activator.CreateInstance(itemType, nonPublic: true)!;
            float key = mode switch
            {
                "random" => (float)random.NextDouble() * 1000f,
                "duplicates" => random.Next(5) * 0.25f,
                "all-equal" => 0.5f,
                "sorted" => i * 0.5f,
                "reversed" => (size - i) * 0.5f,
                "two-values" => (i & 1) == 0 ? 0f : 1f,
                _ => 0f,
            };
            sortKey.SetValue(item, key);
            original.Add(item);
            items.SetValue(item, i);
        }

        sort.Invoke(null, [items, size]);

        float previous = float.NegativeInfinity;
        var seen = new HashSet<object>(ReferenceEqualityComparer.Instance);
        for (int i = 0; i < size; i++)
        {
            object item = items.GetValue(i)!;
            float key = (float)sortKey.GetValue(item)!;
            Assert(key >= previous, $"size={size} mode={mode}: not sorted at {i} ({key} < {previous})");
            previous = key;
            Assert(item is not null, $"size={size} mode={mode}: null item at {i}");
            Assert(original.Contains(item), $"size={size} mode={mode}: foreign item at {i}");
            Assert(seen.Add(item), $"size={size} mode={mode}: duplicate item at {i}");
        }
        Assert(seen.Count == size, $"size={size} mode={mode}: item count {seen.Count} != {size}");
    }
}

// CompareTo must order like float comparison for non-NaN keys.
object a = Activator.CreateInstance(itemType, nonPublic: true)!;
object b = Activator.CreateInstance(itemType, nonPublic: true)!;
var compareTo = itemType.GetMethod("CompareTo", [itemType])!;
foreach ((float x, float y) in new[] { (0f, 0f), (0.1f, 0.2f), (0.2f, 0.1f), (-1f, 1f), (1f, -1f), (0.25f, 0.25f) })
{
    sortKey.SetValue(a, x);
    sortKey.SetValue(b, y);
    int result = (int)compareTo.Invoke(a, [b])!;
    int expected = x < y ? -1 : x > y ? 1 : 0;
    Assert(result == expected, $"CompareTo({x}, {y}) = {result}, expected {expected}");
}

Console.WriteLine($"SortCheck PASS ({sizes.Length * 6} sort cases + CompareTo)");
return 0;

static void Assert(bool condition, string message)
{
    if (!condition)
    {
        Console.Error.WriteLine("SortCheck FAIL: " + message);
        Environment.Exit(1);
    }
}
