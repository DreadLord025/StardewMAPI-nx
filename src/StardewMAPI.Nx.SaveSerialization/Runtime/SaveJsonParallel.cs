#nullable enable
// Multicore save-load: the root "locations" array is 98 % of the save JSON (80-83 GameLocation objects, the Farm
// alone up to ~1.4 MB of 3 MB). ReadLocations slices the array into value byte ranges, parses the slices on helper
// threads (Switch app mode has 3 usable cores, Environment.ProcessorCount == 3; core 0 runs the main loop, so the
// 2 helpers run on cores 1-2 while the calling ThreadPool task thread also parses its own bin), and returns the
// list in the declared element order. Parsing a location is pure (generated R_* constructors + setters), except
// for static type initializers, which WarmupForParallel() pre-runs on the caller thread.
using System;
using System.Collections.Generic;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Threading;

namespace StardewMAPI.Nx.SaveSerialization
{
    internal static class SaveJsonParallel
    {
        private static readonly int s_Helpers = InitHelpers();

        // Launcher symbol (src/native/main.c). On non-Switch hosts the DllImport fails with DllNotFoundException,
        // which PinWorker swallows so the same runtime assembly still runs in desktop probes.
        [DllImport("mgruntime", EntryPoint = "stmapi_thread_pin", ExactSpelling = true)]
        private static extern int NativeThreadPin(int core);

        private static int s_PinState; // 0 untested, 1 available, -1 unavailable

        private static void PinWorker(int workerIndex)
        {
            if (s_PinState < 0 || Environment.GetEnvironmentVariable("STARDEWMAPI_JSON_PIN") == "0")
            {
                return;
            }

            try
            {
                // Helpers 0 and 1 go to cores 1 and 2; the calling ThreadPool thread keeps its own placement.
                NativeThreadPin(workerIndex == 0 ? 1 : 2);
                s_PinState = 1;
            }
            catch (Exception)
            {
                s_PinState = -1;
            }
        }

        private static int InitHelpers()
        {
            string? env = Environment.GetEnvironmentVariable("STARDEWMAPI_JSON_WORKERS");
            if (env is not null && int.TryParse(env, out int n))
            {
                return Math.Clamp(n, 0, 8);
            }

            int cpus = Environment.ProcessorCount;
            return cpus <= 1 ? 0 : Math.Min(2, cpus - 1);
        }

        /// <summary>Reads a JSON array of GameLocation values, parsing elements on helper threads when large enough.</summary>
        public static List<StardewValley.GameLocation>? ReadLocations(JsonIn r, Func<JsonIn, StardewValley.GameLocation?> readOne)
        {
            if (r.TryNull())
            {
                return null;
            }

            const int MaxLocations = 4096;
            var starts = new List<int>();
            var ends = new List<int>();
            if (r.BeginArr())
            {
                do
                {
                    if (starts.Count >= MaxLocations)
                    {
                        throw new SaveJsonFormatException("Too many entries in 'locations' (limit " + MaxLocations + ").");
                    }

                    int start = r.Position;
                    r.SkipValue();
                    starts.Add(start);
                    ends.Add(r.Position);
                }
                while (r.NextItem());
            }

            int count = starts.Count;
            if (count == 0)
            {
                return new List<StardewValley.GameLocation>();
            }

            int helpers = Math.Min(s_Helpers, count - 1);
            byte[] buffer = r.RawBuffer;
            var results = new StardewValley.GameLocation?[count];

            if (helpers <= 0 || ends[count - 1] - starts[0] < 64 * 1024)
            {
                for (int i = 0; i < count; i++)
                {
                    var slice = new JsonIn(buffer, starts[i], ends[i] - starts[i]);
                    try
                    {
                        results[i] = readOne(slice);
                    }
                    catch (SaveJsonFormatException)
                    {
                        // A single malformed/mismatched location element is dropped; valid elements stay.
                        results[i] = null;
                    }
                }
            }
            else
            {
                int bins = helpers + 1;
                var order = new int[count];
                for (int i = 0; i < count; i++)
                {
                    order[i] = i;
                }

                // Longest-processing-time-first by JSON byte length: the array is dominated by a few huge locations,
                // so size order gives a far better makespan than round-robin (probe save: 37 % of the bytes per bin
                // with 3 bins vs ~50 % for two equal halves). Insertion sort over ~80 ints (no Comparison<T> /
                // Array.Sort dependency in the AOT image); ties keep index order.
                for (int i = 1; i < count; i++)
                {
                    int idx = order[i];
                    int len = ends[idx] - starts[idx];
                    int j = i - 1;
                    while (j >= 0)
                    {
                        int other = order[j];
                        int otherLen = ends[other] - starts[other];
                        if (otherLen > len || (otherLen == len && other < idx))
                        {
                            break;
                        }

                        order[j + 1] = other;
                        j--;
                    }

                    order[j + 1] = idx;
                }

                var loads = new long[bins];
                var heads = new int[bins];
                var next = new int[count];
                for (int b = 0; b < bins; b++)
                {
                    heads[b] = -1;
                }

                foreach (int idx in order)
                {
                    int best = 0;
                    for (int b = 1; b < bins; b++)
                    {
                        if (loads[b] < loads[best])
                        {
                            best = b;
                        }
                    }

                    next[idx] = heads[best];
                    heads[best] = idx;
                    loads[best] += ends[idx] - starts[idx];
                }

                var threads = new Thread[helpers];
                var errors = new Exception?[helpers];
                int started = 0;
                int cancel = 0;
                Exception? mainError = null;
                try
                {
                    for (int w = 0; w < helpers; w++)
                    {
                        int bin = w + 1;
                        int wi = w;
                        threads[w] = new Thread(() =>
                        {
                            PinWorker(wi);
                            try
                            {
                                for (int idx = heads[bin]; idx != -1; idx = next[idx])
                                {
                                    if (Volatile.Read(ref cancel) != 0)
                                    {
                                        break;
                                    }

                                    var slice = new JsonIn(buffer, starts[idx], ends[idx] - starts[idx]);
                                    try
                                    {
                                        results[idx] = readOne(slice);
                                    }
                                    catch (SaveJsonFormatException)
                                    {
                                        results[idx] = null;
                                    }
                                }
                            }
                            catch (Exception ex)
                            {
                                errors[wi] = ex;
                            }
                        });
                        threads[w].IsBackground = true;
                        threads[w].Name = "SaveJson worker " + bin;
                        threads[w].Start();
                        started++;
                    }

                    // The calling thread parses bin 0 while the helpers run.
                    for (int idx = heads[0]; idx != -1; idx = next[idx])
                    {
                        var slice = new JsonIn(buffer, starts[idx], ends[idx] - starts[idx]);
                        try
                        {
                            results[idx] = readOne(slice);
                        }
                        catch (SaveJsonFormatException)
                        {
                            results[idx] = null;
                        }
                    }
                }
                catch (Exception ex)
                {
                    mainError = ex;
                    Volatile.Write(ref cancel, 1);
                }
                finally
                {
                    // Never leave helper threads parsing the shared buffer after we return or throw.
                    for (int w = 0; w < started; w++)
                    {
                        try
                        {
                            threads[w].Join();
                        }
                        catch (Exception)
                        {
                            // best effort: the worker's own exception is reported through errors[]
                        }
                    }
                }

                if (mainError is not null)
                {
                    ExceptionDispatchInfo.Capture(mainError).Throw();
                }

                for (int w = 0; w < helpers; w++)
                {
                    if (errors[w] is not null)
                    {
                        ExceptionDispatchInfo.Capture(errors[w]!).Throw();
                    }
                }
            }

            var list = new List<StardewValley.GameLocation>(count);
            for (int i = 0; i < count; i++)
            {
                // Unknown/removed $type (or an explicit null location) returns null: drop it instead of adding a hole.
                if (results[i] is not null)
                {
                    list.Add(results[i]!);
                }
            }

            return list;
        }
    }
}
